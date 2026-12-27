using System.Runtime.CompilerServices;

enum Mode : int { First, Other }

static class Program
{
    static int cleanup;

    static void Main()
    {
        Console.WriteLine(RefOnly<string>());
        Console.WriteLine(RefOnly<object[]>());
        Console.WriteLine(ValueOnly<int>());
        Console.WriteLine(ValueOnly<Mode>());
        Console.WriteLine(EnumOnly());
        Console.WriteLine(Classify<Mode>());
        Console.WriteLine(Classify<int>());
        Console.WriteLine(Classify<string>());
        Console.WriteLine(Guarded<string>(false));
        Console.WriteLine(Guarded<string>(true));
        Console.WriteLine(cleanup);
        Console.WriteLine(Spill(false));
        Console.WriteLine(Spill(true));
        Console.WriteLine(Merge(false));
        Console.WriteLine(Merge(true));
        Console.WriteLine(Runtime(typeof(string)));
        Console.WriteLine(Runtime(typeof(Mode)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int RefOnly<T>() => typeof(T).IsValueType ? Never.Value() : 11;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ValueOnly<T>() => typeof(T).IsValueType ? 13 : Never.Reference();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int EnumOnly() => typeof(Mode).IsEnum ? 17 : Never.Enum();

    // An enum and its underlying primitive can share storage, but not this answer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Classify<T>() => typeof(T).IsEnum ? 19 : typeof(T).IsValueType ? 23 : 29;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Guarded<T>(bool fail)
    {
        try
        {
            if (typeof(T).IsValueType)
                return Never.Protected();
            if (fail) throw new InvalidOperationException();
            return 31;
        }
        catch (InvalidOperationException) when (Filter(fail))
        {
            return 37;
        }
        finally
        {
            cleanup++;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Filter(bool first) => first && cleanup == 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Spill(bool alternate)
    {
        bool same = typeof(int) != typeof(string);
        if (!same) Never.Equality();
        if (alternate) return !same;
        return same;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Merge(bool alternate)
    {
        bool value = alternate ? typeof(int).IsValueType : typeof(string).IsValueType;
        if (value) return Hit.Value();
        return Hit.Reference();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Runtime(Type type) => type == typeof(Mode);
}

static class Hit
{
    public static int Value() => 41;
    public static int Reference() => 43;
}

static class Never
{
    public static int Value() => -1;
    public static int Reference() => -2;
    public static int Enum() => -3;
    public static int Protected() => -4;
    public static int Equality() => -5;
}
