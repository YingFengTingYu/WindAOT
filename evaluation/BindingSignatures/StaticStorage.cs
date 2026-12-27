using System.Reflection;
using System.Runtime.CompilerServices;

namespace BindingSignatures;

internal static class StaticStorage
{
    private static int initializations;
    private static int failures;

    private sealed class Token(int id) { public int Id = id; }

    private sealed class Pair
    {
        public static Token? First = null;
        public static Token? Second = null;
    }

    private sealed class State<T> where T : class
    {
        public static T? Current = null;
        public static object? Alternate = null;
        public static readonly object Marker = new Token(10);
        [ThreadStatic] public static object? Local;

        static State() { initializations++; }
    }

    private sealed class Fault
    {
        public static object? Current = null;

        static Fault()
        {
            failures++;
            throw new InvalidOperationException("Expected initializer error");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Publish(FieldInfo field) => field.SetValue(null, new Token(42));

    public static void Verify()
    {
        var current = typeof(State<Token>).GetField("Current")!;
        var other = typeof(State<object>).GetField("Current")!;
        var alternate = typeof(State<Token>).GetField("Alternate")!;
        var readOnly = typeof(State<Token>).GetField("Marker")!;
        var local = typeof(State<Token>).GetField("Local")!;
        if (!current.IsStatic || current.FieldType != typeof(Token) || !readOnly.IsInitOnly || initializations != 0)
            throw new Exception("Resolved a field by initializing its owner");
        Publish(current);
        GC.Collect();
        if (initializations != 1 || ((Token)current.GetValue(new object())!).Id != 42 || State<Token>.Current!.Id != 42)
            throw new Exception("Lost reference or guard on a closed static field");
        var marker = other.GetValue(null);
        if (initializations != 2 || marker != null)
            throw new Exception("A static initializer crossed generic owners");
        var second = new Token(19);
        other.SetValue(null, second);
        alternate.SetValue(null, second);
        try { current.SetValue(null, "wrong"); throw new Exception("Accepted a foreign field value"); }
        catch (ArgumentException) { }
        try { readOnly.SetValue(null, second); throw new Exception("Changed a readonly static"); }
        catch (FieldAccessException) { }
        if (State<object>.Current != second || State<Token>.Alternate != second || State<Token>.Current!.Id != 42 ||
            readOnly.GetValue(null) != State<Token>.Marker || ((Token)State<Token>.Marker).Id != 10)
            throw new Exception("Lost static storage or changed field checks");
        local.SetValue(null, second);
        bool isolated = false;
        var thread = new Thread(() =>
        {
            if (local.GetValue(null) != null) return;
            local.SetValue(null, new Token(23));
            isolated = ((Token)State<Token>.Local!).Id == 23;
        });
        thread.Start();
        thread.Join();
        if (!isolated || State<Token>.Local != second || initializations != 2)
            throw new Exception("Thread-static storage was shared");
        State<Token>.Local = null;
        if (local.GetValue(null) != null) throw new Exception("Stale thread-static value");
        current.SetValue(null, null);
        if (State<Token>.Current != null || State<object>.Current != second)
            throw new Exception("Static reset crossed owners");

        // Discover the owner from an allocation, without a typeof preference.
        var pair = new Pair().GetType();
        var firstSlot = pair.GetField(nameof(Pair.First))!;
        var secondSlot = pair.GetField(nameof(Pair.Second))!;
        Publish(firstSlot);
        secondSlot.SetValue(null, second);
        GC.Collect();
        if (Pair.First?.Id != 42 || Pair.Second != second || firstSlot.GetValue(null) != Pair.First ||
            secondSlot.GetValue(null) != Pair.Second)
            throw new Exception("Identically typed static fields lost their own addresses");

        var bad = typeof(Fault).GetField("Current")!;
        try { bad.GetValue(null); throw new Exception("Failed initializer returned a value"); }
        catch (TargetInvocationException e) when (e.InnerException is TypeInitializationException) { }
        try { _ = Fault.Current; throw new Exception("Failed initializer did not stay failed"); }
        catch (TypeInitializationException) { }
        if (failures != 1) throw new Exception("Initializer retried");
    }
}
