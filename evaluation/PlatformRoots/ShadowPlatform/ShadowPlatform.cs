using System.Runtime.CompilerServices;

namespace System;
public static class OperatingSystem
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsWindows() => false;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsLinux() => true;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Check() => IsLinux() ? 11 : 17;
}
