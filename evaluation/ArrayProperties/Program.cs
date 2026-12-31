using System.Reflection;

const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
if (typeof(int[]).GetProperties().Length != 7 || typeof(string[,]).GetProperties().Length != 7)
    throw new Exception("public array properties");
if (typeof(int[]).GetProperties(declared).Length != 0 || typeof(string[,]).GetProperty("Rank", declared) != null)
    throw new Exception("declared-only properties");
var length = typeof(int[]).GetProperty("Length");
var rank = typeof(string[,]).GetProperty("Rank");
if (length.DeclaringType != typeof(Array) || length.ReflectedType != typeof(int[])
    || rank.DeclaringType != typeof(Array) || rank.ReflectedType != typeof(string[,]))
    throw new Exception("declaring and reflected types");
if ((int)length.GetValue(new int[5]) != 5 || (int)rank.GetValue(new string[1, 1]) != 2)
    throw new Exception("array property invocation");
Console.WriteLine("PASS inherited array properties");
return 100;
