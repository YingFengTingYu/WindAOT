using System.Text;
using System.Text.RegularExpressions;

namespace Dn2Cpp;

internal static class PrototypeTests
{
    private const string First = "inline int First(int x)";
    private const string Later = "inline int Later(int x)";

    private static string Render(string prefix, string first, string later)
    {
        var header = new StringBuilder(3);
        var methods = new MethodDeclarations();
        methods.Add(header, "First", First, promoted: true, ordinary: false);
        methods.Add(header, "Later", Later, promoted: true, ordinary: false);
        foreach (char c in prefix) header.Append(c);
        methods.AppendGroups(header);
        methods.InsertInlinePrototypes(header, 0, [("First", first), ("Later", later)]);
        return header.ToString();
    }

    public static void Verify()
    {
        string first = "// test\r\n" + First + "\r\n{ return First(x - 1); }\r\n";
        string later = Later + "\n{ return First(x); }\n";
        if (Render("", first, later) != "" || Render("First2 _Later", first, later) != "First2 _Later")
            throw new Exception("Self, preceding or partial references need no prototype");
        if (Render("", First + "\n{ return Later(x); }", later) != Later + ";" + Environment.NewLine)
            throw new Exception("Missing forward reference");
        for (int pad = 0; pad < 40; ++pad)
        {
            string prefix = new string(' ', pad) + "auto p = &First;\r\n";
            if (Render(prefix, first, later) != First + ";" + Environment.NewLine + prefix)
                throw new Exception("Lost earlier address load across a chunk boundary");
        }
        if (!Render("", "int Unexpected();", later).Contains(First + ";") ||
            !Render("A##B", first, later).Contains(Later + ";") ||
            !Render("A??=??=B", first, later).Contains(Later + ";") ||
            !Render("Firs\\  \r\nt", first, later).Contains(First + ";") ||
            !Render("Firs\\\nt", first, later).Contains(First + ";"))
            throw new Exception("Unsafe declaration omission");

        var header = new StringBuilder();
        var methods = new MethodDeclarations();
        for (int i = 0; i < 65; i++)
            methods.Add(header, "Read" + i, $"int Read{i}(const long* a0, int a1)", false, true);
        methods.Add(header, "ReadOther", "int ReadOther(long* a0, int a1)", false, true);
        methods.Add(header, "Get", "DN2CPP_NOINLINE int Get()", false, false);
        methods.AppendGroups(header);
        string text = header.ToString();
        if (!text.Contains("using dn2cpp_method_signature_0 = int(const long* a0, int a1);") ||
            !text.Contains("int ReadOther(long* a0, int a1);") || !text.Contains("DN2CPP_NOINLINE int Get();") ||
            Regex.Count(text, "extern dn2cpp_method_signature_0") != 3 ||
            !Regex.Matches(text, @"\bRead(\d+)[,;]").Select(m => int.Parse(m.Groups[1].Value)).SequenceEqual(Enumerable.Range(0, 65)))
            throw new Exception("Changed method type, declaration count or batch order");
    }
}
