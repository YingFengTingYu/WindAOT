using System.Globalization;
using System.Numerics;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

static T Saturate<T, U>(U value) where T : INumberBase<T> where U : INumberBase<U>
    => T.CreateSaturating(value);
static T Truncate<T, U>(U value) where T : INumberBase<T> where U : INumberBase<U>
    => T.CreateTruncating(value);
static T Checked<T, U>(U value) where T : INumberBase<T> where U : INumberBase<U>
    => T.CreateChecked(value);

Console.WriteLine(Saturate<Int128, long>(long.MinValue) == long.MinValue);
Console.WriteLine(Saturate<UInt128, long>(-73) == 0);
Console.WriteLine(Saturate<UInt128, int>(-3) == 0);
Console.WriteLine(Saturate<Int128, ulong>(ulong.MaxValue) == ulong.MaxValue);
Console.WriteLine(Saturate<UInt128, ulong>(ulong.MaxValue) == ulong.MaxValue);
Console.WriteLine(Truncate<UInt128, int>(-1) == UInt128.MaxValue);
Console.WriteLine((int)Truncate<Int128, uint>(42) == 42);
Console.WriteLine(Saturate<Int128, nint>(-5) == -5);
Console.WriteLine(Saturate<UInt128, nuint>(nuint.MaxValue) == nuint.MaxValue);
Console.WriteLine(Saturate<Int128, char>('A') == 65);
Console.WriteLine(Int128.CreateSaturating(-9) == -9);
Console.WriteLine(UInt128.CreateSaturating(-3) == 0);
Console.WriteLine((int)Checked<BigInteger, long>(-7));
Console.WriteLine((int)Saturate<BigInteger, int>(-11));
Console.WriteLine((int)Truncate<BigInteger, uint>(13));
Console.WriteLine(Saturate<int, Int128>(Int128.MaxValue) == int.MaxValue);
Console.WriteLine(Saturate<ulong, BigInteger>(BigInteger.MinusOne) == 0);
Console.WriteLine(Truncate<uint, UInt128>(UInt128.MaxValue) == uint.MaxValue);
Console.WriteLine(Truncate<Int128, double>(-25.75) == -25);
Console.WriteLine(UInt128.CreateTruncating(81.5f) == 81);
Console.WriteLine(Saturate<UInt128, double>(-25.75) == 0);
Console.WriteLine(Saturate<float, Half>((Half)1.5f) == 1.5f);
Console.WriteLine(Checked<int, Half>((Half)(-117.5f)) == -117);
try { Console.WriteLine(Checked<long, UInt128>(UInt128.MaxValue)); }
catch (OverflowException) { Console.WriteLine("checked overflow"); }

static T Parse<T>(string text) where T : IParsable<T>
    => T.Parse(text, CultureInfo.InvariantCulture);
static bool Try<T>(string text, out T value) where T : IParsable<T>
    => T.TryParse(text, CultureInfo.InvariantCulture, out value);
static T Styled<T>(string text, NumberStyles style) where T : INumberBase<T>
    => T.Parse(text, style, CultureInfo.InvariantCulture);
static bool TryStyled<T>(string text, NumberStyles style, out T value) where T : INumberBase<T>
    => T.TryParse(text, style, CultureInfo.InvariantCulture, out value);

Console.WriteLine((int)Parse<char>("東"));
Console.WriteLine((long)Parse<nint>("-83"));
Console.WriteLine((ulong)Parse<nuint>("144"));
Console.WriteLine(Try<char>("xy", out var ch));
Console.WriteLine((int)ch);
Console.WriteLine(Try<nint>("42", out var signed));
Console.WriteLine((long)signed);
Console.WriteLine(Try<nuint>("-1", out var unsigned));
Console.WriteLine((ulong)unsigned);
Console.WriteLine((int)Styled<char>("7", NumberStyles.Integer));
Console.WriteLine((long)Styled<nint>("FF", NumberStyles.HexNumber));
Console.WriteLine((ulong)Styled<nuint>("ffff", NumberStyles.HexNumber));
Console.WriteLine(TryStyled<char>(" ", NumberStyles.Integer, out ch));
Console.WriteLine((int)ch);
Console.WriteLine(TryStyled<nint>("bad", NumberStyles.Integer, out signed));
Console.WriteLine((long)signed);
Console.WriteLine(TryStyled<nuint>("18446744073709551616", NumberStyles.Integer, out unsigned));
Console.WriteLine((ulong)unsigned);
try { _ = Parse<char>(""); } catch (FormatException) { Console.WriteLine("invalid char"); }
try { _ = Parse<nuint>("-1"); } catch (OverflowException) { Console.WriteLine("unsigned overflow"); }

