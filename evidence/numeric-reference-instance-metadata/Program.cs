// Wrapper classes from dotnet/runtime Random.cs, licensed MIT by the .NET Foundation.
using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
class Program {
 static void Check<TTarget,TSource>(TSource x) where TTarget:INumberBase<TTarget> where TSource:INumberBase<TSource> {
    Console.WriteLine($"{TTarget.CreateChecked(x)}|{TTarget.CreateSaturating(x)}|{TTarget.CreateTruncating(x)}");
 }
 static void PrintShape<T>(T value) where T:IFloatingPoint<T> => Console.WriteLine($"shape:{value.GetSignificandBitLength()}|{value.GetSignificandByteCount()}|{value.GetExponentByteCount()}");
 static void PrintInteger<T>(T value) where T:IBinaryInteger<T> => Console.WriteLine($"integer:{value.GetShortestBitLength()}|{value.GetByteCount()}");
 static void Main() {
   Check<BinaryFloatingPointIeee754Reference<float>,long>(1234567L);
   Check<BinaryFloatingPointIeee754Reference<float>,float>(1.5f);
   Check<BinaryIntegerReference<int>,short>((short)-123);
   Check<BinaryIntegerReference<int>,byte>((byte)255);
   PrintShape(1.25f); PrintShape(1.25d);
   PrintShape(new BinaryFloatingPointIeee754Reference<float>(1.25f));
   PrintShape(new BinaryFloatingPointIeee754Reference<double>(1.25d));
   PrintInteger(0); PrintInteger(-1); PrintInteger(-2); PrintInteger(int.MinValue); PrintInteger(int.MaxValue);
   PrintInteger(sbyte.MinValue); PrintInteger((sbyte)-1); PrintInteger(byte.MaxValue); PrintInteger(short.MinValue);
   PrintInteger(ushort.MaxValue); PrintInteger(uint.MaxValue); PrintInteger(long.MinValue); PrintInteger(ulong.MaxValue);
   PrintInteger((nint)(-1)); PrintInteger(nint.MinValue); PrintInteger(nuint.MaxValue); PrintInteger(char.MaxValue);
   var r=new Random(42);
   for (int i=0;i<5;i++) Console.WriteLine(BitConverter.SingleToInt32Bits(r.NextBinaryFloat<BinaryFloatingPointIeee754Reference<float>>().Value).ToString("X8"));
   for (int i=0;i<5;i++) Console.WriteLine(r.NextInteger<BinaryIntegerReference<int>>(-5,5).Value);
 }
        private sealed class BinaryIntegerReference<T> : IBinaryInteger<BinaryIntegerReference<T>>, IMinMaxValue<BinaryIntegerReference<T>>
            where T : IBinaryInteger<T>, IMinMaxValue<T>
        {
            public BinaryIntegerReference(T value) => Value = value;

            public T Value { get; }

            public static implicit operator BinaryIntegerReference<T>(T value) => new(value);
            public static implicit operator T(BinaryIntegerReference<T> value) => value.Value;

            public static BinaryIntegerReference<T> AdditiveIdentity => T.AdditiveIdentity;
            public static BinaryIntegerReference<T> MaxValue => T.MaxValue;
            public static BinaryIntegerReference<T> MinValue => T.MinValue;
            public static BinaryIntegerReference<T> MultiplicativeIdentity => T.MultiplicativeIdentity;
            public static BinaryIntegerReference<T> One => T.One;
            public static int Radix => T.Radix;
            public static BinaryIntegerReference<T> Zero => T.Zero;

            public static BinaryIntegerReference<T> Abs(BinaryIntegerReference<T> value) => T.Abs(value);
            public static bool IsCanonical(BinaryIntegerReference<T> value) => T.IsCanonical(value);
            public static bool IsComplexNumber(BinaryIntegerReference<T> value) => T.IsComplexNumber(value);
            public static bool IsEvenInteger(BinaryIntegerReference<T> value) => T.IsEvenInteger(value);
            public static bool IsFinite(BinaryIntegerReference<T> value) => T.IsFinite(value);
            public static bool IsImaginaryNumber(BinaryIntegerReference<T> value) => T.IsImaginaryNumber(value);
            public static bool IsInfinity(BinaryIntegerReference<T> value) => T.IsInfinity(value);
            public static bool IsInteger(BinaryIntegerReference<T> value) => T.IsInteger(value);
            public static bool IsNaN(BinaryIntegerReference<T> value) => T.IsNaN(value);
            public static bool IsNegative(BinaryIntegerReference<T> value) => T.IsNegative(value);
            public static bool IsNegativeInfinity(BinaryIntegerReference<T> value) => T.IsNegativeInfinity(value);
            public static bool IsNormal(BinaryIntegerReference<T> value) => T.IsNormal(value);
            public static bool IsOddInteger(BinaryIntegerReference<T> value) => T.IsOddInteger(value);
            public static bool IsPositive(BinaryIntegerReference<T> value) => T.IsPositive(value);
            public static bool IsPositiveInfinity(BinaryIntegerReference<T> value) => T.IsPositiveInfinity(value);
            public static bool IsPow2(BinaryIntegerReference<T> value) => T.IsPow2(value);
            public static bool IsRealNumber(BinaryIntegerReference<T> value) => T.IsRealNumber(value);
            public static bool IsSubnormal(BinaryIntegerReference<T> value) => T.IsSubnormal(value);
            public static bool IsZero(BinaryIntegerReference<T> value) => T.IsZero(value);
            public static BinaryIntegerReference<T> Log2(BinaryIntegerReference<T> value) => T.Log2(value);
            public static BinaryIntegerReference<T> MaxMagnitude(BinaryIntegerReference<T> x, BinaryIntegerReference<T> y) => T.MaxMagnitude(x, y);
            public static BinaryIntegerReference<T> MaxMagnitudeNumber(BinaryIntegerReference<T> x, BinaryIntegerReference<T> y) => T.MaxMagnitudeNumber(x, y);
            public static BinaryIntegerReference<T> MinMagnitude(BinaryIntegerReference<T> x, BinaryIntegerReference<T> y) => T.MinMagnitude(x, y);
            public static BinaryIntegerReference<T> MinMagnitudeNumber(BinaryIntegerReference<T> x, BinaryIntegerReference<T> y) => T.MinMagnitudeNumber(x, y);
            public static BinaryIntegerReference<T> Parse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) => T.Parse(s, style, provider);
            public static BinaryIntegerReference<T> Parse(string s, NumberStyles style, IFormatProvider? provider) => T.Parse(s, style, provider);
            public static BinaryIntegerReference<T> Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => T.Parse(s, provider);
            public static BinaryIntegerReference<T> Parse(string s, IFormatProvider? provider) => T.Parse(s, provider);
            public static BinaryIntegerReference<T> PopCount(BinaryIntegerReference<T> value) => T.PopCount(value);
            public static BinaryIntegerReference<T> TrailingZeroCount(BinaryIntegerReference<T> value) => T.TrailingZeroCount(value);

