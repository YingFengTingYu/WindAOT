using System.Reflection;

namespace BindingSignatures;

internal static class SharedFields
{
    private sealed class First { }
    private sealed class Second { }

    private sealed class Slots<T> where T : class
    {
        public T? Item = null;
        public int Count = 0;
        public object? Other = null;
        public static T? Root = null;
    }

    public static void Verify()
    {
        var a = new Slots<First>();
        var b = new Slots<Second>();
        var first = new First();
        var second = new Second();
        var left = typeof(Slots<First>).GetField("Item")!;
        var right = typeof(Slots<Second>).GetField("Item")!;
        if (left == right || left.FieldType != typeof(First) || right.FieldType != typeof(Second)
            || left.DeclaringType != a.GetType() || right.DeclaringType != b.GetType()
            || left.MetadataToken != right.MetadataToken)
            throw new Exception("Lost a closed field signature");
        left.SetValue(a, first);
        right.SetValue(b, second);
        var lCount = typeof(Slots<First>).GetField("Count")!;
        var rCount = typeof(Slots<Second>).GetField("Count")!;
        lCount.SetValue(a, 42);
        rCount.SetValue(b, -7);
        typeof(Slots<First>).GetField("Other")!.SetValue(a, b);
        typeof(Slots<Second>).GetField("Other")!.SetValue(b, a);
        var lRoot = typeof(Slots<First>).GetField("Root")!;
        var rRoot = typeof(Slots<Second>).GetField("Root")!;
        lRoot.SetValue(null, first);
        rRoot.SetValue(null, second);
        GC.Collect();
        if (a.Item != first || b.Item != second || left.GetValue(a) != first || right.GetValue(b) != second
            || a.Count != 42 || b.Count != -7 || (int)lCount.GetValue(a)! != 42 || (int)rCount.GetValue(b)! != -7
            || a.Other != b || b.Other != a || Slots<First>.Root != first || Slots<Second>.Root != second
            || lRoot.GetValue(null) != first || rRoot.GetValue(null) != second)
            throw new Exception("Generic instance or static storage mismatch");

        try { left.SetValue(b, first); throw new Exception("Accepted wrong receiver"); }
        catch (ArgumentException) { }
        try { right.SetValue(b, first); throw new Exception("Accepted wrong field type"); }
        catch (ArgumentException) { }
        try { left.GetValue(null); throw new Exception("Accepted null receiver"); }
        catch (TargetException) { }
        left.SetValue(a, null);
        rCount.SetValue(b, null);
        if (a.Item != null || b.Item != second || a.Count != 42 || b.Count != 0)
            throw new Exception("Wrong value after resetting a field");
    }
}
