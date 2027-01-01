using System;
object[] values={Convert.DBNull,4,true,'x',1.1,null,new object(),new Convertible(TypeCode.DBNull),new Convertible(TypeCode.Int32)};
foreach(object value in values) Console.WriteLine($"{Convert.IsDBNull(value)}:{Convert.GetTypeCode(value)}");
sealed class Convertible : IConvertible
{
    readonly TypeCode code;
    public Convertible(TypeCode code)=>this.code=code;
    public TypeCode GetTypeCode()=>code;
    public bool ToBoolean(IFormatProvider p)=>throw new NotSupportedException();
    public byte ToByte(IFormatProvider p)=>throw new NotSupportedException();
    public char ToChar(IFormatProvider p)=>throw new NotSupportedException();
    public DateTime ToDateTime(IFormatProvider p)=>throw new NotSupportedException();
    public decimal ToDecimal(IFormatProvider p)=>throw new NotSupportedException();
    public double ToDouble(IFormatProvider p)=>throw new NotSupportedException();
    public short ToInt16(IFormatProvider p)=>throw new NotSupportedException();
    public int ToInt32(IFormatProvider p)=>throw new NotSupportedException();
    public long ToInt64(IFormatProvider p)=>throw new NotSupportedException();
    public sbyte ToSByte(IFormatProvider p)=>throw new NotSupportedException();
    public float ToSingle(IFormatProvider p)=>throw new NotSupportedException();
    public string ToString(IFormatProvider p)=>throw new NotSupportedException();
    public object ToType(Type t,IFormatProvider p)=>throw new NotSupportedException();
    public ushort ToUInt16(IFormatProvider p)=>throw new NotSupportedException();
    public uint ToUInt32(IFormatProvider p)=>throw new NotSupportedException();
    public ulong ToUInt64(IFormatProvider p)=>throw new NotSupportedException();
}
