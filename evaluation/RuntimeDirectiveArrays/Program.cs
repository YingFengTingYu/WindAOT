using System.Reflection;
foreach (string name in args) {
    var t = Type.GetType(name, throwOnError: true)!;
    Console.WriteLine($"{t.FullName}|{t.GetArrayRank()}|{t.IsSZArray}|{t.BaseType!.FullName}|{t.GetElementType()!.FullName}");
    var prop = t.GetProperty("Length") ?? throw new Exception("Missing Length property");
    var method = t.GetMethod("GetLength", new[] { typeof(int) }) ?? throw new Exception("Missing GetLength method");
    Console.WriteLine($"{prop.PropertyType.FullName}|{method.ReturnType.FullName}");
    var a = Array.CreateInstance(t.GetElementType()!, Enumerable.Repeat(2, t.GetArrayRank()).ToArray());
    Console.WriteLine($"{a.GetType() == t}|{a.Length}");
}