Console.WriteLine(Checked<Int128, decimal>(-12.75m) == -12);
Console.WriteLine(Truncate<UInt128, decimal>(-3m) == 0);
Console.WriteLine(Saturate<UInt128, decimal>(decimal.MinValue) == 0);
Console.WriteLine(Saturate<decimal, Int128>(Int128.MinValue) == decimal.MinValue);
Console.WriteLine(Saturate<decimal, UInt128>(UInt128.MaxValue) == decimal.MaxValue);
Console.WriteLine(Truncate<decimal, UInt128>(UInt128.MaxValue) == decimal.MaxValue);
Console.WriteLine(Truncate<Int128, decimal>(decimal.MaxValue) == ((Int128)1 << 96) - 1);
Console.WriteLine(Checked<decimal, UInt128>((UInt128)1 << 84) == 19342813113834066795298816m);
Console.WriteLine(Checked<decimal, Half>((Half)(-1.5f)) == -1.5m);
Console.WriteLine((float)Checked<Half, decimal>(1.5m) == 1.5f);
Console.WriteLine(Checked<decimal, BigInteger>((BigInteger)(-42)) == -42m);
Console.WriteLine((long)Truncate<BigInteger, decimal>(-42.95m) == -42);
Console.WriteLine(Checked<decimal, nuint>(nuint.MaxValue) == (IntPtr.Size == 8 ? 18446744073709551615m : 4294967295m));
Console.WriteLine(Checked<decimal, nint>(-23) == -23m);
Console.WriteLine(Saturate<nint, decimal>(decimal.MinValue) == nint.MinValue);
Console.WriteLine(Saturate<nuint, decimal>(decimal.MaxValue) == nuint.MaxValue);
Console.WriteLine(Truncate<nuint, decimal>(-3m) == 0);
Console.WriteLine((long)Checked<nint, decimal>(-82.9m));
try { _ = Checked<nuint, decimal>(-1m); } catch (OverflowException) { Console.WriteLine("native overflow"); }
try { _ = Checked<decimal, UInt128>(UInt128.MaxValue); } catch (OverflowException) { Console.WriteLine("decimal overflow"); }
try { _ = Checked<UInt128, decimal>(-5m); } catch (OverflowException) { Console.WriteLine("negative overflow"); }

try { Console.WriteLine((ulong)Checked<nuint, long>(-1)); }
catch (OverflowException) { Console.WriteLine("unsigned negative"); }
Console.WriteLine((ulong)Saturate<nuint, long>(-7));
Console.WriteLine((ulong)Truncate<nuint, long>(-1) == (ulong)nuint.MaxValue);
try { Console.WriteLine(Checked<ulong, nuint>(nuint.MaxValue)); }
catch (OverflowException) { Console.WriteLine("unexpected source overflow"); }
try { Console.WriteLine(Checked<long, nuint>(nuint.MaxValue)); }
catch (OverflowException) { Console.WriteLine("signed overflow"); }
Console.WriteLine(Saturate<long, nuint>(nuint.MaxValue));
Console.WriteLine((ulong)Saturate<nuint, double>(double.PositiveInfinity));
Console.WriteLine((ulong)Saturate<nuint, double>(-1.99));
Console.WriteLine(Checked<double, nuint>(nuint.MaxValue) == (double)nuint.MaxValue);
Console.WriteLine(Truncate<UInt128, nuint>(nuint.MaxValue) == nuint.MaxValue);

static T Larger<T>(T a, T b) where T : INumberBase<T> => T.MaxMagnitude(a, b);
static T Smaller<T>(T a, T b) where T : INumberBase<T> => T.MinMagnitude(a, b);
static T LargerNumber<T>(T a, T b) where T : INumberBase<T> => T.MaxMagnitudeNumber(a, b);
static T SmallerNumber<T>(T a, T b) where T : INumberBase<T> => T.MinMagnitudeNumber(a, b);
static bool Normal<T>(T value) where T : INumberBase<T> => T.IsNormal(value);
Console.WriteLine((int)Larger(char.MaxValue, 'A'));
Console.WriteLine((int)Smaller(char.MaxValue, 'A'));
Console.WriteLine((int)LargerNumber('x', '\u8000'));
Console.WriteLine((int)SmallerNumber('\u8000', char.MinValue));
Console.WriteLine(Normal(0m));
Console.WriteLine(Normal(new decimal(0, 0, 0, true, 28)));
Console.WriteLine(Normal(new decimal(1, 0, 0, false, 28)));
Console.WriteLine(Normal(new decimal(0, 0, 1, true, 0)));
Console.WriteLine(Normal(decimal.MaxValue));

static T Euler<T>() where T : IFloatingPointConstants<T> => T.E;
static T Pi<T>() where T : IFloatingPointConstants<T> => T.Pi;
static T Tau<T>() where T : IFloatingPointConstants<T> => T.Tau;
static void Words(decimal value)
{
    foreach (int word in decimal.GetBits(value)) Console.WriteLine(word);
}
Words(Euler<decimal>());
Words(Pi<decimal>());
Words(Tau<decimal>());
Console.WriteLine(Pi<double>() == Math.PI);
Console.WriteLine(Tau<float>() == MathF.Tau);

