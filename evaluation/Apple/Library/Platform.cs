using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

// Exercise the native archive and the optional PAL dependencies that a
// consumer would otherwise have to rediscover when linking a static library.
static class Platform
{
    [ThreadStatic] static int calls;
    [ThreadStatic] static Thread owner;

    [DllImport("__Internal", SetLastError = true)]
    static extern void AppleSetError(int code);

    // Enter twice from a foreign thread, keeping both scalar and managed
    // thread statics alive across a collection and two native transitions.
    [UnmanagedCallersOnly(EntryPoint = "VerifyThread")]
    public static int VerifyThread()
    {
        int current = Interlocked.Increment(ref calls);
        if (current == 1) owner = Thread.CurrentThread;
        AppleSetError(100 + current);
        if (Marshal.GetLastPInvokeError() != 100 + current) return -2;
        GC.Collect();
        return ReferenceEquals(owner, Thread.CurrentThread) ? current : -1;
    }

    [DllImport("__Internal")]
    static extern int ApplePlatform();

    [UnmanagedCallersOnly(EntryPoint = "VerifyPlatform")]
    public static int VerifyPlatform()
    {
        try
        {
            using var key = RSA.Create(2048);
            byte[] data = [0x43, 0x4C, 0x49];
            var signature = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            if (!key.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return -1;
            if (CultureInfo.GetCultureInfo("sv-SE").CompareInfo.Compare("ä", "z") <= 0) return -2;
            return ApplePlatform();
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return -3;
        }
    }
}
