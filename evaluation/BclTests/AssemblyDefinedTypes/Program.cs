using System.Reflection;
using System.Runtime.CompilerServices;
public class Visible { public class Nested {} internal class HiddenNested {} }
internal class Hidden { public class Nested {} }
public class Open<T> {}
internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<TypeInfo> Defined(Assembly a) => a.DefinedTypes;
    private static int Main()
    {
        Type[] expected = [typeof(Visible), typeof(Visible.Nested), typeof(Visible.HiddenNested),
            typeof(Hidden), typeof(Hidden.Nested), typeof(Open<>), typeof(Program)];
        Type[] excluded = [typeof(Open<int>), typeof(Visible[]), typeof(Open<>).GetGenericArguments()[0]];
        var values = Defined(typeof(Visible).Assembly).ToArray();
        Type[] types = new Type[values.Length];
        for (int i = 0; i < values.Length; ++i)
            types[i] = values[i].AsType();
        foreach (var t in expected)
            if (!types.Contains(t)) throw new Exception("missing " + t);
        foreach (var t in excluded)
            if (types.Contains(t)) throw new Exception("unexpected " + t);
        if(types.Length != expected.Length) throw new Exception("unexpected count "+types.Length);
        Console.WriteLine("PASS assembly defined types include nonpublic definitions and exclude constructed shapes");
        return 0;
    }
}
