using System.Reflection;
using System.Runtime.CompilerServices;

enum Tier : byte { First = 1, Second = 2, Third = 3 }
enum Tone : long { Blue = -2, Green = 6, Red = 8, White = 10 }
enum Grade : ushort { Low = 0, High = 500 }

sealed class MarkerAttribute(Tier value) : Attribute
{
    public Tier Value { get; } = value;
    public Tone Color { get; set; }
    public Grade Level;
}

[Marker(Tier.Second, Color = Tone.Blue, Level = Grade.High)]
sealed class Sample { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Fields(Type enumType) => enumType.GetFields(BindingFlags.Public | BindingFlags.Static).Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool HasFlags(Type type) => type.IsDefined(typeof(FlagsAttribute), false)
        && type.GetCustomAttributes(typeof(FlagsAttribute), true) is [FlagsAttribute];

    static void Main()
    {
        if (!HasFlags(typeof(FileAttributes)) || !HasFlags(typeof(BindingFlags)) ||
            HasFlags(typeof(FileMode)) || HasFlags(typeof(Tier)))
            throw new Exception("Framework enum flags");
        var marker = typeof(Sample).GetCustomAttribute<MarkerAttribute>()!;
        if (marker.Value != Tier.Second || marker.Color != Tone.Blue || marker.Level != Grade.High)
            throw new Exception("Named attribute arguments");
        Console.WriteLine("attribute ok");
        var info = typeof(Sample).GetCustomAttributesData().Single(a => a.AttributeType == typeof(MarkerAttribute));
        if (info.ConstructorArguments.Count != 1 || info.NamedArguments.Count != 2)
            throw new Exception("Missing argument metadata");
        var arg = info.ConstructorArguments[0];
        Console.WriteLine(Fields(arg.ArgumentType));
        var lengths = new List<int>();
        foreach (var named in info.NamedArguments)
            lengths.Add(Fields(named.TypedValue.ArgumentType));
        lengths.Sort();
        Console.WriteLine(lengths[0]);
        Console.WriteLine(lengths[1]);
    }
}
