using System;
using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    enum Code : ulong { Max = ulong.MaxValue }
    enum Signed : long { Min = long.MinValue }
    enum Tiny : byte { Mark = 0xA5 }
    enum Narrow : short { Negative = -123 }
    enum Wide : ushort { Mark = 0x8123 }
    sealed class Plain { public override string ToString() => "never"; }

    sealed class Probe : IConvertible
    {
        internal int Codes;
        public TypeCode GetTypeCode() { if (++Codes > 1) throw new InvalidOperationException(); return TypeCode.Boolean; }
        public override string ToString() => "object slot";
        string IConvertible.ToString(IFormatProvider? p) => ReferenceEquals(p, CultureInfo.CurrentCulture) ? "current" : p is null ? "none" : "custom";
        object IConvertible.ToType(Type t, IFormatProvider? p) => t == typeof(Plain) ? p! : t == typeof(Probe) ? "routed" : throw new NotSupportedException();
        int IConvertible.ToInt32(IFormatProvider? p) => p is NumberFormatInfo ? 42 : -1;
        public bool ToBoolean(IFormatProvider? p) => throw new NotSupportedException();
        public char ToChar(IFormatProvider? p) => throw new NotSupportedException();
        public sbyte ToSByte(IFormatProvider? p) => throw new NotSupportedException();
        public byte ToByte(IFormatProvider? p) => throw new NotSupportedException();
        public short ToInt16(IFormatProvider? p) => throw new NotSupportedException();
        public ushort ToUInt16(IFormatProvider? p) => throw new NotSupportedException();
        public uint ToUInt32(IFormatProvider? p) => throw new NotSupportedException();
        public long ToInt64(IFormatProvider? p) => throw new NotSupportedException();
        public ulong ToUInt64(IFormatProvider? p) => throw new NotSupportedException();
        public float ToSingle(IFormatProvider? p) => throw new NotSupportedException();
        public double ToDouble(IFormatProvider? p) => throw new NotSupportedException();
        public decimal ToDecimal(IFormatProvider? p) => throw new NotSupportedException();
        public DateTime ToDateTime(IFormatProvider? p) => throw new NotSupportedException();
    }

    static void Require(bool valid)
    {
        if (!valid) throw new Exception("Unexpected conversion.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckUnsignedRounding(ulong value)
    {
        // One above a midpoint. A conversion via Double loses the final bit.
        Require(BitConverter.SingleToInt32Bits((float)value) == 0x5A800001);
        Require(BitConverter.SingleToInt32Bits(Convert.ToSingle(value)) == 0x5A800001);
        Require(BitConverter.SingleToInt32Bits((float)(double)value) == 0x5A800000);
        Require(BitConverter.DoubleToInt64Bits(value) == 0x4350000010000000);
    }

    static void Main()
    {
        var probe = new Probe();
        var plain = new Plain();
        var format = new NumberFormatInfo { NegativeSign = "#", NumberDecimalSeparator = "~" };
        Require(Convert.GetTypeCode(null) == TypeCode.Empty && Convert.GetTypeCode(plain) == TypeCode.Object);
        Require(Convert.GetTypeCode(Code.Max) == TypeCode.UInt64 && Convert.GetTypeCode(probe) == TypeCode.Boolean);
        Require(Convert.ChangeType(probe, typeof(string), format) is "custom");
        Require(Convert.ChangeType(probe, TypeCode.String) is "current");
        Require(Convert.ChangeType(probe, TypeCode.String, null) is "none");
        Require(ReferenceEquals(Convert.ChangeType(probe, typeof(Plain), format), format));
        Require(Convert.ChangeType(probe, typeof(Probe)) is "routed");
        Require(Convert.ChangeType(probe, TypeCode.Int32, format) is 42 && probe.Codes == 1);
        Require(ReferenceEquals(Convert.ChangeType(probe, typeof(object)), probe));
        Require(ReferenceEquals(Convert.ChangeType(plain, typeof(Plain)), plain));
        Require(Convert.ChangeType(null, TypeCode.String) is null && Convert.ChangeType(null, typeof(object)) is null);
        Require(Convert.ChangeType(DBNull.Value, TypeCode.String) is "");
        try { Convert.GetTypeCode(probe); throw new Exception(); }
        catch (InvalidOperationException) { }
        try { Convert.ChangeType(1, (Type)null!); throw new Exception(); }
        catch (ArgumentNullException error) { Require(error.ParamName == "conversionType"); }
        try { Convert.ChangeType(1, (TypeCode)17); throw new Exception(); }
        catch (ArgumentException) { }

        Require(Convert.ToInt32((object)probe, format) == 42 && Convert.ToInt32((object)probe) == -1);
        try { Convert.ToDouble((object)probe, format); throw new Exception(); }
        catch (NotSupportedException) { }
        Require(Convert.ChangeType("#12", typeof(int), format) is -12);
        Func<string?, IFormatProvider?, int> parse = Convert.ToInt32;
        Func<string?, int, byte> radix = Convert.ToByte;
        Func<object?, IFormatProvider?, int> unbox = Convert.ToInt32;
        Require(parse("#12", format) == -12 && unbox(probe, format) == 42);
        Require(radix("a5", 16) == 0xA5 && Convert.ToInt16("ffff", 16) == -1);
        Require(Convert.ToSByte((string?)null) == 0);
        try { Convert.ToSByte((string)null!, format); throw new Exception(); }
        catch (ArgumentNullException error) { Require(error.ParamName == "s"); }
        var date = new DateTimeFormatInfo { ShortDatePattern = "dd/MM/yyyy", DateSeparator = "~" };
        var leap = new DateTime(2024, 2, 29);
        Require(Convert.ToDateTime("29~02~2024", date) == leap);
        Require(Convert.ToDateTime((object)"29~02~2024", date) == leap);
        Require(Convert.ChangeType("29~02~2024", TypeCode.DateTime, date) is DateTime d && d == leap);
        Require(Convert.ToDateTime((object?)null, date) == DateTime.MinValue);
        Require((DateTime)((IConvertible)"29~02~2024").ToType(typeof(DateTime), date) == leap);
        object code = Code.Max;
        Require(ReferenceEquals(Convert.ChangeType(code, typeof(Enum)), code));
        object number = 7;
        object again = ((IConvertible)number).ToType(typeof(int), format);
        Require(again is 7 && !ReferenceEquals(again, number));
        try { ((IConvertible)number).ToType(null!, format); throw new Exception(); }
        catch (ArgumentNullException error) { Require(error.ParamName == "targetType"); }
        Require(Convert.ToInt32((object)Tiny.Mark) == 0xA5);
        Require(Convert.ChangeType(Narrow.Negative, TypeCode.Int64) is -123L);
        Require(Convert.ChangeType(Enum.ToObject(typeof(Wide), 0x8123), typeof(ushort)) is (ushort)0x8123);
        const long aboveMidpoint = (1L << 54) + (1L << 30) + 1;
        CheckUnsignedRounding(aboveMidpoint);
        Require(Convert.ToSingle(true) == 1f && Convert.ToDouble(false) == 0);
        Require(Convert.ToChar(65L) == 'A' && Convert.ToChar(65535UL) == char.MaxValue);
        try { Convert.ToSingle('A'); throw new Exception(); }
        catch (InvalidCastException) { }
        try { Convert.ToDecimal('A'); throw new Exception(); }
        catch (InvalidCastException) { }
        try { Convert.ToInt32(leap); throw new Exception(); }
        catch (InvalidCastException) { }
        try { Convert.ToDateTime(1); throw new Exception(); }
        catch (InvalidCastException) { }
        try { Convert.ToChar(65536UL); throw new Exception(); }
        catch (OverflowException) { }
        Require(BitConverter.SingleToInt32Bits(Convert.ToSingle(aboveMidpoint)) == 0x5A800001);
        Require(BitConverter.SingleToInt32Bits(Convert.ToSingle((object)aboveMidpoint)) == 0x5A800001);
        Require(BitConverter.SingleToInt32Bits((float)Convert.ChangeType((ulong)aboveMidpoint, TypeCode.Single))
            == 0x5A800001);
        Require(Convert.ToDecimal((object)"3~25", format) == 3.25m);
        Require(Convert.ChangeType("3~25", TypeCode.Decimal, format) is 3.25m);
        Require(Convert.ToDecimal((string?)null, format) == 0m);
        Require(Convert.ChangeType(true, TypeCode.UInt16) is (ushort)1);
        Require(Convert.ChangeType(2.5f, typeof(ushort)) is (ushort)2);
        Require(Convert.ChangeType(3.5, TypeCode.UInt16) is (ushort)4);
        Require(Convert.ChangeType(4.5m, typeof(ushort)) is (ushort)4);
        Require(Convert.ChangeType(ulong.MaxValue, typeof(ulong)) is ulong.MaxValue);
        Require(Convert.ChangeType(Code.Max, TypeCode.Decimal) is 18446744073709551615m);
        Require(Convert.ChangeType(18446744073709551614.5m, TypeCode.UInt64) is 18446744073709551614UL);
        Require(Convert.ChangeType(9223372036854775808d, TypeCode.UInt64) is 9223372036854775808UL);
        Require(Convert.ToUInt64((object)(-0.5m)) == 0UL);
        Require(Convert.ToInt64((object)(-9223372036854775808m)) == long.MinValue);
        Require(Convert.ToUInt64((object)Code.Max) == ulong.MaxValue);
        Require(Convert.ToInt64((object)Signed.Min) == long.MinValue);
        try { Convert.ToUInt64((object)(-1.5m)); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ToInt64((object)decimal.MaxValue); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(decimal.MaxValue, TypeCode.UInt64); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(18446744073709551615m, typeof(short)); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ToChar((object)Signed.Min); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(Code.Max, typeof(long)); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(Signed.Min, TypeCode.UInt64); throw new Exception(); }
        catch (OverflowException) { }
        try { ((IConvertible)Code.Max).ToType(typeof(int), format); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(ulong.MaxValue, typeof(int)); throw new Exception(); }
        catch (OverflowException) { }
        try { Convert.ChangeType(128, TypeCode.SByte); throw new Exception(); }
        catch (OverflowException) { }

        foreach (var pair in new (object? Value, TypeCode Target)[]
        {
            (plain, TypeCode.String), (null, TypeCode.Int32), (1, TypeCode.DBNull),
            (DateTime.UnixEpoch, TypeCode.UInt64), (DateTime.UnixEpoch, TypeCode.Decimal), (1, TypeCode.DateTime),
            ('A', TypeCode.Boolean), ('B', TypeCode.Single), ('C', TypeCode.Double), ('D', TypeCode.Decimal),
            (true, TypeCode.Char), (1.5f, TypeCode.Char), (2.5, TypeCode.Char), (3.5m, TypeCode.Char)
        })
        {
            try { Convert.ChangeType(pair.Value, pair.Target); throw new Exception(); }
            catch (InvalidCastException) { }
        }
        Console.WriteLine("convertible dispatch OK");
    }
}
