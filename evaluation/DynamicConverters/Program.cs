using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;

[TypeConverter(typeof(InkConverter))]
sealed class Ink
{
    internal readonly string Color;
    internal Ink(string color) => Color = color;
}

sealed class InkConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType)
        => sourceType == typeof(string);

    public override object ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value)
        => value is string color ? new Ink(color) : throw new NotSupportedException();
}

[TypeConverter(typeof(CountConverter))]
sealed class Count { }

sealed class CountConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType)
        => sourceType == typeof(string);
}

// The token for an array does not ask for its element's converter.
[TypeConverter(typeof(UnrelatedConverter))]
sealed class Unrelated { }

sealed class UnrelatedConverter : TypeConverter
{
    public UnrelatedConverter() => throw new Exception("unused converter");
}

abstract class Field
{
    public abstract Type ValueType { get; }
}

sealed class Field<T> : Field
{
    public override Type ValueType => typeof(T);
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object? Read(Field field, string value)
    {
        var target = field.ValueType;
        var converter = TypeDescriptor.GetConverter(Nullable.GetUnderlyingType(target) ?? target);
        Console.WriteLine(converter.GetType().Name);
        if (!converter.CanConvertFrom(value.GetType())) return null;
        return converter.ConvertFrom(null, CultureInfo.InvariantCulture, value);
    }

    static int Main()
    {
        Console.WriteLine(typeof(Unrelated[]).Name);
        var converted = Read(new Field<Ink>(), "azure") as Ink;
        var known = TypeDescriptor.GetConverter(typeof(Count));
        Console.WriteLine(known.GetType().Name);
        Console.WriteLine(converted?.Color ?? "missing");
        return converted?.Color == "azure" && known.CanConvertFrom(typeof(string)) ? 0 : 1;
    }
}
