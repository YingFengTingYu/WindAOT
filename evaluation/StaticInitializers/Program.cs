using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

static class Numbers
{
    public static long Min = long.MinValue;
    public static uint Flags = 0xfedcba98;
    public static sbyte Narrow = -17;
    public static float Single = 1.5f;
    public static double Zero = -0.0;
    public static string Name = Label();
    public static bool Interned = ReferenceEquals(Name, "field");
    public static int Count;
    [ThreadStatic] public static int PerThread;

    static Numbers() => Count = Sum(9);
    static string Label() => "field";
    static int Sum(int n)
    {
        int sum = 0;
        for (int i = 1; i <= n; i++)
            sum += i;
        return sum;
    }
}

static class Capabilities
{
    public static bool HasSse2 = Sse2.IsSupported;
    public static bool HasAvx2 = Avx2.IsSupported;
}

static class ExplicitlyReferenced
{
    public static int Value = 17;
}

static class WritesThread
{
    [ThreadStatic] public static int Count = 42;
}

static class External
{
    public static int Effects;
}

static class Partial
{
    public static int Value;
    static Partial()
    {
        Value++;
        External.Effects++;
    }
}

static class Program
{
    [UnconditionalSuppressMessage("ReflectionAnalysis", "IL2070")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool HasConstructor(Type type) => type.GetConstructor(BindingFlags.Static | BindingFlags.NonPublic,
        null, Type.EmptyTypes, null) != null;

    static int Main(string[] args)
    {
        bool lazy = args.Length == 1 && args[0] == "lazy";
        if (HasConstructor(typeof(Numbers)) != lazy) return 1;
        if (Numbers.Min != long.MinValue || Numbers.Flags != 0xfedcba98 || Numbers.Narrow != -17
            || Numbers.Single != 1.5f || BitConverter.DoubleToInt64Bits(Numbers.Zero) != long.MinValue)
            return 2;
        if (!ReferenceEquals(Numbers.Name, "field") || !Numbers.Interned || Numbers.Count != 45
            || Numbers.PerThread != 0) return 3;
        Numbers.PerThread = 5;
        Numbers.Count++;
        if (Numbers.PerThread != 5 || Numbers.Count != 46
            || (int)typeof(Numbers).GetField("Count").GetValue(null) != 46) return 4;
        if (HasConstructor(typeof(Capabilities)) != lazy || Capabilities.HasSse2 != Sse2.IsSupported
            || Capabilities.HasAvx2 != Avx2.IsSupported) return 5;
        if (!HasConstructor(typeof(WritesThread)) || WritesThread.Count != 42) return 6;
        if (!HasConstructor(typeof(Partial)) || External.Effects != 0) return 7;
        if (Partial.Value != 1 || External.Effects != 1) return 8;
        ExplicitlyReferenced.Value++;
        RuntimeHelpers.RunClassConstructor(typeof(ExplicitlyReferenced).TypeHandle);
        if (!HasConstructor(typeof(ExplicitlyReferenced)) || ExplicitlyReferenced.Value != 18) return 9;
        return 100;
    }
}
