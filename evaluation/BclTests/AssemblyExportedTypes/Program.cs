using System.Reflection;
using System.Runtime.CompilerServices;
public class Visible { public class Nested {} internal class HiddenNested {} }
internal class Hidden { public class Nested {} }
public class Open<T> {}
internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<Type> Exported(Assembly a) => a.ExportedTypes;

    private static int Main()
    {
        var asm = typeof(Visible).Assembly;
        Type[] expected = [typeof(Visible), typeof(Visible.Nested), typeof(Open<>)];
        Type[] excluded = [typeof(Hidden), typeof(Hidden.Nested), typeof(Visible.HiddenNested), typeof(Open<int>)];
        var exported = Exported(asm).ToArray();
        var method = asm.GetExportedTypes();
        foreach (var t in expected)
            if (!exported.Contains(t) || !method.Contains(t)) throw new Exception("missing " + t);
        foreach (var t in excluded)
            if (exported.Contains(t) || method.Contains(t)) throw new Exception("unexpected " + t);
        if (exported.Length != expected.Length || method.Length != expected.Length) throw new Exception("unexpected count");
        Console.WriteLine("PASS assembly exported type visibility, generic definitions and enumeration");
        return 0;
    }
}
