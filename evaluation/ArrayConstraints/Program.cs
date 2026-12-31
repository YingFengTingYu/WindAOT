using System.Reflection;

enum Count : int { Zero }
class Root { }
sealed class Leaf : Root { }

static class Program
{
    public static Type Project<T, U>() where T : U => typeof(T);

    static void Test(Type source, Type target, bool expected, string label)
    {
        if (target.IsAssignableFrom(source) != expected) throw new Exception(label + " cast");
        var definition = typeof(Program).GetMethod(nameof(Project))!;
        try
        {
            var method = definition.MakeGenericMethod(source, target);
            if (!expected || (Type)method.Invoke(null, null)! != source) throw new Exception(label + " method");
        }
        catch (ArgumentException) when (!expected) { }
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        Test(typeof(int[]), typeof(IEnumerable<int>), true, "enumerable");
        Test(typeof(uint[]), typeof(IList<int>), true, "unsigned list");
        Test(typeof(string[]), typeof(ICollection<object>), true, "reference collection");
        Test(typeof(byte[]), typeof(IReadOnlyCollection<sbyte>), true, "signed read-only collection");
        Test(typeof(Count[]), typeof(IReadOnlyList<int>), true, "enum read-only list");
        Test(typeof(int[,]), typeof(System.Collections.IEnumerable), true, "non-generic rectangular");
        Test(typeof(ushort[]), typeof(short[]), true, "unsigned elements");
        Test(typeof(int[]), typeof(Array), true, "array base");
        Test(typeof(string[][]), typeof(object[][]), true, "jagged covariance");
        Test(typeof(int[,]), typeof(IEnumerable<int>), false, "rectangular generic");
        Test(typeof(int[]), typeof(IEnumerable<object>), false, "no boxing");
        Test(typeof(char[]), typeof(IList<ushort>), false, "character");
        Test(typeof(bool[]), typeof(IEnumerable<byte>), false, "boolean");
        Test(typeof(float[]), typeof(int[]), false, "single");
        Test(typeof(int[]), typeof(long[]), false, "no widening");
        Test(typeof(int[]), typeof(IEnumerator<int>), false, "enumerator");
        Test(typeof(Leaf[][,,]), typeof(IEnumerable<Root[,,]>), true, "nested rectangular covariance");
        Test(typeof(IEnumerable<Leaf[,,]>), typeof(IEnumerable<Root[,,]>), true, "variant rectangular");
        Test(typeof(IEnumerable<Leaf[][,,]>), typeof(IEnumerable<Root[,,]>), false, "variant rank mismatch");
        Test(typeof(IEnumerable<Root[,,]>), typeof(IEnumerable<Leaf[,,]>), false, "variant reverse");
        Test(typeof(IEnumerable<Leaf[]>), typeof(IEnumerable<Array>), true, "array as base argument");
        Test(typeof(IEnumerable<Leaf[]>), typeof(IEnumerable<IEnumerable<Root>>), true, "array as variant argument");
        Test(typeof(IEnumerable<int[]>), typeof(IEnumerable<IEnumerable<object>>), false, "no nested boxing");
        Test(typeof(IEnumerable<int[,]>), typeof(IEnumerable<IEnumerable<int>>), false, "no rectangular list");
        Test(typeof(IEnumerable<uint[]>), typeof(IEnumerable<IList<int>>), true, "array reduced argument");
        return 100;
    }
}
