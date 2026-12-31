using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private static class Seed
    {
        public static int Value = 19;
    }
    private sealed class Reader
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public int Get() => Seed.Value + 2;
    }
    private static class Stable
    {
        public static readonly int Value = new Reader().Get();
    }

    private static class Mutable
    {
        public static int Value = 2;
    }
    private static class Observed
    {
        public static readonly int Value;
        static Observed() => Value = Mutable.Value + 1;
    }
    private static class Forwarded
    {
        public static readonly int Value;
        static Forwarded() => Value = Observed.Value + 1;
    }
    private static class Addressed
    {
        public static int Value = 3;
    }
    private static class FromAddress
    {
        public static readonly int Value;
        static FromAddress() => Value = Addressed.Value;
    }
    private static class Reflected
    {
        public static int Value = 4;
    }
    private static class FromReflection
    {
        public static readonly int Value;
        static FromReflection() => Value = Reflected.Value;
    }
    private sealed class Hidden
    {
        public static int Number = 5;
    }
    [UnsafeAccessor(UnsafeAccessorKind.StaticField, Name = nameof(Hidden.Number))]
    private static extern ref int Location(Hidden? owner);
    private static class FromAccessor
    {
        public static readonly int Value;
        static FromAccessor() => Value = Hidden.Number;
    }

    private static int effects;
    private sealed class Effect
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public int Read() { effects++; return 12; }
    }
    private static class Dynamic
    {
        public static readonly int Value;
        static Dynamic() => Value = new Effect().Read();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Write()
    {
        Mutable.Value = 40;
        Interlocked.Exchange(ref Addressed.Value, 17);
        typeof(Reflected).GetField(nameof(Reflected.Value))!.SetValue(null, 23);
        Location(null) = 56;
    }

    // Keep the trim-unsafe lookup separate from the allocation site as in
    // the NativeAOT test. An identified allocation is itself a type root.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Lookup(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Usable(Type? type)
    {
        if (type == null) return false;
        try
        {
            RuntimeHelpers.GetUninitializedObject(type);
            return true;
        }
        catch (NotSupportedException) { return false; }
    }

    private static int Main()
    {
        Write();
        if (Forwarded.Value != 42) return 1;
        if (FromAddress.Value != 17) return 2;
        if (FromReflection.Value != 23) return 3;
        if (effects != 0 || Dynamic.Value != 12 || effects != 1) return 4;
        if (Stable.Value != 21) return 5;
        if (FromAccessor.Value != 56) return 7;
        if (Usable(Lookup(typeof(Program), nameof(Reader)))) return 6;
        Console.WriteLine("Read-only dependencies passed");
        return 100;
    }
}
