using System.Text;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private static void Check(List<(string Type, string Name)> declarations, params string[] lines)
    {
        var expected = string.Concat(lines.Select(line => $"    DN2CPP_MAYBE_UNUSED {line};{Environment.NewLine}"));
        var sb = new StringBuilder();
        AppendTemporaryDeclarations(sb, declarations);
        if (sb.ToString() != expected)
            throw new InvalidOperationException($"Expected {expected} but emitted {sb}");
    }

    private static void Main()
    {
        PrototypeTests.Verify();
        Check([]);
        Check([("int32_t", "t0"), ("t_Item**", "t1"), ("int32_t", "t2"), ("t_Item*", "t3"),
               ("t_Item**", "t4"), ("t_Item*", "t5"), ("void***", "t6"), ("void***", "t7")],
            "int32_t t0, t2", "t_Item** t1, **t4", "t_Item* t3, *t5", "void*** t6, ***t7");
        Check([("float", "t0"), ("double", "t1"), ("double", "t2"), ("float", "t3"),
               ("Dn2CppObject*", "t4"), ("Dn2CppObject*", "t5")],
            "float t0, t3", "double t1, t2", "Dn2CppObject* t4, *t5");

        foreach (string type in new[] { "Dn2CppHeldException", "Dn2CppSbFormatScope", "t_Item", "const t_Item*",
                     "t_Item* const", "int32_t* const*", "int32_t&", "t_Item&&", "int32_t volatile*",
                     "t_Item* __restrict", "t_Complex<int>*", "t_Outer::Inner*", "NativeHandle*", "auto" })
            Check([("int32_t", "t0"), (type, "t1"), (type, "t2"), ("int32_t", "t3")],
                "int32_t t0", $"{type} t1", $"{type} t2", "int32_t t3");
        foreach (string name in new[] { "t1[3]", "bs0_Ref", "__leave0", "t1_delegate_tag", "t" })
            Check([("int32_t", "t0"), ("int32_t", name), ("int32_t", "t2")],
                "int32_t t0", $"int32_t {name}", "int32_t t2");

        static string Group(int start, int count) =>
            "uintptr_t " + string.Join(", ", Enumerable.Range(start, count).Select(i => $"t{i}"));
        Check(Enumerable.Range(0, 65).Select(i => ("uintptr_t", $"t{i}")).ToList(),
            Group(0, 32), Group(32, 32), Group(64, 1));
        Console.WriteLine("Temporary declaration checks passed.");
    }
}
