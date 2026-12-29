using System.Runtime.CompilerServices;

static class Program
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Identity(object? value, IFormatProvider provider)
    {
        Check(ReferenceEquals(Convert.ChangeType(value, typeof(object), provider), value), "Type");
        Check(ReferenceEquals(Convert.ChangeType(value, TypeCode.Object, provider), value), "TypeCode");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Reject(object value, IFormatProvider provider)
    {
        try
        {
            Convert.ChangeType(value, TypeCode.Object, provider);
            throw new InvalidOperationException("TypeCode accepted a non-convertible object");
        }
        catch (InvalidCastException) { }
        if (value.GetType() == typeof(object))
        {
            Check(ReferenceEquals(Convert.ChangeType(value, typeof(object), provider), value), "exact type");
            return;
        }
        try
        {
            Convert.ChangeType(value, typeof(object), provider);
            throw new InvalidOperationException("Type accepted a non-convertible object");
        }
        catch (InvalidCastException) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void BuiltIn(object box, bool same, IFormatProvider provider)
    {
        Identity(box, provider);
        object result = ((IConvertible)box).ToType(typeof(object), provider);
        Check(result.Equals(box) && ReferenceEquals(result, box) == same, "ToType identity");
    }

    static void Main()
    {
        var provider = new Provider();
        Identity(null, provider);
        Reject(new object(), provider);
        Reject(new Provider(), provider);
        Reject(TimeSpan.Zero, provider);
        Reject((nint)7, provider);
        Console.WriteLine("Object conversion guards passed");

        var inherited = new Derived();
        Identity(inherited, provider);
        Check(inherited.Calls == 0, "ChangeType invoked the custom converter");
        Check(ReferenceEquals(((IConvertible)inherited).ToType(typeof(object), provider), provider)
            && inherited.Calls == 1, "inherited converter");
        Console.WriteLine("Object conversion inheritance passed");

        BuiltIn(1234, false, provider);
        BuiltIn(2.5m, false, provider);
        BuiltIn(new DateTime(2024, 2, 29), false, provider);
        BuiltIn(DayOfWeek.Thursday, true, provider);
        BuiltIn("text", true, provider);
        BuiltIn(DBNull.Value, true, provider);
        Console.WriteLine("Object conversion identities passed");
    }

    sealed class Provider : IFormatProvider
    {
        public object? GetFormat(Type? type) => throw new InvalidOperationException("unexpected format");
    }

    sealed class Derived : Converter { }

    class Converter : IConvertible
    {
        public int Calls;
        object IConvertible.ToType(Type type, IFormatProvider? provider)
        {
            ++Calls;
            return provider!;
        }

        public TypeCode GetTypeCode() => throw new InvalidOperationException("unexpected type code");
        public bool ToBoolean(IFormatProvider? p) => throw new NotSupportedException();
        public char ToChar(IFormatProvider? p) => throw new NotSupportedException();
        public sbyte ToSByte(IFormatProvider? p) => throw new NotSupportedException();
        public byte ToByte(IFormatProvider? p) => throw new NotSupportedException();
        public short ToInt16(IFormatProvider? p) => throw new NotSupportedException();
        public ushort ToUInt16(IFormatProvider? p) => throw new NotSupportedException();
        public int ToInt32(IFormatProvider? p) => throw new NotSupportedException();
        public uint ToUInt32(IFormatProvider? p) => throw new NotSupportedException();
        public long ToInt64(IFormatProvider? p) => throw new NotSupportedException();
        public ulong ToUInt64(IFormatProvider? p) => throw new NotSupportedException();
        public float ToSingle(IFormatProvider? p) => throw new NotSupportedException();
        public double ToDouble(IFormatProvider? p) => throw new NotSupportedException();
        public decimal ToDecimal(IFormatProvider? p) => throw new NotSupportedException();
        public DateTime ToDateTime(IFormatProvider? p) => throw new NotSupportedException();
        public string ToString(IFormatProvider? p) => throw new NotSupportedException();
    }
}
