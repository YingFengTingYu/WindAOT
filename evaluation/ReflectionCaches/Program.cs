using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    internal static bool Alternate;

    static void Main(string[] args)
    {
        Alternate = args.Length != 0;
        Cached.Run();
        Console.WriteLine(Choice.Run());
        if (args.Length > 1) Dynamic.Run();
    }
}

static class Cached
{
    private static readonly Type target = typeof(Entry);
    private static readonly MethodInfo call = target.GetMethod(nameof(Entry.Number))!;
    private static readonly ConstructorInfo make = target.GetConstructor(Type.EmptyTypes)!;
    private static readonly PropertyInfo read = target.GetProperty(nameof(Entry.Total))!;
    private static class Fields
    {
        internal static readonly FieldInfo Counter = typeof(StaticState).GetField(nameof(StaticState.Count))!;
    }

    public static void Run()
    {
        Console.WriteLine(call.Invoke(null, null));
        Console.WriteLine(read.GetValue(make.Invoke(null)));
        Console.WriteLine(Fields.Counter.GetValue(null));
        Fields.Counter.SetValue(null, 73);
        Console.WriteLine(Fields.Counter.GetValue(null));
    }
}

sealed class Entry
{
    readonly int count;
    public Entry() { count = 31; }
    public int Total => count + 2;
    public static int Number() => 29;
    public static int Unused() => -1;
}

static class StaticState
{
    public static int Count;
    static StaticState() { Count = 41; }
}

static class Choice
{
    private static readonly Type? selected;
    static Choice()
    {
        // Re-entry observes the default, then the first write, then the final choice.
        Console.WriteLine(Run());
        selected = typeof(First);
        Console.WriteLine(Run());
        selected = Program.Alternate ? typeof(Other) : typeof(Last);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run() => selected == null ? 0 : (int)selected.GetMethod("Get")!.Invoke(null, null)!;
}

static class First { public static int Get() => 11; }
static class Last { public static int Get() => 17; }
static class Other { public static int Get() => 23; }

// The trim report must keep diagnosing unknown, mutable and address-taken values.
static class Dynamic
{
    private static Type mutable = typeof(Entry);
    private static readonly Type indirect;
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
    private static readonly Type annotated = Choose();
    private static readonly Type copied = annotated;
    static Dynamic()
    {
        indirect = typeof(Entry);
        Check(ref indirect);
    }
    [MethodImpl(MethodImplOptions.NoInlining)] static Type Choose() => typeof(Entry);
    [MethodImpl(MethodImplOptions.NoInlining)] static void Check(ref Type target) => target = typeof(Other);
    public static void Run()
    {
        Console.WriteLine(mutable.GetMethod("Number") != null);
        Console.WriteLine(indirect.GetMethod("Get") != null);
        Console.WriteLine(annotated.GetMethod("Number")!.Invoke(null, null));
        Console.WriteLine(copied.GetMethod("Number")!.Invoke(null, null));
    }
}
