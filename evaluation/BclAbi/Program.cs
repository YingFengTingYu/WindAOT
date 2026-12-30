using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

// Run the same input on every ABI. The external runner also checks the printed
// facts against the target, so a consistently wrong self-report cannot pass.
int ptr = Unsafe.SizeOf<nint>();
int cLong = Unsafe.SizeOf<CLong>();
int nativeFloat = Unsafe.SizeOf<NFloat>();
bool little = BitConverter.IsLittleEndian;
Console.WriteLine($"abi ptr={ptr} long={cLong} nfloat={nativeFloat} little={little}");
if (ptr is not (4 or 8) || ptr != IntPtr.Size || ptr != Unsafe.SizeOf<nuint>()) return 11;
if (cLong != (OperatingSystem.IsWindows() ? 4 : ptr) || Unsafe.SizeOf<CULong>() != cLong) return 12;
if (nativeFloat != ptr || NFloat.Size != ptr) return 13;
if (new CLong(-17).Value != -17 || new CULong(uint.MaxValue).Value != uint.MaxValue) return 14;
double rounded = new NFloat(16777217.0).Value;
if (rounded != (ptr == 4 ? 16777216.0 : 16777217.0)) return 15;
if (Unsafe.SizeOf<Packed>() != 1 + 2 * cLong + 2 * ptr) return 16;
if (Unsafe.SizeOf<Native>() != 2 * cLong + 2 * ptr) return 17;
if (Marshal.SizeOf<Native>() != Unsafe.SizeOf<Native>()) return 18;
if (Marshal.OffsetOf<Native>(nameof(Native.Real)) != 2 * cLong) return 19;

uint word = 0x01020304;
if (Unsafe.As<uint, byte>(ref word) != (little ? 4 : 1)) return 20;
Span<byte> bytes = stackalloc byte[16];
BinaryPrimitives.WriteUInt32BigEndian(bytes, word);
if (bytes[0] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x04030201) return 21;
var wide = new UInt128(0x1122334455667788, 0x99aabbccddeeff01);
if (Unsafe.As<UInt128, byte>(ref wide) != (little ? 1 : 0x11)) return 22;
BinaryPrimitives.WriteUInt128LittleEndian(bytes, wide);
if (bytes[0] != 1 || bytes[15] != 0x11 || BinaryPrimitives.ReadUInt128LittleEndian(bytes) != wide) return 23;
if (Vector128.Create(1, 2, 3, 4).GetElement(2) != 3) return 24;
if (char.ToUpperInvariant('ä') != 'Ä' || char.GetNumericValue('7') != 7) return 25;
Console.WriteLine("PASS BCL ABI");
return 0;

[StructLayout(LayoutKind.Sequential)]
struct Native
{
    public CLong Signed;
    public CULong Unsigned;
    public NFloat Real;
    public nint Pointer;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct Packed
{
    public byte Tag;
    public Native Value;
}