static bool SameInstant(DateTimeOffset a, DateTimeOffset b) => DateTimeOffset.Equals(a, b);
var utc = new DateTimeOffset(864000000000L, TimeSpan.Zero);
var east = utc.ToOffset(TimeSpan.FromHours(14));
var west = utc.ToOffset(TimeSpan.FromHours(-14));
Console.WriteLine(SameInstant(east, west));
Console.WriteLine(SameInstant(east, west.AddTicks(1)));
Console.WriteLine(SameInstant(east, new DateTimeOffset(east.Ticks, TimeSpan.Zero)));
Console.WriteLine(east.Equals(west));
Console.WriteLine(east.EqualsExact(west));
Console.WriteLine(SameInstant(DateTimeOffset.MinValue, DateTimeOffset.MinValue.ToOffset(TimeSpan.FromHours(14))));
Console.WriteLine(SameInstant(DateTimeOffset.MaxValue, DateTimeOffset.MaxValue.ToOffset(TimeSpan.FromHours(-14))));
Func<DateTimeOffset, DateTimeOffset, bool> same = DateTimeOffset.Equals;
Console.WriteLine(same(east, utc));
Console.WriteLine(same(east, utc.AddTicks(-1)));

static T Utf<T>(ReadOnlySpan<byte> text) where T : IUtf8SpanParsable<T>
    => T.Parse(text, CultureInfo.InvariantCulture);
static bool TryUtf<T>(ReadOnlySpan<byte> text, out T value) where T : IUtf8SpanParsable<T>
    => T.TryParse(text, CultureInfo.InvariantCulture, out value);

Console.WriteLine((int)Utf<char>("A"u8));
Console.WriteLine((int)Utf<char>("東"u8));
Console.WriteLine((int)Utf<char>("\0"u8));
Console.WriteLine(TryUtf<char>("ß"u8, out char unit));
Console.WriteLine((int)unit);
Console.WriteLine(TryUtf<char>("ab"u8, out unit));
Console.WriteLine((int)unit);
Console.WriteLine(TryUtf<char>("😃"u8, out unit));
Console.WriteLine((int)unit);
Console.WriteLine(TryUtf<char>([0xC0, 0x80], out unit));
Console.WriteLine(TryUtf<char>([0xE4, 0xB8], out unit));
Console.WriteLine(TryUtf<char>([0xED, 0xA0, 0x80], out unit));
try { _ = Utf<char>(""u8); } catch (FormatException) { Console.WriteLine("empty utf8"); }
try { _ = Utf<char>("😃"u8); } catch (OverflowException) { Console.WriteLine("non BMP"); }
Console.WriteLine((long)Utf<nint>("-96"u8));
Console.WriteLine((ulong)Utf<nuint>("+42"u8));
Console.WriteLine(TryUtf<nint>("-9223372036854775808"u8, out var signedUtf));
Console.WriteLine((long)signedUtf);
Console.WriteLine(TryUtf<nuint>("18446744073709551615"u8, out var unsignedUtf));
Console.WriteLine((ulong)unsignedUtf);
Console.WriteLine(TryUtf<nuint>("-1"u8, out unsignedUtf));
Console.WriteLine((ulong)unsignedUtf);
Console.WriteLine(TryUtf<nint>("12x"u8, out signedUtf));
Console.WriteLine((long)signedUtf);
try { _ = Utf<nuint>("18446744073709551616"u8); } catch (OverflowException) { Console.WriteLine("utf8 overflow"); }
Console.WriteLine((int)Utf<char>("\uFFFF"u8));
Console.WriteLine(TryUtf<char>("\uFFFD"u8, out unit));
Console.WriteLine((int)unit);
Console.WriteLine(TryUtf<char>([0xF4, 0x90, 0x80, 0x80], out unit));
Console.WriteLine((int)unit);
try { _ = Utf<char>([0xC0, 0x80]); } catch (FormatException) { Console.WriteLine("malformed utf8"); }
try { _ = Utf<nint>("9223372036854775808"u8); } catch (OverflowException) { Console.WriteLine("signed utf8 overflow"); }
try { _ = Utf<nint>("123x"u8); } catch (FormatException) { Console.WriteLine("invalid number"); }

// System.Runtime.Numerics and CoreLib both declare internal Number and
// ThrowHelper types. Keep the two helpers and their resource owners distinct.
var wide = (BigInteger.One << 88) + 37;
Console.WriteLine(wide.ToString("D", CultureInfo.InvariantCulture));
Console.WriteLine($"{wide:X}");
try { Console.WriteLine(wide.ToString("Q", CultureInfo.InvariantCulture)); }
catch (FormatException) { Console.WriteLine("invalid BigInteger format"); }
try { Console.WriteLine(42.ToString("Q", CultureInfo.InvariantCulture)); }
catch (FormatException) { Console.WriteLine("invalid Int32 format"); }
