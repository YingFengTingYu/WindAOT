using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Resources;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class CoreLibTools
{
    const string Version = "11.0.1-servicing.26569.104+d203efbcc95e6e682202de9bfe890a1bfd20a3f9";

    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    static void Prepare(string strings, string linker)
    {
        var host = typeof(object).Assembly;
        foreach (string file in new[] { host.Location, linker })
            Check(FileVersionInfo.GetVersionInfo(file).ProductVersion == Version, "Wrong runtime or ILLink version " + file);

        // Assembly identity only. No private key or signing, and no implementation code from the host.
        var id = host.GetName();
        Check(Convert.ToHexString(id.GetPublicKeyToken()!) == "7CEC85D7BEA7798E", "CoreLib identity");
        File.WriteAllBytes("identity.public.snk", id.GetPublicKey()!);

        // Equivalent of the resource accessors generated when building the runtime repository.
        var data = XDocument.Load(strings, LoadOptions.PreserveWhitespace).Root!.Elements("data").ToArray();
        Check(data.Length == 1459, "Unexpected Strings.resx");
        using var writer = new ResourceWriter("System.Private.CoreLib.Strings.resources");
        using var code = new StreamWriter("SR.g.cs", false, new UTF8Encoding(false));
        code.NewLine = "\n";
        code.WriteLine("#nullable enable");
        code.WriteLine("namespace System.Private.CoreLib { internal static class Strings {} }");
        code.WriteLine("namespace System { internal static partial class SR {");
        code.WriteLine("private static global::System.Resources.ResourceManager? s_resourceManager;");
        code.WriteLine("internal static global::System.Resources.ResourceManager ResourceManager => " +
            "s_resourceManager ??= new global::System.Resources.ResourceManager(typeof(global::System.Private.CoreLib.Strings));");
        foreach (var node in data)
        {
            string key = node.Attribute("name")!.Value;
            Check(node.Attribute("type") == null && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'), key);
            writer.AddResource(key, node.Element("value")!.Value);
            code.WriteLine($"internal static string {key} => GetResourceString(\"{key}\");");
        }
        code.WriteLine("} }");
    }

    static int Literal(MethodDefinition m)
    {
        var il = m.Body.Instructions;
        Check(il.Count == 2 && il[1].OpCode.Code == Code.Ret, m.FullName);
        return il[0].OpCode.Code switch
        {
            Code.Ldc_I4_M1 => -1,
            >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => il[0].OpCode.Code - Code.Ldc_I4_0,
            Code.Ldc_I4 or Code.Ldc_I4_S => Convert.ToInt32(il[0].Operand),
            _ => throw new InvalidDataException(m.FullName)
        };
    }

    static void Audit(string file, string target, string platform, string name, int architecture, int bits,
                      string byteOrder, string model)
    {
        using var module = ModuleDefinition.ReadModule(file);
        Check(module.Assembly.Name.FullName == "System.Private.CoreLib, Version=11.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e"
            && module.AssemblyReferences.Count == 0 && module.Attributes == ModuleAttributes.ILOnly, "Unexpected CoreLib identity or flags");
        var attrs = module.Assembly.CustomAttributes;
        var metadata = attrs.Where(c => c.AttributeType.Name == "AssemblyMetadataAttribute")
            .ToDictionary(c => (string)c.ConstructorArguments[0].Value, c => (string)c.ConstructorArguments[1].Value);
        string info = (string)attrs.Single(c => c.AttributeType.Name == "AssemblyInformationalVersionAttribute")
            .ConstructorArguments[0].Value;
        Check(metadata["WindAOT.Target"] == target && metadata["WindAOT.ArchitectureCode"] == architecture.ToString() &&
              metadata["WindAOT.DataModel"] == model && metadata["WindAOT.ByteOrder"] == byteOrder &&
              metadata["WindAOT.PointerBits"] == bits.ToString() && metadata["WindAOT.VmrCommit"] == Version.Split('+')[1] &&
              metadata["WindAOT.RuntimeCommit"] == "ee358105ac01d75539f3b08a5afd8230664af4ff" &&
              info == $"11.0.1-windaot.coreclr.{target.Replace('_', '-')}+{Version.Split('+')[1]}", "Wrong identity or ABI metadata");

        int bytes = bits / 8;
        bool little = byteOrder == "little", windows = platform == "win";
        Check(model == (bits == 32 ? "ILP32" : windows ? "LLP64" : "LP64"), "Data model");
        MethodDefinition Get(string type, string method) => module.GetType(type).Methods.Single(m => m.Name == method);
        FieldDefinition Field(string type, string field) => module.GetType(type).Fields.Single(f => f.Name == field);
        const string Interop = "System.Runtime.InteropServices.";
        Check(Literal(Get(Interop + "RuntimeInformation", "get_ProcessArchitecture")) == architecture, "ProcessArchitecture");
        if (architecture >= 0)
            Check(Convert.ToInt32(Field(Interop + "Architecture", name).Constant) == architecture, "Architecture");
        Check(module.GetType(Interop + "Architecture").Fields.Count(f => f.Name.StartsWith("Wind", StringComparison.Ordinal))
            == (architecture >= 100 ? 1 : 0), "Unexpected private enum");
        string osName = platform.Replace("simulator", "", StringComparison.Ordinal);
        foreach (var (os, id) in new[] { ("Linux", "linux"), ("Android", "android"), ("Windows", "win"),
                     ("MacOS", "osx"), ("IOS", "ios"), ("MacCatalyst", "maccatalyst"),
                     ("TvOS", "tvos"), ("WatchOS", "watchos") })
            Check(Literal(Get("System.OperatingSystem", "Is" + os)) ==
                (osName == id || os == "IOS" && osName == "maccatalyst" ? 1 : 0), "OperatingSystem.Is" + os);
        foreach (string type in new[] { "System.IntPtr", "System.UIntPtr", Interop + "NFloat" })
            Check(Literal(Get(type, "get_Size")) == bytes, type + ".Size");
        Check(Field(Interop + "CLong", "_value").FieldType.FullName == (windows ? "System.Int32" : "System.IntPtr"), "CLong");
        Check(Field(Interop + "CULong", "_value").FieldType.FullName == (windows ? "System.UInt32" : "System.UIntPtr"), "CULong");
        Check(Field(Interop + "NFloat", "_value").FieldType.FullName == (bits == 32 ? "System.Single" : "System.Double"), "NFloat");
        var init = module.GetType("System.BitConverter").Methods.SingleOrDefault(m => m.Name == ".cctor");
        if (little)
        {
            var endian = init!.Body.Instructions;
            Check(endian.Count == 3 && endian[0].OpCode.Code == Code.Ldc_I4_1 && endian[1].OpCode.Code == Code.Stsfld &&
                ((FieldReference)endian[1].Operand).Name == "IsLittleEndian" && endian[2].OpCode.Code == Code.Ret, "LE initialization");
        }
        else
            Check(init == null && Field("System.BitConverter", "IsLittleEndian").IsInitOnly, "BE initialization");
        foreach (string type in new[] { "System.Int128", "System.UInt128" })
            Check(module.GetType(type).Fields.Where(f => !f.IsStatic).Select(f => f.Name)
                .SequenceEqual(little ? new[] { "_lower", "_upper" } : new[] { "_upper", "_lower" }), type);
        Check(Field("System.Decimal/DecCalc", "umid").Offset == (little ? 12 : 8) &&
              Field("System.Decimal/DecCalc", "ulo").Offset == (little ? 8 : 12), "Decimal");
        var read = module.GetType("System.Threading.Volatile").Methods.Single(m => m.Name == "Read" && m.ReturnType.FullName == "System.Int64");
        Check(read.Body.Instructions.Any(i => i.Operand is MethodReference r && r.FullName.Contains("Interlocked::CompareExchange(")) == (bytes == 4),
            "Volatile.Read(Int64)");
        const string Table = "System.Runtime.CompilerServices.MethodTable";
        Check(Field(Table, "ParentMethodTable").Offset == 16 && Field(Table, "AuxiliaryData").Offset == 16 + 2 * bytes &&
              Field(Table, "ElementType").Offset == 16 + 4 * bytes && Field(Table, "InterfaceMap").Offset == 16 + 5 * bytes,
              "CoreCLR MethodTable layout");

        Check(module.Resources.Count == 4 && module.Resources.All(r => r.IsPublic), "Manifest resources");
        var roots = (EmbeddedResource)module.Resources.Single(r => r.Name == "ILLink.Descriptors.xml");
        var descriptors = XDocument.Load(roots.GetResourceStream());
        // Architecture.Arm is also reported by Linux ARMv5TE. The private VM
        // unwind context is available only for upstream CoreCLR CPU ports.
        bool hasNativeContext = target.Split('-')[^1] is "x86" or "x64" or "arm" or "arm64"
            or "loongarch64" or "riscv64";
        foreach (string type in new[] { "System.Runtime.EH", "System.Runtime.EH/ExInfo",
                  "System.Runtime.ExceptionServices.InternalCalls", "System.Runtime.StackFrameIterator" })
        {
            Check((module.GetType(type) != null) == hasNativeContext, "Unexpected VM surface for " + type);
            Check(descriptors.Descendants("type").Any(t => (string?)t.Attribute("fullname") == type) == hasNativeContext,
                  "Unexpected VM descriptor for " + type);
        }
        var subs = (EmbeddedResource)module.Resources.Single(r => r.Name == "ILLink.Substitutions.xml");
        var doc = XDocument.Load(subs.GetResourceStream());
        foreach (string type in new[] { "System.IntPtr", "System.UIntPtr" })
        {
            var size = doc.Descendants("type").Where(t => (string?)t.Attribute("fullname") == type)
                .Elements("method").Single(m => (string?)m.Attribute("signature") == "System.Int32 get_Size()");
            Check((int)size.Attribute("value")! == bytes, "Wrong width in substitutions");
        }
        Check(doc.Descendants("field").Any(f => (string?)f.Attribute("name") == "IsLittleEndian" &&
              (string?)f.Attribute("value") == "true") == little, "Wrong endian substitution");
        Check(doc.Descendants("assembly").Count(a => (string?)a.Attribute("feature") == "System.Resources.UseSystemResourceKeys") == 2,
            "Missing resource key substitutions");
        var methods = module.GetTypes().SelectMany(t => t.Methods).ToArray();
        foreach (var (family, enabled) in new[] { ("Arm", architecture == 3), ("X86", architecture is 0 or 1), ("Wasm", false) })
        {
            var getters = methods.Where(m => m.Name == "get_IsSupported" &&
                m.DeclaringType.FullName.StartsWith("System.Runtime.Intrinsics." + family + ".", StringComparison.Ordinal)).ToArray();
            Check(getters.Length != 0 && (enabled ? getters.Any(m => m.Body.Instructions[0].OpCode.Code == Code.Call)
                : getters.All(m => Literal(m) == 0)), family + " intrinsics");
        }
        var signatures = methods.Select(m => m.FullName).Order(StringComparer.Ordinal).ToArray();
        var imports = methods.Where(m => m.IsPInvokeImpl)
            .Select(m => m.PInvokeInfo.Module.Name + "!" + m.PInvokeInfo.EntryPoint + " " + m.FullName).Order(StringComparer.Ordinal).ToArray();
        var internalCalls = methods.Where(m => m.IsInternalCall).Select(m => m.FullName).Order(StringComparer.Ordinal).ToArray();
        string Save(string path, string[] lines)
        {
            byte[] data = Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
            File.WriteAllBytes(path, data);
            return Convert.ToHexStringLower(SHA256.HashData(data));
        }
        Check(imports.Any(s => s.StartsWith("QCall!", StringComparison.Ordinal)) && internalCalls.Length != 0, "Missing CoreCLR interop");
        File.WriteAllText("audit.json", JsonSerializer.Serialize(new
        {
            metadata, architecture, pointerBytes = bytes, littleEndian = little, mvid = module.Mvid,
            methods = signatures.Length, internalCalls = internalCalls.Length, declaredImports = imports.Length,
            signaturesSha256 = Save("signatures.txt", signatures), importsSha256 = Save("imports.txt", imports),
            internalCallsSha256 = Save("icalls.txt", internalCalls)
        }, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n");
    }

    // Optional differential control. The official DLL can contain ReadyToRun
    // code. Read its metadata only, and never load either assembly into the CLR.
    static void Compare(string candidate, string reference)
    {
        using var built = ModuleDefinition.ReadModule(candidate);
        using var stock = ModuleDefinition.ReadModule(reference);
        Check(stock.Assembly.Name.FullName == built.Assembly.Name.FullName &&
              FileVersionInfo.GetVersionInfo(reference).ProductVersion == Version, "Official reference identity");
        Check(built.Attributes == ModuleAttributes.ILOnly &&
              built.Assembly.CustomAttributes.Any(a => a.AttributeType.Name == "AssemblyMetadataAttribute" &&
                 (string)a.ConstructorArguments[0].Value == "WindAOT.Target"), "Expected a WindAOT CoreLib candidate");

        static string[] Surface(ModuleDefinition module) =>
            module.GetTypes().SelectMany(t =>
                t.Methods.Select(m => m.IsPInvokeImpl
                    ? $"P {m.PInvokeInfo.Module.Name}!{m.PInvokeInfo.EntryPoint} {(int)m.PInvokeInfo.Attributes} {m.FullName}"
                    : (m.IsInternalCall ? "I " : "M ") + m.FullName)
                .Concat(t.Fields.Select(f => $"F {f.Offset} {f.FullName}"))
                .Append($"T {t.ClassSize} {t.PackingSize} {t.FullName}"))
            .Order(StringComparer.Ordinal).ToArray();
        string[] actual = Surface(built), expected = Surface(stock);
        if (!actual.SequenceEqual(expected))
        {
            foreach (string line in expected.Except(actual).Take(10)) Console.Error.WriteLine("- " + line);
            foreach (string line in actual.Except(expected).Take(10)) Console.Error.WriteLine("+ " + line);
            throw new InvalidDataException($"CoreLib surface mismatch ({expected.Length} expected, {actual.Length} actual)");
        }
        Console.WriteLine($"Matched {actual.Length} declarations in {reference}");
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "prepare") Prepare(args[1], args[2]);
            else if (args.Length == 9 && args[0] == "audit")
                Audit(args[1], args[2], args[3], args[4], int.Parse(args[5]), int.Parse(args[6]), args[7], args[8]);
            else if (args.Length == 3 && args[0] == "compare") Compare(args[1], args[2]);
            else throw new ArgumentException("Expected prepare, audit or compare");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
