using System.Globalization;
using System.Runtime.CompilerServices;

namespace Interpolation;

internal readonly struct Pair(int first, int second)
{
    public readonly int First = first;
    public readonly int Second = second;
}

internal readonly struct Item<T>(T value)
{
    public readonly T Value = value;
}

internal static class Program
{
    private static int calls;
    private readonly struct Nested;

    private readonly struct Label
    {
        public override string ToString() => "override";
    }

    private readonly struct Number : IFormattable
    {
        public override string ToString() => "plain";
        public string ToString(string? format, IFormatProvider? provider) => "format-" + format;
    }

    private sealed class Provider : IFormatProvider, ICustomFormatter
    {
        public object? GetFormat(Type? type) => type == typeof(ICustomFormatter) ? this : null;
        public string Format(string? format, object? value, IFormatProvider? provider) =>
            value is Pair p ? $"{format}={p.First},{p.Second}" : "unexpected";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Pair Next() => new(++calls, 9);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Render<T>(T value) => $"<{value}>";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Optional(Pair? value) => $"[{value,-20:unused}]";

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var pair = Next();
        Console.WriteLine($"{pair}");
        Console.WriteLine($"[{Next(),22:unused}]");
        Console.WriteLine(calls);
        Console.WriteLine(Render(pair));
        Console.WriteLine(Render(new Nested()));
        Console.WriteLine(Render(new Item<int>(3)));
        Console.WriteLine(Render(new Item<string>("value")));
        Console.WriteLine(Optional(null));
        Console.WriteLine(Optional(pair));
        Console.WriteLine(string.Create(new Provider(), $"[{pair,10:pair}]"));
        Console.WriteLine($"{new Label()}|{new Number():tag}");
    }
}
