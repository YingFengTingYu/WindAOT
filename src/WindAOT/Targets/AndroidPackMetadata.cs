using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

internal static class AndroidPackMetadata
{
    internal static void Check(byte[] bytes, string file, JsonElement asset, Architecture arch,
        string flavor, string version)
    {
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(bytes));
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } cor ||
            (cor.Flags & CorFlags.StrongNameSigned) == 0)
            throw new BadImageFormatException($"Expected a signed managed implementation: {file}");
        var md = pe.GetMetadataReader();
        if (!md.IsAssembly) throw new BadImageFormatException($"Not a managed assembly: {file}");
        var def = md.GetAssemblyDefinition();
        bool core = file == "System.Private.CoreLib.dll";
        ulong token = TargetFrameworkAssets.PublicKeyToken(md, def);
        if (!md.StringComparer.Equals(def.Name, file[..^4]) || !def.Culture.IsNil ||
            (def.Flags & AssemblyFlags.PublicKey) == 0 ||
            def.Version.ToString() != asset.GetProperty("assemblyVersion").GetString() ||
            TargetFrameworkAssets.FileVersion(md, def) is not { } actual ||
            actual != asset.GetProperty("fileVersion").GetString() ||
            (core ? token != 0x7cec85d7bea7798eUL :
                token is not (0xb03f5f7f11d50a3aUL or 0xcc7b13ffcd2ddd51UL or 0xb77a5c561934e089UL
                    or 0x31bf3856ad364e35UL or 0xadb9793829ddae60UL)))
            throw new BadImageFormatException($"Android assembly identity or version mismatch: {file}");
        foreach (var handle in def.GetCustomAttributes())
        {
            var ctor = md.GetCustomAttribute(handle).Constructor;
            if (ctor.Kind != HandleKind.MemberReference) continue;
            var owner = md.GetMemberReference((MemberReferenceHandle)ctor).Parent;
            if (owner.Kind != HandleKind.TypeReference) continue;
            var type = md.GetTypeReference((TypeReferenceHandle)owner);
            if (md.StringComparer.Equals(type.Name, "ReferenceAssemblyAttribute") &&
                md.StringComparer.Equals(type.Namespace, "System.Runtime.CompilerServices"))
                throw new BadImageFormatException($"Reference assembly in Android runtime pack: {file}");
        }

        bool readyToRun = cor.ManagedNativeHeaderDirectory.Size != 0;
        var machine = pe.PEHeaders.CoffHeader.Machine;
        if (readyToRun)
        {
            // ReadyToRun encodes a target OS override into the COFF machine.
            // Android and Linux have the same override. Check the actual IL below.
            int cpu = arch switch
            {
                Architecture.Arm => 0x01c4,
                Architecture.Arm64 => 0xaa64,
                Architecture.X64 => 0x8664,
                _ => 0,
            };
            const int linux = 0x7b79;
            if (flavor != "CoreCLR" || ((int)machine ^ linux) != cpu ||
                cor.ManagedNativeHeaderDirectory.Size < 4 ||
                pe.GetSectionData(cor.ManagedNativeHeaderDirectory.RelativeVirtualAddress)
                    .GetReader().ReadUInt32() != 0x00525452)
                throw new BadImageFormatException($"Unexpected Android ReadyToRun target in {file} for {arch}.");
        }
        else if (machine != Machine.I386 || (cor.Flags & CorFlags.ILOnly) == 0 ||
                 (cor.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit)) != 0)
            throw new BadImageFormatException($"Expected portable IL in {file}.");

        if (!core) return;
        if (readyToRun != (flavor == "CoreCLR") || TargetFrameworkAssets.RuntimePackVersion(md) != version)
            throw new BadImageFormatException($"Expected {flavor} CoreLib version {version}.");
        CheckCoreLib(pe, md, (int)arch, arch is Architecture.X86 or Architecture.Arm ? 4 : 8, flavor == "Mono");
    }

    internal static void CheckCoreLib(PEReader pe, MetadataReader md, int arch, int pointerBytes, bool mono)
    {
        // Mono uses the same IL-only I386 header on all targets.
        int facts = 0;
        bool hasMonoRuntime = false;
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (md.StringComparer.Equals(type.Namespace, "System"))
            {
                if (md.StringComparer.Equals(type.Name, "OperatingSystem"))
                {
                    Expect(type, "IsAndroid", 1);
                    Expect(type, "IsLinux", 0);
                    Expect(type, "IsWindows", 0);
                }
                else if (md.StringComparer.Equals(type.Name, "IntPtr"))
                    Expect(type, "get_Size", pointerBytes);
            }
            else if (md.StringComparer.Equals(type.Name, "RuntimeInformation") &&
                     md.StringComparer.Equals(type.Namespace, "System.Runtime.InteropServices"))
                Expect(type, "get_ProcessArchitecture", arch);
            else if (md.StringComparer.Equals(type.Name, "RuntimeClassHandle") &&
                     md.StringComparer.Equals(type.Namespace, "Mono"))
                hasMonoRuntime = true;
        }
        if (facts != 5) throw new BadImageFormatException("Missing Android platform constants in CoreLib IL.");
        // The matching NativeAOT pack has the same IL-only PE, RID, version
        // and platform constants, but no Mono runtime handle definitions.
        if (mono && !hasMonoRuntime) throw new BadImageFormatException("Expected a Mono CoreLib implementation.");

        void Expect(TypeDefinition type, string name, int expected)
        {
            foreach (var h in type.GetMethods())
            {
                var method = md.GetMethodDefinition(h);
                if (!md.StringComparer.Equals(method.Name, name) || (method.Attributes & MethodAttributes.Static) == 0)
                    continue;
                if (method.RelativeVirtualAddress == 0 ||
                    ReadConstant(pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader()) != expected)
                    throw new BadImageFormatException($"Android CoreLib IL disagrees with {arch}: {name}.");
                facts++;
                return;
            }
            throw new BadImageFormatException($"Missing CoreLib method {name}.");
        }
    }

    // The target constants in .NET 11 are simple IL getters. Accept every
    // ldc.i4 encoding, with optional nops, but never execute target code.
    internal static int? ReadConstant(BlobReader body)
    {
        int? value = null;
        while (body.RemainingBytes > 0)
        {
            var op = (ILOpCode)body.ReadByte();
            if (op == ILOpCode.Nop) continue;
            if (op == ILOpCode.Ret && body.RemainingBytes == 0) return value;
            if (value.HasValue) return null;
            value = op switch
            {
                >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8 => (int)op - (int)ILOpCode.Ldc_i4_0,
                ILOpCode.Ldc_i4_s => body.ReadSByte(),
                ILOpCode.Ldc_i4 => body.ReadInt32(),
                _ => null,
            };
            if (!value.HasValue) return null;
        }
        return null;
    }
}
