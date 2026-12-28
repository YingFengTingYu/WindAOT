extern alias shadow;
using System;
using System.Runtime.CompilerServices;
using Other = shadow::System.OperatingSystem;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Select() =>
        OperatingSystem.IsWindows() ? WindowsCase.Load() :
        OperatingSystem.IsMacOS() ? LoadApple() :
        OperatingSystem.IsLinux() ? LoadLinux() :
        OperatingSystem.IsFreeBSD() ? LoadBsd() : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadApple() => OtherCase.Apple();
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadLinux() => OtherCase.Linux();
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int LoadBsd() => OtherCase.Bsd();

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