            public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryIntegerReference<T> result)
            {
                bool succeeded = T.TryParse(s, style, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse([NotNullWhen(true)] string? s, NumberStyles style, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryIntegerReference<T> result)
            {
                bool succeeded = T.TryParse(s, style, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryIntegerReference<T> result)
            {
                bool succeeded = T.TryParse(s, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryIntegerReference<T> result)
            {
                bool succeeded = T.TryParse(s, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryReadBigEndian(ReadOnlySpan<byte> source, bool isUnsigned, out BinaryIntegerReference<T> value)
            {
                bool succeeded = T.TryReadBigEndian(source, isUnsigned, out T actualValue);
                value = actualValue;
                return succeeded;
            }

            public static bool TryReadLittleEndian(ReadOnlySpan<byte> source, bool isUnsigned, out BinaryIntegerReference<T> value)
            {
                bool succeeded = T.TryReadLittleEndian(source, isUnsigned, out T actualValue);
                value = actualValue;
                return succeeded;
            }

            public int CompareTo(object? obj)
            {
                if (obj is not BinaryIntegerReference<T> other)
                {
                    return obj is null ? 1 : throw new ArgumentException();
                }

                return CompareTo(other);
            }

            public int CompareTo(BinaryIntegerReference<T>? other) => other is null ? 1 : Value.CompareTo(other.Value);
            public override bool Equals([NotNullWhen(true)] object? obj) => obj is BinaryIntegerReference<T> other && Equals(other);
            public bool Equals(BinaryIntegerReference<T>? other) => other is not null && Value.Equals(other.Value);
            public int GetByteCount() => Value.GetByteCount();
            public override int GetHashCode() => Value.GetHashCode();
            public int GetShortestBitLength() => Value.GetShortestBitLength();
            public override string ToString() => Value.ToString()!;
            public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
            public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
            public bool TryWriteBigEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteBigEndian(destination, out bytesWritten);
            public bool TryWriteLittleEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteLittleEndian(destination, out bytesWritten);

            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertFromChecked<TOther>(TOther value, out BinaryIntegerReference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromChecked(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToChecked(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertFromSaturating<TOther>(TOther value, out BinaryIntegerReference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromSaturating(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToSaturating(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertFromTruncating<TOther>(TOther value, out BinaryIntegerReference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromTruncating(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToTruncating(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertToChecked<TOther>(BinaryIntegerReference<T> value, out TOther result) => T.TryConvertToChecked(value.Value, out result);
            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertToSaturating<TOther>(BinaryIntegerReference<T> value, out TOther result) => T.TryConvertToSaturating(value.Value, out result);
            static bool INumberBase<BinaryIntegerReference<T>>.TryConvertToTruncating<TOther>(BinaryIntegerReference<T> value, out TOther result) => T.TryConvertToTruncating(value.Value, out result);

            public static BinaryIntegerReference<T> operator +(BinaryIntegerReference<T> value) => +value.Value;
            public static BinaryIntegerReference<T> operator +(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value + right.Value;
            public static BinaryIntegerReference<T> operator -(BinaryIntegerReference<T> value) => -value.Value;
            public static BinaryIntegerReference<T> operator -(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value - right.Value;
            public static BinaryIntegerReference<T> operator ~(BinaryIntegerReference<T> value) => ~value.Value;
            public static BinaryIntegerReference<T> operator ++(BinaryIntegerReference<T> value) => value.Value + T.One;
            public static BinaryIntegerReference<T> operator --(BinaryIntegerReference<T> value) => value.Value - T.One;
            public static BinaryIntegerReference<T> operator *(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value * right.Value;
            public static BinaryIntegerReference<T> operator /(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value / right.Value;
            public static BinaryIntegerReference<T> operator %(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value % right.Value;
            public static BinaryIntegerReference<T> operator &(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value & right.Value;
            public static BinaryIntegerReference<T> operator |(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value | right.Value;
            public static BinaryIntegerReference<T> operator ^(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value ^ right.Value;
            public static BinaryIntegerReference<T> operator <<(BinaryIntegerReference<T> value, int shiftAmount) => value.Value << shiftAmount;
            public static BinaryIntegerReference<T> operator >>(BinaryIntegerReference<T> value, int shiftAmount) => value.Value >> shiftAmount;
            public static bool operator ==(BinaryIntegerReference<T>? left, BinaryIntegerReference<T>? right) => left is null ? right is null : left.Equals(right);
            public static bool operator !=(BinaryIntegerReference<T>? left, BinaryIntegerReference<T>? right) => !(left == right);
            public static bool operator <(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value < right.Value;
            public static bool operator >(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value > right.Value;
            public static bool operator <=(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value <= right.Value;
            public static bool operator >=(BinaryIntegerReference<T> left, BinaryIntegerReference<T> right) => left.Value >= right.Value;
            public static BinaryIntegerReference<T> operator >>>(BinaryIntegerReference<T> value, int shiftAmount) => value.Value >>> shiftAmount;
        }

        private sealed class BinaryFloatingPointIeee754Reference<T> : IBinaryFloatingPointIeee754<BinaryFloatingPointIeee754Reference<T>>
            where T : IBinaryFloatingPointIeee754<T>
        {
            public BinaryFloatingPointIeee754Reference(T value) => Value = value;

            public T Value { get; }

            public static implicit operator BinaryFloatingPointIeee754Reference<T>(T value) => new(value);
            public static implicit operator T(BinaryFloatingPointIeee754Reference<T> value) => value.Value;

            public static BinaryFloatingPointIeee754Reference<T> AdditiveIdentity => T.AdditiveIdentity;
            public static BinaryFloatingPointIeee754Reference<T> E => T.E;
            public static BinaryFloatingPointIeee754Reference<T> Epsilon => T.Epsilon;
            public static BinaryFloatingPointIeee754Reference<T> MultiplicativeIdentity => T.MultiplicativeIdentity;
            public static BinaryFloatingPointIeee754Reference<T> NaN => T.NaN;
            public static BinaryFloatingPointIeee754Reference<T> NegativeInfinity => T.NegativeInfinity;
            public static BinaryFloatingPointIeee754Reference<T> NegativeOne => T.NegativeOne;
            public static BinaryFloatingPointIeee754Reference<T> NegativeZero => T.NegativeZero;
            public static BinaryFloatingPointIeee754Reference<T> One => T.One;
            public static BinaryFloatingPointIeee754Reference<T> Pi => T.Pi;
            public static BinaryFloatingPointIeee754Reference<T> PositiveInfinity => T.PositiveInfinity;
            public static int Radix => T.Radix;
            public static BinaryFloatingPointIeee754Reference<T> Tau => T.Tau;
            public static BinaryFloatingPointIeee754Reference<T> Zero => T.Zero;

            public static BinaryFloatingPointIeee754Reference<T> Abs(BinaryFloatingPointIeee754Reference<T> value) => T.Abs(value);
            public static BinaryFloatingPointIeee754Reference<T> Acos(BinaryFloatingPointIeee754Reference<T> x) => T.Acos(x);
            public static BinaryFloatingPointIeee754Reference<T> Acosh(BinaryFloatingPointIeee754Reference<T> x) => T.Acosh(x);
            public static BinaryFloatingPointIeee754Reference<T> AcosPi(BinaryFloatingPointIeee754Reference<T> x) => T.AcosPi(x);
            public static BinaryFloatingPointIeee754Reference<T> Asin(BinaryFloatingPointIeee754Reference<T> x) => T.Asin(x);
            public static BinaryFloatingPointIeee754Reference<T> Asinh(BinaryFloatingPointIeee754Reference<T> x) => T.Asinh(x);
            public static BinaryFloatingPointIeee754Reference<T> AsinPi(BinaryFloatingPointIeee754Reference<T> x) => T.AsinPi(x);
            public static BinaryFloatingPointIeee754Reference<T> Atan(BinaryFloatingPointIeee754Reference<T> x) => T.Atan(x);
            public static BinaryFloatingPointIeee754Reference<T> Atan2(BinaryFloatingPointIeee754Reference<T> y, BinaryFloatingPointIeee754Reference<T> x) => T.Atan2(y, x);
            public static BinaryFloatingPointIeee754Reference<T> Atan2Pi(BinaryFloatingPointIeee754Reference<T> y, BinaryFloatingPointIeee754Reference<T> x) => T.Atan2Pi(y, x);
            public static BinaryFloatingPointIeee754Reference<T> Atanh(BinaryFloatingPointIeee754Reference<T> x) => T.Atanh(x);
            public static BinaryFloatingPointIeee754Reference<T> AtanPi(BinaryFloatingPointIeee754Reference<T> x) => T.AtanPi(x);
            public static BinaryFloatingPointIeee754Reference<T> BitDecrement(BinaryFloatingPointIeee754Reference<T> x) => T.BitDecrement(x);
            public static BinaryFloatingPointIeee754Reference<T> BitIncrement(BinaryFloatingPointIeee754Reference<T> x) => T.BitIncrement(x);
            public static BinaryFloatingPointIeee754Reference<T> Cbrt(BinaryFloatingPointIeee754Reference<T> x) => T.Cbrt(x);
            public static BinaryFloatingPointIeee754Reference<T> Cos(BinaryFloatingPointIeee754Reference<T> x) => T.Cos(x);
            public static BinaryFloatingPointIeee754Reference<T> Cosh(BinaryFloatingPointIeee754Reference<T> x) => T.Cosh(x);
            public static BinaryFloatingPointIeee754Reference<T> CosPi(BinaryFloatingPointIeee754Reference<T> x) => T.CosPi(x);
            public static BinaryFloatingPointIeee754Reference<T> Exp(BinaryFloatingPointIeee754Reference<T> x) => T.Exp(x);
            public static BinaryFloatingPointIeee754Reference<T> Exp2(BinaryFloatingPointIeee754Reference<T> x) => T.Exp2(x);
            public static BinaryFloatingPointIeee754Reference<T> Exp10(BinaryFloatingPointIeee754Reference<T> x) => T.Exp10(x);
            public static BinaryFloatingPointIeee754Reference<T> FusedMultiplyAdd(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right, BinaryFloatingPointIeee754Reference<T> addend) => T.FusedMultiplyAdd(left, right, addend);
            public static BinaryFloatingPointIeee754Reference<T> Hypot(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.Hypot(x, y);
            public static BinaryFloatingPointIeee754Reference<T> Ieee754Remainder(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => T.Ieee754Remainder(left, right);
            public static int ILogB(BinaryFloatingPointIeee754Reference<T> x) => T.ILogB(x);
            public static bool IsCanonical(BinaryFloatingPointIeee754Reference<T> value) => T.IsCanonical(value);
            public static bool IsComplexNumber(BinaryFloatingPointIeee754Reference<T> value) => T.IsComplexNumber(value);
            public static bool IsEvenInteger(BinaryFloatingPointIeee754Reference<T> value) => T.IsEvenInteger(value);
            public static bool IsFinite(BinaryFloatingPointIeee754Reference<T> value) => T.IsFinite(value);
            public static bool IsImaginaryNumber(BinaryFloatingPointIeee754Reference<T> value) => T.IsImaginaryNumber(value);
            public static bool IsInfinity(BinaryFloatingPointIeee754Reference<T> value) => T.IsInfinity(value);
            public static bool IsInteger(BinaryFloatingPointIeee754Reference<T> value) => T.IsInteger(value);
            public static bool IsNaN(BinaryFloatingPointIeee754Reference<T> value) => T.IsNaN(value);
            public static bool IsNegative(BinaryFloatingPointIeee754Reference<T> value) => T.IsNegative(value);
            public static bool IsNegativeInfinity(BinaryFloatingPointIeee754Reference<T> value) => T.IsNegativeInfinity(value);
            public static bool IsNormal(BinaryFloatingPointIeee754Reference<T> value) => T.IsNormal(value);
            public static bool IsOddInteger(BinaryFloatingPointIeee754Reference<T> value) => T.IsOddInteger(value);
            public static bool IsPositive(BinaryFloatingPointIeee754Reference<T> value) => T.IsPositive(value);
            public static bool IsPositiveInfinity(BinaryFloatingPointIeee754Reference<T> value) => T.IsPositiveInfinity(value);
            public static bool IsPow2(BinaryFloatingPointIeee754Reference<T> value) => T.IsPow2(value);
            public static bool IsRealNumber(BinaryFloatingPointIeee754Reference<T> value) => T.IsRealNumber(value);
            public static bool IsSubnormal(BinaryFloatingPointIeee754Reference<T> value) => T.IsSubnormal(value);
            public static bool IsZero(BinaryFloatingPointIeee754Reference<T> value) => T.IsZero(value);
            public static BinaryFloatingPointIeee754Reference<T> Log(BinaryFloatingPointIeee754Reference<T> x) => T.Log(x);
            public static BinaryFloatingPointIeee754Reference<T> Log(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> newBase) => T.Log(x, newBase);
            public static BinaryFloatingPointIeee754Reference<T> Log2(BinaryFloatingPointIeee754Reference<T> x) => BinaryLog2(x.Value);
            public static BinaryFloatingPointIeee754Reference<T> Log10(BinaryFloatingPointIeee754Reference<T> x) => T.Log10(x);
            public static BinaryFloatingPointIeee754Reference<T> MaxMagnitude(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.MaxMagnitude(x, y);
            public static BinaryFloatingPointIeee754Reference<T> MaxMagnitudeNumber(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.MaxMagnitudeNumber(x, y);
            public static BinaryFloatingPointIeee754Reference<T> MinMagnitude(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.MinMagnitude(x, y);
            public static BinaryFloatingPointIeee754Reference<T> MinMagnitudeNumber(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.MinMagnitudeNumber(x, y);
            public static BinaryFloatingPointIeee754Reference<T> Pow(BinaryFloatingPointIeee754Reference<T> x, BinaryFloatingPointIeee754Reference<T> y) => T.Pow(x, y);
            public static BinaryFloatingPointIeee754Reference<T> Parse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider) => T.Parse(s, style, provider);
            public static BinaryFloatingPointIeee754Reference<T> Parse(string s, NumberStyles style, IFormatProvider? provider) => T.Parse(s, style, provider);
            public static BinaryFloatingPointIeee754Reference<T> Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => T.Parse(s, provider);
            public static BinaryFloatingPointIeee754Reference<T> Parse(string s, IFormatProvider? provider) => T.Parse(s, provider);
            public static BinaryFloatingPointIeee754Reference<T> RootN(BinaryFloatingPointIeee754Reference<T> x, int n) => T.RootN(x, n);
            public static BinaryFloatingPointIeee754Reference<T> Round(BinaryFloatingPointIeee754Reference<T> x, int digits, MidpointRounding mode) => T.Round(x, digits, mode);
            public static BinaryFloatingPointIeee754Reference<T> ScaleB(BinaryFloatingPointIeee754Reference<T> x, int n) => T.ScaleB(x, n);
            public static BinaryFloatingPointIeee754Reference<T> Sin(BinaryFloatingPointIeee754Reference<T> x) => T.Sin(x);
            public static (BinaryFloatingPointIeee754Reference<T> Sin, BinaryFloatingPointIeee754Reference<T> Cos) SinCos(BinaryFloatingPointIeee754Reference<T> x) => T.SinCos(x);
            public static (BinaryFloatingPointIeee754Reference<T> SinPi, BinaryFloatingPointIeee754Reference<T> CosPi) SinCosPi(BinaryFloatingPointIeee754Reference<T> x) => T.SinCosPi(x);
            public static BinaryFloatingPointIeee754Reference<T> Sinh(BinaryFloatingPointIeee754Reference<T> x) => T.Sinh(x);
            public static BinaryFloatingPointIeee754Reference<T> SinPi(BinaryFloatingPointIeee754Reference<T> x) => T.SinPi(x);
            public static BinaryFloatingPointIeee754Reference<T> Sqrt(BinaryFloatingPointIeee754Reference<T> x) => T.Sqrt(x);
            public static BinaryFloatingPointIeee754Reference<T> Tan(BinaryFloatingPointIeee754Reference<T> x) => T.Tan(x);
            public static BinaryFloatingPointIeee754Reference<T> Tanh(BinaryFloatingPointIeee754Reference<T> x) => T.Tanh(x);
            public static BinaryFloatingPointIeee754Reference<T> TanPi(BinaryFloatingPointIeee754Reference<T> x) => T.TanPi(x);

            public static bool TryParse(ReadOnlySpan<char> s, NumberStyles style, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryFloatingPointIeee754Reference<T> result)
            {
                bool succeeded = T.TryParse(s, style, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse([NotNullWhen(true)] string? s, NumberStyles style, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryFloatingPointIeee754Reference<T> result)
            {
                bool succeeded = T.TryParse(s, style, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryFloatingPointIeee754Reference<T> result)
            {
                bool succeeded = T.TryParse(s, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out BinaryFloatingPointIeee754Reference<T> result)
            {
                bool succeeded = T.TryParse(s, provider, out T actualResult);
                result = actualResult;
                return succeeded;
            }

            public int CompareTo(object? obj)
            {
                if (obj is not BinaryFloatingPointIeee754Reference<T> other)
                {
                    return obj is null ? 1 : throw new ArgumentException();
                }

                return CompareTo(other);
            }

            public int CompareTo(BinaryFloatingPointIeee754Reference<T>? other) => other is null ? 1 : Value.CompareTo(other.Value);
            public override bool Equals([NotNullWhen(true)] object? obj) => obj is BinaryFloatingPointIeee754Reference<T> other && Equals(other);
            public bool Equals(BinaryFloatingPointIeee754Reference<T>? other) => other is not null && Value.Equals(other.Value);
            public int GetExponentByteCount() => Value.GetExponentByteCount();
            public int GetExponentShortestBitLength() => Value.GetExponentShortestBitLength();
            public override int GetHashCode() => Value.GetHashCode();
            public int GetSignificandBitLength() => Value.GetSignificandBitLength();
            public int GetSignificandByteCount() => Value.GetSignificandByteCount();
            public override string ToString() => Value.ToString()!;
            public string ToString(string? format, IFormatProvider? formatProvider) => Value.ToString(format, formatProvider);
            public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) => Value.TryFormat(destination, out charsWritten, format, provider);
            public bool TryWriteExponentBigEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteExponentBigEndian(destination, out bytesWritten);
            public bool TryWriteExponentLittleEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteExponentLittleEndian(destination, out bytesWritten);
            public bool TryWriteSignificandBigEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteSignificandBigEndian(destination, out bytesWritten);
            public bool TryWriteSignificandLittleEndian(Span<byte> destination, out int bytesWritten) => Value.TryWriteSignificandLittleEndian(destination, out bytesWritten);

            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertFromChecked<TOther>(TOther value, out BinaryFloatingPointIeee754Reference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromChecked(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToChecked(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertFromSaturating<TOther>(TOther value, out BinaryFloatingPointIeee754Reference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromSaturating(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToSaturating(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertFromTruncating<TOther>(TOther value, out BinaryFloatingPointIeee754Reference<T> result)
            {
                if (typeof(TOther) == typeof(T))
                {
                    result = (T)(object)value;
                    return true;
                }

                bool succeeded = T.TryConvertFromTruncating(value, out T actualResult);

                if (!succeeded)
                {
                    succeeded = TOther.TryConvertToTruncating(value, out actualResult);
                }

                result = actualResult;
                return succeeded;
            }

            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertToChecked<TOther>(BinaryFloatingPointIeee754Reference<T> value, out TOther result) => T.TryConvertToChecked(value.Value, out result);
            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertToSaturating<TOther>(BinaryFloatingPointIeee754Reference<T> value, out TOther result) => T.TryConvertToSaturating(value.Value, out result);
            static bool INumberBase<BinaryFloatingPointIeee754Reference<T>>.TryConvertToTruncating<TOther>(BinaryFloatingPointIeee754Reference<T> value, out TOther result) => T.TryConvertToTruncating(value.Value, out result);

            public static BinaryFloatingPointIeee754Reference<T> operator +(BinaryFloatingPointIeee754Reference<T> value) => +value.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator +(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value + right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator -(BinaryFloatingPointIeee754Reference<T> value) => -value.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator -(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value - right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator ~(BinaryFloatingPointIeee754Reference<T> value) => ~value.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator ++(BinaryFloatingPointIeee754Reference<T> value) => value.Value + T.One;
            public static BinaryFloatingPointIeee754Reference<T> operator --(BinaryFloatingPointIeee754Reference<T> value) => value.Value - T.One;
            public static BinaryFloatingPointIeee754Reference<T> operator *(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value * right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator /(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value / right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator %(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value % right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator &(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value & right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator |(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value | right.Value;
            public static BinaryFloatingPointIeee754Reference<T> operator ^(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value ^ right.Value;
            public static bool operator ==(BinaryFloatingPointIeee754Reference<T>? left, BinaryFloatingPointIeee754Reference<T>? right) => left is null ? right is null : left.Equals(right);
            public static bool operator !=(BinaryFloatingPointIeee754Reference<T>? left, BinaryFloatingPointIeee754Reference<T>? right) => !(left == right);
            public static bool operator <(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value < right.Value;
            public static bool operator >(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value > right.Value;
            public static bool operator <=(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value <= right.Value;
            public static bool operator >=(BinaryFloatingPointIeee754Reference<T> left, BinaryFloatingPointIeee754Reference<T> right) => left.Value >= right.Value;

            private static TNumber BinaryLog2<TNumber>(TNumber value) where TNumber : IBinaryNumber<TNumber> => TNumber.Log2(value);
        }

}
