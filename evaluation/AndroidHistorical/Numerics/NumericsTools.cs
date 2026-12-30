using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

static class NumericsTools
{
    const string Name = "System.Runtime.Numerics";
    const string Float = "System.Single System.Numerics.BigInteger::op_Explicit(System.Numerics.BigInteger)";
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidDataException(reason);
    }

    // Resolve token numbers and branch targets before comparison. A build against a
    // concrete CoreLib uses that assembly directly instead of the reference facades.
    static string Operand(object? value) => value switch
    {
        null => "",
        Instruction target => "IL_" + target.Offset,
        Instruction[] targets => string.Join(",", targets.Select(t => t.Offset)),
        ParameterDefinition p => "arg" + p.Index,
        VariableDefinition v => "var" + v.Index,
        MethodReference method => $"{method.HasThis}:{method.ExplicitThis}:{method.CallingConvention}:{method.FullName}",
        MemberReference member => member.FullName,
        float f => BitConverter.SingleToInt32Bits(f).ToString("X"),
        double d => BitConverter.DoubleToInt64Bits(d).ToString("X"),
        string text => JsonSerializer.Serialize(text),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
    };

    static string Body(MethodDefinition method)
    {
        if (!method.HasBody) return "";
        var b = method.Body;
        var code = new StringBuilder();
        code.AppendLine($"{b.InitLocals} {b.MaxStackSize} {string.Join(",", b.Variables.Select(v => v.VariableType.FullName))}");
        foreach (var i in b.Instructions)
            code.AppendLine($"{i.OpCode.Code} {Operand(i.Operand)}");
        foreach (var h in b.ExceptionHandlers)
            code.AppendLine($"{h.HandlerType} {h.CatchType} {h.TryStart?.Offset}-{h.TryEnd?.Offset} " +
                            $"{h.HandlerStart?.Offset}-{h.HandlerEnd?.Offset} {h.FilterStart?.Offset}");
        return code.ToString();
    }

    static Dictionary<string, string> Inspect(ModuleDefinition module)
    {
        Check(module.Assembly.Name.FullName == Name + ", Version=11.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a",
              "Wrong assembly identity");
        var types = module.GetTypes().ToArray();
        var methods = types.SelectMany(t => t.Methods).ToArray();
        Check(types.Length == 46 && methods.Length == 878 && methods.All(m => !m.IsPInvokeImpl && !m.IsInternalCall),
              "Unexpected method surface or native interop");
        Check(module.GetType("System.Numerics.BigInteger").Fields.Single(f => f.Name == "_bits").FieldType.FullName
              == "System.UIntPtr[]", "Expected native unsigned limbs");
        return methods.ToDictionary(m => m.FullName, Body);
    }

    static string[] Compare(ModuleDefinition reference, ModuleDefinition other)
    {
        var left = Inspect(reference);
        var right = Inspect(other);
        Check(left.Keys.ToHashSet().SetEquals(right.Keys), "Method set");
        static IEnumerable<string> Fields(ModuleDefinition m) => m.GetTypes().SelectMany(t => t.Fields)
            .Select(f => $"{f.FullName}:{Operand(f.Constant)}:{Convert.ToHexString(f.InitialValue)}")
            .Order(StringComparer.Ordinal);
        Check(Fields(reference).SequenceEqual(Fields(other)), "Field definitions or initializers");
        static IEnumerable<string> Resources(ModuleDefinition m) => m.Resources.Cast<EmbeddedResource>()
            .Select(r => $"{r.Name}:{r.IsPublic}:{Convert.ToHexString(r.GetResourceData())}").Order(StringComparer.Ordinal);
        Check(Resources(reference).SequenceEqual(Resources(other)), "Resources");
        return left.Keys.Where(k => left[k] != right[k]).ToArray();
    }

    static void Prepare(string[] args)
    {
        using var control = ModuleDefinition.ReadModule(args[2]); // Android x86 follows the MONO source branch.
        Check(args.Length == 6, "Expected all four controls");
        foreach (var path in args.Skip(3))
        {
            using var other = ModuleDefinition.ReadModule(path);
            Check(Compare(control, other).SequenceEqual([Float]), "Unexpected four-pack delta " + path);
            string otherBody = Inspect(other)[Float];
            Check(otherBody.Contains("Conv_R_Un"), "Unexpected non-Mono conversion");
            File.WriteAllText(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(path)))) +
                              "-float.il", otherBody);
        }
        var body = Inspect(control)[Float];
        Check(body.Contains("ConvertToDouble") && !body.Contains("Conv_R_Un"), "Wrong Mono conversion");
        File.WriteAllText("mono-float.il", body);
        // Reuse only the common embedded resources and assembly public identity.
        File.WriteAllBytes("identity.public.snk", control.Assembly.Name.PublicKey);
        foreach (EmbeddedResource r in control.Resources) File.WriteAllBytes(r.Name, r.GetResourceData());
        const string strings = "FxResources.System.Runtime.Numerics.SR.resources";
        using var resources = new ResourceReader(strings);
        using var code = new StreamWriter("SR.g.cs", false, new UTF8Encoding(false));
        code.WriteLine("#nullable enable");
        code.WriteLine("namespace FxResources.System.Runtime.Numerics { internal static class SR {} }");
        code.WriteLine("namespace System { internal static partial class SR {");
        code.WriteLine("private static System.Resources.ResourceManager? s_resourceManager;");
        code.WriteLine("internal static System.Resources.ResourceManager ResourceManager => s_resourceManager ??= " +
                       "new System.Resources.ResourceManager(typeof(global::FxResources.System.Runtime.Numerics.SR));");
        foreach (var e in XDocument.Load(args[1], LoadOptions.PreserveWhitespace).Root!.Elements("data"))
        {
            string key = e.Attribute("name")!.Value;
            Check(key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'), key);
            resources.GetResourceData(key, out var kind, out var raw);
            using var reader = new BinaryReader(new MemoryStream(raw));
            Check(kind == "ResourceTypeCode.String" && reader.ReadString() == e.Element("value")!.Value, key);
            code.WriteLine($"internal static string {key} => GetResourceString(\"{key}\");");
        }
        code.WriteLine("} }");
        Console.WriteLine("Android arm, arm64 and x64 differ from x86 only in " + Float);
    }

    static void Audit(string[] args)
    {
        using var control = ModuleDefinition.ReadModule(args[1]);
        using var resolver = new CoreResolver(args[2]);
        using var candidate = ModuleDefinition.ReadModule(args[3], new ReaderParameters { AssemblyResolver = resolver });
        Check(candidate.Attributes == ModuleAttributes.ILOnly &&
              candidate.AssemblyReferences.Single().FullName == resolver.Core.Name.FullName, "Unexpected dependencies");
        static Dictionary<string,string> Facts(ModuleDefinition m) => m.Assembly.CustomAttributes
            .Where(a => a.AttributeType.Name == "AssemblyMetadataAttribute")
            .ToDictionary(a => (string)a.ConstructorArguments[0].Value, a => (string)a.ConstructorArguments[1].Value);
        var expected = Facts(resolver.Core.MainModule);
        var actual = Facts(candidate);
        foreach (string key in new[] { "AndroidABI", "RuntimeIdentifier", "Architecture", "ArchitectureCode", "PointerBits",
                                       "ByteOrder", "ISA", "FloatABI", "RuntimeCommit", "VmrCommit", "Experimental" })
            Check(expected["WindAOT." + key] == actual["WindAOT." + key], "CoreLib mismatch: " + key);
        Check(actual["WindAOT.CoreLibSHA256"] == args[4], "CoreLib digest mismatch");
        var delta = Compare(control, candidate);
        Check(delta.Length == 0, "Body mismatch: " + string.Join(", ", delta.Take(6)));
        foreach (var type in candidate.GetTypeReferences()) Check(type.Resolve() != null, "Unresolved type " + type);
        foreach (var member in candidate.GetMemberReferences()) Check(member.Resolve() != null, "Unresolved member " + member);
        var core = resolver.Core.MainModule;
        var x64 = core.GetType("System.Runtime.Intrinsics.X86.X86Base/X64").Methods.Single(m => m.Name == "get_IsSupported");
        Check(Body(x64).Contains("Ldc_I4_0") && x64.Body.Instructions.Count == 2, "X64 path enabled");
        var vectors = new[] {128, 256, 512}.ToDictionary(n => n.ToString(), n =>
            Body(core.GetType("System.Runtime.Intrinsics.Vector" + n).Methods.Single(m => m.Name == "get_IsHardwareAccelerated")));
        var hardware = candidate.GetMemberReferences().Where(r =>
            r.DeclaringType.FullName.StartsWith("System.Runtime.Intrinsics.", StringComparison.Ordinal))
            .Select(r => r.DeclaringType.GetElementType().FullName).Distinct().Order(StringComparer.Ordinal).ToArray();
        Check(hardware.All(t => t.StartsWith("System.Runtime.Intrinsics.Vector", StringComparison.Ordinal) ||
              t == "System.Runtime.Intrinsics.X86.X86Base/X64"), "Unexpected ISA dependency");
        var fields = candidate.GetTypes().SelectMany(t => t.Fields).Where(f => f.RVA != 0).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new {
            identity = candidate.Assembly.Name.FullName, reference = resolver.Core.Name.FullName,
            controls = "android-x86", methods = Inspect(candidate).Count, changedBodies = delta,
            fieldRvas = fields.Length, fieldBytes = fields.Sum(f => f.InitialValue.Length),
            typeRefs = candidate.GetTypeReferences().Count(), memberRefs = candidate.GetMemberReferences().Count(),
            hardware, x64 = Body(x64), vectors
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    // This is a host semantic check only. Never load the target's CoreLib into CoreCLR.
    static int Execute(string[] args)
    {
        var context = new AssemblyLoadContext("NumericsHostCheck");
        var implementation = context.LoadFromAssemblyPath(args[1]);
        var probe = context.LoadFromAssemblyPath(args[2]);
        var type = probe.GetType("IntegerProbe", true)!;
        var actual = (Type)type.GetMethod("Implementation")!.Invoke(null, null)!;
        Check(actual.Assembly == implementation && implementation.Location == args[1], "Loaded the wrong Numerics DLL");
        return (int)probe.EntryPoint!.Invoke(null, null)!;
    }

    static int Main(string[] args)
    {
        if (args[0] == "prepare") Prepare(args);
        else if (args[0] == "audit") Audit(args);
        else if (args[0] == "execute") return Execute(args);
        else throw new ArgumentException(args[0]);
        return 0;
    }

    sealed class CoreResolver(string path) : IAssemblyResolver
    {
        public AssemblyDefinition Core { get; } = AssemblyDefinition.ReadAssembly(path);
        public AssemblyDefinition Resolve(AssemblyNameReference name) =>
            name.FullName == Core.Name.FullName ? Core : throw new InvalidDataException("Unexpected AssemblyRef " + name);
        public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters options) => Resolve(name);
        public void Dispose() => Core.Dispose();
    }
}
