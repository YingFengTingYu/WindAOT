using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Dn2Cpp;

namespace WindAOT;

// Inspect target metadata without loading foreign assemblies into the tool.
// External producers may change method bodies and use their own servicing
// version. The WindAOT v1 CoreCLR layout and assembly binding rules still apply.
internal static class ExternalManagedAssets
{
    private readonly record struct Identity(string Name, Version Version, ulong Token);
    internal static void Check(TargetProfile profile, string version, IReadOnlyDictionary<string, string> paths)
    {
        var definitions = new Dictionary<string, Identity>(StringComparer.OrdinalIgnoreCase);
        var references = new HashSet<Identity>();
        foreach (var (name, path) in paths)
        {
            using var pe = new PEReader(File.OpenRead(path));
            if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } cor)
                throw new BadImageFormatException($"Missing managed implementation: {path}");
            CheckImage(pe, cor, profile, name);
            var md = pe.GetMetadataReader();
            if (!md.IsAssembly) throw new BadImageFormatException($"Module in external pack: {name}");
            var def = md.GetAssemblyDefinition();
            if (!md.StringComparer.Equals(def.Name, name) || !def.Culture.IsNil)
                throw new BadImageFormatException($"External assembly name or culture mismatch: {name}");
            foreach (var handle in def.GetCustomAttributes())
            {
                var ctor = md.GetCustomAttribute(handle).Constructor;
                if (ctor.Kind != HandleKind.MemberReference) continue;
                var owner = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
                if (owner.Kind == HandleKind.TypeReference &&
                    md.StringComparer.Equals(md.GetTypeReference((TypeReferenceHandle)owner).Name, "ReferenceAssemblyAttribute"))
                    throw new InvalidDataException($"Reference assembly in external pack: {name}");
            }
            var id = new Identity(name, def.Version, TargetFrameworkAssets.PublicKeyToken(md, def));
            definitions.Add(name, id);
            if (name.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) &&
                (name != "System.Runtime" || id.Version != new Version(11, 0, 0, 0) || id.Token != 0xb03f5f7f11d50a3a))
                throw new InvalidDataException("External System.Runtime identity mismatch.");
            if (name.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
            {
                if (name != "System.Private.CoreLib" || id.Version != new Version(11, 0, 0, 0) || id.Token != 0x7cec85d7bea7798e ||
                    TargetFrameworkAssets.RuntimePackVersion(md) != version || md.AssemblyReferences.Count != 0)
                    throw new InvalidDataException($"External CoreLib identity or version mismatch: {version}.");
                CheckCore(pe, md, profile);
            }
            foreach (var handle in md.AssemblyReferences)
            {
                var reference = md.GetAssemblyReference(handle);
                var key = md.GetBlobBytes(reference.PublicKeyOrToken);
                if (key.Length is not (0 or 8) || !reference.Culture.IsNil || (reference.Flags & AssemblyFlags.PublicKey) != 0)
                    throw new InvalidDataException($"Unsupported external reference in {name}.");
                references.Add(new(md.GetString(reference.Name), reference.Version,
                    key.Length == 0 ? 0 : BinaryPrimitives.ReadUInt64BigEndian(key)));
            }
        }
        foreach (var reference in references)
        {
            if (!definitions.TryGetValue(reference.Name, out var actual))
            {
                // net11.0 facades reference optional libraries outside the runtime
                // pack (e.g. System.Drawing.Common). They remain app dependencies.
                if (RuntimeBaseline.IsOptionalReference(reference.Name)) continue;
                throw new InvalidDataException($"External pack lacks dependency '{reference.Name}'.");
            }
            if (actual.Token != reference.Token || actual.Version < reference.Version)
                throw new InvalidDataException($"Incompatible external dependency '{reference.Name}'.");
        }
    }

    private static void CheckImage(PEReader pe, CorHeader cor, TargetProfile p, string name)
    {
        var machine = pe.PEHeaders.CoffHeader.Machine;
        var header = cor.ManagedNativeHeaderDirectory;
        if (header.Size == 0)
        {
            if (machine != Machine.I386 ||
                (cor.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit | CorFlags.ILOnly)) != CorFlags.ILOnly)
                throw new BadImageFormatException($"Expected portable implementation IL in '{name}'.");
            return;
        }
        int cpu = p.Cpu switch
        {
            TargetCpu.X86 => 0x014c, TargetCpu.X64 => 0x8664,
            TargetCpu.Arm32 => 0x01c4, TargetCpu.Arm64 => 0xaa64,
            _ => throw new BadImageFormatException($"Use IL-only external assemblies for {p.ImplementationIdentifier}.")
        };
        // ReadyToRun XORs the COFF CPU value with the target OS signature.
        int os = p.System == TargetSystem.Windows ? 0 : p.IsApple ? 0x4644 : 0x7b79;
        if (((int)machine ^ os) != cpu || header.Size < 4 ||
            pe.GetSectionData(header.RelativeVirtualAddress).GetReader().ReadUInt32() != 0x00525452)
            throw new BadImageFormatException($"ReadyToRun image '{name}' does not match {p.ImplementationIdentifier}.");
    }

    private static void CheckCore(PEReader pe, MetadataReader md, TargetProfile p)
    {
        var types = new Dictionary<string, TypeDefinition>(StringComparer.Ordinal);
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (!type.IsNested) types.Add(md.GetString(type.Namespace) + "." + md.GetString(type.Name), type);
        }
        const string interop = "System.Runtime.InteropServices.";
        const string table = "System.Runtime.CompilerServices.MethodTable";
        int width = p.PointerBits!.Value / 8;
        bool little = p.Endian == ByteOrder.Little, win = p.System == TargetSystem.Windows;
        void Require(bool ok, string fact)
        {
            if (!ok) throw new InvalidDataException($"External CoreLib IL disagrees with {p.ImplementationIdentifier}: {fact}.");
        }
        void Literal(string type, string method, int expected)
        {
            var def = md.GetMethodDefinition(types[type].GetMethods().Single(h =>
                md.StringComparer.Equals(md.GetMethodDefinition(h).Name, method)));
            Require(def.RelativeVirtualAddress != 0 && (def.Attributes & MethodAttributes.Static) != 0 &&
                AndroidPackMetadata.ReadConstant(pe.GetMethodBody(def.RelativeVirtualAddress).GetILReader()) == expected,
                type + "." + method);
        }
        FieldDefinitionHandle Field(string type, string field) => types[type].GetFields()
            .Single(h => md.StringComparer.Equals(md.GetFieldDefinition(h).Name, field));
        void Scalar(string type, SignatureTypeCode code)
        {
            var f = md.GetFieldDefinition(Field(interop + type, "_value"));
            var sig = md.GetBlobReader(f.Signature);
            Require((f.Attributes & FieldAttributes.Static) == 0 && sig.ReadSignatureHeader().Kind == SignatureKind.Field &&
                sig.ReadSignatureTypeCode() == code && sig.RemainingBytes == 0, type);
        }
        Require(types.ContainsKey(table) && !types.ContainsKey("Mono.RuntimeClassHandle"), "CoreCLR contract");
        Literal("System.OperatingSystem", "IsWindows", win ? 1 : 0);
        Literal("System.OperatingSystem", "IsAndroid", p.System == TargetSystem.Android ? 1 : 0);
        Literal("System.OperatingSystem", "IsLinux", p.System == TargetSystem.Linux ? 1 : 0);
        if (p.IsApple)
        {
            Literal("System.OperatingSystem", "IsMacOS", p.System == TargetSystem.MacOS ? 1 : 0);
            Literal("System.OperatingSystem", "IsIOS", p.System is TargetSystem.IOS or TargetSystem.MacCatalyst ? 1 : 0);
            Literal("System.OperatingSystem", "IsMacCatalyst", p.System == TargetSystem.MacCatalyst ? 1 : 0);
            Literal("System.OperatingSystem", "IsTvOS", p.System == TargetSystem.TvOS ? 1 : 0);
            Literal("System.OperatingSystem", "IsWatchOS", p.System == TargetSystem.WatchOS ? 1 : 0);
        }
        Literal(interop + "RuntimeInformation", "get_ProcessArchitecture", p.ArchitectureCode);
        foreach (string type in new[] { "System.IntPtr", "System.UIntPtr", interop + "NFloat" })
            Literal(type, "get_Size", width);
        Scalar("CLong", win ? SignatureTypeCode.Int32 : SignatureTypeCode.IntPtr);
        Scalar("CULong", win ? SignatureTypeCode.UInt32 : SignatureTypeCode.UIntPtr);
        Scalar("NFloat", width == 4 ? SignatureTypeCode.Single : SignatureTypeCode.Double);
        Require(md.GetFieldDefinition(Field(table, "ParentMethodTable")).GetOffset() == 16 &&
            md.GetFieldDefinition(Field(table, "AuxiliaryData")).GetOffset() == 16 + 2 * width &&
            md.GetFieldDefinition(Field(table, "InterfaceMap")).GetOffset() == 16 + 5 * width, "MethodTable offsets");
        foreach (string type in new[] { "System.UInt128", "System.Int128" })
        {
            var fields = types[type].GetFields().Select(md.GetFieldDefinition)
                .Where(f => (f.Attributes & FieldAttributes.Static) == 0).Select(f => md.GetString(f.Name));
            Require(fields.SequenceEqual(little ? ["_lower", "_upper"] : ["_upper", "_lower"]), type + " byte order");
        }
        var flag = Field("System.BitConverter", "IsLittleEndian");
        var initializer = types["System.BitConverter"].GetMethods().SingleOrDefault(h =>
            md.StringComparer.Equals(md.GetMethodDefinition(h).Name, ".cctor"));
        Require(initializer.IsNil != little &&
            (md.GetFieldDefinition(flag).Attributes & (FieldAttributes.Static | FieldAttributes.InitOnly)) ==
            (FieldAttributes.Static | FieldAttributes.InitOnly), "BitConverter");
        if (little)
        {
            var il = pe.GetMethodBody(md.GetMethodDefinition(initializer).RelativeVirtualAddress).GetILReader();
            Require(il.RemainingBytes == 7 && il.ReadByte() == (byte)ILOpCode.Ldc_i4_1 &&
                il.ReadByte() == (byte)ILOpCode.Stsfld && il.ReadInt32() == MetadataTokens.GetToken(flag) &&
                il.ReadByte() == (byte)ILOpCode.Ret, "BitConverter.IsLittleEndian");
        }
        // Several ports share Architecture(-1). Linux armv5 also shares
        // Architecture.Arm with the hard-float arm target.
        var metadata = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var handle in md.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attr = md.GetCustomAttribute(handle);
            if (!TargetFrameworkAssets.IsReflectionAttribute(md, attr, "AssemblyMetadataAttribute")) continue;
            var r = md.GetBlobReader(attr.Value);
            if (r.ReadUInt16() == 1 && r.ReadSerializedString() is { } key && key.StartsWith("WindAOT.", StringComparison.Ordinal))
                metadata.Add(key, r.ReadSerializedString());
        }
        if (p.ArchitectureCode < 0 || p is { System: TargetSystem.Linux, Cpu: TargetCpu.Armv5 } ||
            p.Apple is { HasWorkload: false } || metadata.ContainsKey("WindAOT.Target"))
            Require(metadata.GetValueOrDefault("WindAOT.Target") == p.ImplementationIdentifier, "WindAOT.Target");
    }
}
