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

    static void Audit(string file, string abi, int architecture, int bytes)
    {
        using var module = ModuleDefinition.ReadModule(file);
        Check(module.Assembly.Name.FullName == "System.Private.CoreLib, Version=11.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e"
            && module.AssemblyReferences.Count == 0 && module.Attributes == ModuleAttributes.ILOnly, "Unexpected CoreLib identity or flags");
        var metadata = module.Assembly.CustomAttributes.Where(c => c.AttributeType.Name == "AssemblyMetadataAttribute")
            .ToDictionary(c => (string)c.ConstructorArguments[0].Value, c => (string)c.ConstructorArguments[1].Value);
        Check(metadata["WindAOT.Experimental"] == "true" && metadata["WindAOT.AndroidABI"] == abi &&
            metadata["WindAOT.RuntimeIdentifier"] == "windaot-experimental-android-" + abi &&
            metadata["WindAOT.PointerBits"] == (8 * bytes).ToString() && metadata["WindAOT.ByteOrder"] == "little", "ABI metadata");

        MethodDefinition Get(string type, string name) => module.GetType(type).Methods.Single(m => m.Name == name);
        int Literal(MethodDefinition m)
        {
            var il = m.Body.Instructions;
            Check(il.Count == 2 && il[1].OpCode.Code == Code.Ret, m.FullName);
            return il[0].OpCode.Code switch
            {
                Code.Ldc_I4_0 => 0, Code.Ldc_I4_4 => 4, Code.Ldc_I4_8 => 8,
                Code.Ldc_I4 or Code.Ldc_I4_S => Convert.ToInt32(il[0].Operand),
                _ => throw new InvalidDataException(m.FullName)
            };
        }
        var arch = Get("System.Runtime.InteropServices.RuntimeInformation", "get_ProcessArchitecture");
        var field = module.GetType("System.Runtime.InteropServices.Architecture").Fields.Single(f => f.Name == metadata["WindAOT.Architecture"]);
        Check(Literal(arch) == architecture && Convert.ToInt32(field.Constant) == architecture, "Architecture");
        if (abi == "riscv64")
        {
            Check(architecture == 9 && bytes == 8 && field.Name == "RiscV64" && metadata["WindAOT.ArchitectureCode"] == "9" &&
                metadata["WindAOT.ISA"] == "RV64GC LP64D" && metadata["WindAOT.FloatABI"] == "hard", "RISC-V target metadata");
            Check(!field.DeclaringType.Fields.Any(f => f.Name.StartsWith("Wind", StringComparison.Ordinal)), "Unexpected legacy overlay");
        }
        Check(Literal(Get("System.IntPtr", "get_Size")) == bytes && Literal(Get("System.UIntPtr", "get_Size")) == bytes, "Pointer size");
        var endian = Get("System.BitConverter", ".cctor").Body.Instructions;
        Check(endian.Count == 3 && endian[0].OpCode.Code == Code.Ldc_I4_1 && endian[1].OpCode.Code == Code.Stsfld &&
            ((FieldReference)endian[1].Operand).Name == "IsLittleEndian" && endian[2].OpCode.Code == Code.Ret, "Byte order");
        var methods = module.GetTypes().SelectMany(t => t.Methods).ToArray();
        var arm = methods.Where(m => m.DeclaringType.FullName.StartsWith("System.Runtime.Intrinsics.Arm.", StringComparison.Ordinal)
            && m.Name == "get_IsSupported").ToArray();
        Check(arm.Length == 28 && arm.All(m => Literal(m) == 0), "Unexpected ARM hardware intrinsic");
        var read = module.GetType("System.Threading.Volatile").Methods.Single(m => m.Name == "Read" && m.ReturnType.FullName == "System.Int64");
        Check(read.Body.Instructions.Any(i => i.Operand is MethodReference r && r.FullName.Contains("Interlocked::CompareExchange(")) == (bytes == 4),
            "Volatile.Read(Int64)");
        Check(module.Resources.Count == 4 && module.Resources.All(r => r.IsPublic), "Manifest resources");
        var subs = (EmbeddedResource)module.Resources.Single(r => r.Name == "ILLink.Substitutions.xml");
        var doc = XDocument.Load(subs.GetResourceStream());
        foreach (string type in new[] { "System.IntPtr", "System.UIntPtr" })
        {
            var size = doc.Descendants("type").Where(t => (string?)t.Attribute("fullname") == type)
                .Elements("method").Single(m => (string?)m.Attribute("signature") == "System.Int32 get_Size()");
            Check((int)size.Attribute("value")! == bytes, "Wrong width in substitutions");
        }
        Check(doc.Descendants("assembly").Count(a => (string?)a.Attribute("feature") == "System.Resources.UseSystemResourceKeys") == 2,
            "Missing resource key substitutions");
        var imports = methods.Where(m => m.IsPInvokeImpl).Select(m => m.PInvokeInfo.Module.Name + "!" + m.PInvokeInfo.EntryPoint)
            .OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Check(imports.Length == 136 && methods.Count(m => m.IsInternalCall) == 366, "Unexpected interop surface");
        // Ordinal-sorted module!entry strings in the four stock Android Mono 11.0.1 packs.
        var fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", imports)));
        Check(Convert.ToHexString(fingerprint) == "79D13162D94E13733E545842AF69D6CBC355D6A4FDDF2EBEC1FCF74EEE72186F",
            "P/Invoke declarations differ from the matched Mono runtime");
        File.WriteAllLines("imports.txt", imports);
        File.WriteAllText("audit.json", JsonSerializer.Serialize(new
        {
            metadata, architecture, pointerBytes = bytes, littleEndian = true, armIntrinsicsFalse = arm.Length,
            methods = methods.Length, internalCalls = methods.Count(m => m.IsInternalCall), declaredImports = imports.Length
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "prepare") Prepare(args[1], args[2]);
            else if (args.Length == 5 && args[0] == "audit") Audit(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]));
            else throw new ArgumentException("Expected prepare or audit");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
