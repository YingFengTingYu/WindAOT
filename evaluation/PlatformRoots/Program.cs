extern alias shadow;
using System;
using System.Runtime.CompilerServices;
using Other = shadow::System.OperatingSystem;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Select() =>
        OperatingSystem.IsWindows() ? LoadWindows() :
        OperatingSystem.IsMacOS() ? LoadApple() :
        OperatingSystem.IsLinux() ? LoadLinux() :
        OperatingSystem.IsFreeBSD() ? LoadBsd() : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadWindows() => 1;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadApple() => 2;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadLinux() => 3;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadBsd() => 4;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool PlatformFlag() => OperatingSystem.IsWindows();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ShadowTrue() => 7;
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ShadowFalse() => 9;

    static void Main()
    {
        if (Select() != 1 || !PlatformFlag()) throw new Exception("Windows branch");
        if ((Other.IsWindows() ? ShadowTrue() : ShadowFalse()) != 9 || Other.Check() != 11)
            throw new Exception("Namesake was folded");
        Console.WriteLine("Platform roots passed");
    }
}
