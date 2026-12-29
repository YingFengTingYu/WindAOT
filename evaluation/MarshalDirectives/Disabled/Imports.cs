using System;
using System.Runtime.InteropServices;

public static class Imports
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Word { public int Value; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Flag { public bool Enabled; public byte Tag; }

    // Invalid signatures must fail before loading a native library.
    private const string Missing = "unreachable_marshalling_probe";

#pragma warning disable CA1420 // Deliberately unsupported when runtime marshalling is disabled.
    [DllImport(Missing)]
    public static extern int BlittableRef(ref Word word);

    [DllImport(Missing)]
    public static extern void BlittableArray(Word[] words);

    [DllImport(Missing)]
    public static extern int FlagRef(ref Flag flag);

    [DllImport(Missing)]
    public static extern int FlagArray(Flag[] flags);
#pragma warning restore CA1420

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("libc", EntryPoint = "getpid")]
    private static extern int GetPid();

    public static bool Scalar() =>
        OperatingSystem.IsWindows() ? GetCurrentProcessId() != 0 : GetPid() > 0;
}
