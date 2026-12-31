using System.Reflection;
using System.Runtime.CompilerServices;

public static class Program
{
    private sealed class Temporary
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Touch() { }
    }
    private sealed class PropertyTemporary
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Touch() { }
    }
    private sealed class Stored
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Touch() { }
    }
    private sealed class Exposed
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Touch() { }
    }
    private sealed class Setter
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Touch() { }
    }

    public sealed class Stable
    {
        public object? Value;
        public static Stable Original = new();
        public static Stable Alias = Original;
        static Stable() => new Temporary().Touch();
    }
    public sealed class Getter
    {
        public object? Value { get; }
        public static Getter Original = new();
        static Getter() => new PropertyTemporary().Touch();
    }
    public sealed class Mutable
    {
        public object? Value;
        public static Mutable Original = new();
        static Mutable() => new Stored().Touch();
    }
    public sealed class Reflected
    {
        public object? Value;
        public static Reflected Original = new();
        static Reflected() => new Exposed().Touch();
    }
    public sealed class Initializable
    {
        public object? Value { get; init; }
        public static Initializable Original = new();
        static Initializable() => new Setter().Touch();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Assign(object token)
    {
        Mutable.Original.Value = token;
        typeof(Reflected).GetField(nameof(Reflected.Value))!.SetValue(Reflected.Original, token);
        var second = new Initializable { Value = token };
        return Mutable.Original.Value == token && Reflected.Original.Value == token
            && second.Value == token && Initializable.Original.Value == null;
    }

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
        if (Stable.Original == null || Stable.Original != Stable.Alias || Stable.Original.Value != null) return 1;
        if (Getter.Original.Value != null || Mutable.Original.Value != null
            || Reflected.Original.Value != null || Initializable.Original.Value != null) return 2;
        if (!Assign(new object())) return 3;
        if (Lookup(typeof(Program), nameof(Stored)) == null) return 4;
        if (Lookup(typeof(Program), nameof(Exposed)) == null) return 5;
        if (Lookup(typeof(Program), nameof(Setter)) == null) return 6;
        if (Usable(Lookup(typeof(Program), nameof(Temporary)))) return 7;
        if (Usable(Lookup(typeof(Program), nameof(PropertyTemporary)))) return 8;
        Console.WriteLine("Read-only instance fields passed");
        return 100;
    }
}
