using System;
using System.Runtime.InteropServices;

namespace NeutralBcl;

// Prototype only: the same managed IL must be usable on every target.
// Query target facts, rather than compiling out source branches on the build host.
public static class TargetFacts
{
    [StructLayout(LayoutKind.Sequential)]
    public struct NativeRecord
    {
        public byte Marker;
        public nint Value;
        public int Tail;
    }

    public static int PointerSize => IntPtr.Size;
    public static bool LittleEndian => BitConverter.IsLittleEndian;
    public static string Os => OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other";

    public static unsafe int StorageWidth() => sizeof(nint);
    public static unsafe int RecordSize() => sizeof(NativeRecord);
    public static unsafe int RecordValueOffset()
    {
        NativeRecord record = default;
        return (int)((byte*)&record.Value - (byte*)&record);
    }

    public static bool CheckedWordConversionRejects(long value)
    {
        try { _ = checked((nint)value); return false; }
        catch (OverflowException) { return true; }
    }

    // A neutral managed caller has no knowledge of the OS-native import.
    public static bool IsProcessIdValid(Func<int> nativeProcessId) => nativeProcessId() > 0;
}
