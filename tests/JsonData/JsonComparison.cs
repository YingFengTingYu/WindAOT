using System.Text.Json;

static class JsonComparison
{
    private static void Compare(string a, string b)
    {
        using var left = JsonDocument.Parse(a);
        using var right = JsonDocument.Parse(b);
        Console.WriteLine(JsonElement.DeepEquals(left.RootElement, right.RootElement));
        Console.WriteLine(JsonElement.DeepEquals(right.RootElement, left.RootElement));
    }

    internal static void Check()
    {
        Compare("""{"a":1,"b":[true,"a"],"a":2}""", """{"b":[true,"\u0061"],"a":1.0,"a":2e+0}""");
        Compare("""{"a":1,"b":0,"a":2}""", """{"a":2,"a":1,"b":0}""");
        Compare("""{"a":1,"a":1}""", """{"b":1,"a":1}""");
        Compare("""[true,null,"A"]""", """[true,null,"a"]""");
        Compare("[1,2]", "[2,1]");
        Compare("[null]", "[false]");
        Compare("[-0.0,0.001200,1.20E3]", "[0e-1000,12e-4,1200]");
        Compare("9007199254740992", "9007199254740993");
        Compare("1e-999", "0");
        Compare("1.234567890123456789012345678901", "1234567890123456789012345678901e-30");
        try { Compare("1e2147483648", "1"); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("large exponent"); }
        try { Console.WriteLine(JsonElement.DeepEquals(default, default)); }
        catch (InvalidOperationException) { Console.WriteLine("undefined"); }
        var doc = JsonDocument.Parse("[1]");
        var child = doc.RootElement[0];
        doc.Dispose();
        try { Console.WriteLine(JsonElement.DeepEquals(child, child)); }
        catch (ObjectDisposedException) { Console.WriteLine("disposed"); }
    }
}
