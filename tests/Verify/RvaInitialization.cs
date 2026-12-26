using Mono.Cecil;
using Mono.Cecil.Cil;

internal static partial class Program
{
    private static void CheckRvaInitialization(string dll, string directory)
    {
        string fixture = Path.Combine(directory, "rva-input.dll");
        using (var module = ModuleDefinition.ReadModule(dll))
        {
            var owner = module.GetType("RvaProbe");
            Assert(owner.IsBeforeFieldInit, "Expected a beforefieldinit fixture.");
            var data = owner.Fields.Single(f => f.Name == "Data");
            data.Attributes |= FieldAttributes.HasFieldRVA;
            data.InitialValue = [93];
            module.Write(fixture);
        }
        using (var copy = ModuleDefinition.ReadModule(fixture))
        {
            var method = copy.GetType("RvaProbe").Methods.Single(m => m.Name == "Address");
            Assert(method.Body.Instructions.Any(i => i.OpCode.Code == Code.Ldsflda &&
                i.Operand is FieldDefinition { RVA: > 0 }), "Expected an address load of an RVA field.");
        }
        Compile(fixture, directory, "x64", ["--entry", "RvaProbe::NoField", "--check"]);
        var result = Compile(fixture, directory, "x64", ["--entry", "RvaProbe::Address", "--check"], 1);
        Assert(result.Output.Contains("RvaProbe::.cctor", StringComparison.Ordinal) &&
            result.Output.Contains("ReadAllText", StringComparison.Ordinal), result.Output);
    }
}
