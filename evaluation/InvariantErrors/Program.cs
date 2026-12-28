using System.Globalization;
using System.Text;

static class Program
{
    // ASCII only. Escape every non-ASCII UTF-16 unit, including unpaired surrogates.
    static string Quote(string? s)
    {
        if (s is null) return "-";
        var b = new StringBuilder("[");
        const string Hex = "0123456789ABCDEF";
        foreach (char c in s)
        {
            if (c is >= ' ' and <= '~' and not '\\' and not '[' and not ']' and not '|')
                b.Append(c);
            else
                b.Append("\\u").Append(Hex[c >> 12]).Append(Hex[(c >> 8) & 15])
                    .Append(Hex[(c >> 4) & 15]).Append(Hex[c & 15]);
        }
        return b.Append(']').ToString();
    }

    static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);

    static void Probe(string title, Func<CultureInfo> make)
    {
        try
        {
            var value = make();
            Console.WriteLine(title + "|ok|" + Quote(value.Name) + "|" + Num(value.LCID));
        }
        catch (CultureNotFoundException e)
        {
            int? id = e.InvalidCultureId;
            Console.WriteLine(title + "|CultureNotFoundException|" + Quote(e.ParamName)
                + "|" + Quote(e.InvalidCultureName) + "|" + (id.HasValue ? Num(id.Value) : "-")
                + "|" + Quote(e.Message));
        }
        catch (ArgumentNullException e) { Console.WriteLine(title + "|ArgumentNullException|" + Quote(e.ParamName) + "|-|-|" + Quote(e.Message)); }
        catch (ArgumentOutOfRangeException e) { Console.WriteLine(title + "|ArgumentOutOfRangeException|" + Quote(e.ParamName) + "|-|-|" + Quote(e.Message)); }
        catch (ArgumentException e) { Console.WriteLine(title + "|ArgumentException|" + Quote(e.ParamName) + "|-|-|" + Quote(e.Message)); }
    }

    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        foreach (var name in new string?[] { null, "", "und", "UND", "C", "tr-TR", "eN-us",
            "zh-CN", "zz-ZZ", "sr-Latn-RS", "en/US", "EN:a", "A\0B", "\u4E2D-\u02AE", new string('Q', 86) })
        {
            var text = Quote(name);
            Probe("new " + text, () => new CultureInfo(name!));
            Probe("new-false " + text, () => new CultureInfo(name!, false));
            Probe("get " + text, () => CultureInfo.GetCultureInfo(name!));
            Probe("get-false " + text, () => CultureInfo.GetCultureInfo(name!, false));
            Probe("get-true " + text, () => CultureInfo.GetCultureInfo(name!, true));
        }
        foreach (int id in new[] { int.MinValue, -1, 0, 1, 4, 126, 127, 1024, 1033, 1055,
            2048, 3072, 4096, 4097, 65536, 1048575, 1048576, int.MaxValue })
        {
            var text = Num(id);
            Probe("new-id " + text, () => new CultureInfo(id));
            Probe("new-id-false " + text, () => new CultureInfo(id, false));
            Probe("get-id " + text, () => CultureInfo.GetCultureInfo(id));
        }
    }
}
