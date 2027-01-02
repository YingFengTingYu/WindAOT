#:property TargetFramework=net11.0
#:property InvariantGlobalization=true
#:property PublishAot=false
using System.Reflection;
using System.Runtime.InteropServices;

internal static class Interop
{
    private const string Missing = "WindMissing_9d41c471";
    private const string Alias = "WindPrivateAlias_9d41c471";
    private static int failures;
    private static int resolutions;

    private static Assembly Owner => typeof(Interop).Assembly;
    private static string Library => OperatingSystem.IsWindows() ? "kernel32.dll" : "libc.so";
    private static string Entry => OperatingSystem.IsWindows() ? "GetCurrentProcessId" : "getpid";

    [DllImport(Missing, EntryPoint = Missing, ExactSpelling = true)]
    private static extern int MissingModule();

    [DllImport("libc.so", EntryPoint = Missing, ExactSpelling = true)]
    private static extern int MissingUnixSymbol();

    [DllImport("kernel32.dll", EntryPoint = Missing, ExactSpelling = true)]
    private static extern int MissingWindowsSymbol();

    [DllImport("c", EntryPoint = "getpid", ExactSpelling = true)]
    private static extern int ShortName();

    [DllImport(Alias, EntryPoint = "getpid", ExactSpelling = true)]
    private static extern int AliasUnix();

    [DllImport(Alias, EntryPoint = "GetCurrentProcessId", ExactSpelling = true)]
    private static extern int AliasWindows();

    [DllImport("libc.so", EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", SetLastError = true, ExactSpelling = true,
        CharSet = CharSet.Unicode)]
    private static extern uint Attributes(string path);

    private static void Check(string name, Action probe)
    {
        try
        {
            probe();
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL " + name + " " + ex.GetType().Name + " " + ex.HResult);
            ++failures;
        }
    }

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException();
    }

    private static void Throws<T>(Action run, string? param = null) where T : Exception
    {
        try { run(); }
        catch (Exception error)
        {
            Require(error.GetType() == typeof(T));
            if (param != null) Require(error is ArgumentException ex && ex.ParamName == param);
            return;
        }
        throw new InvalidOperationException();
    }

    private static void Verify(nint module, string entry)
    {
        Require(module != 0);
        try
        {
            Require(NativeLibrary.TryGetExport(module, entry, out nint address));
            Require(address != 0 && NativeLibrary.GetExport(module, entry) == address);
            Require(!NativeLibrary.TryGetExport(module, Missing, out address) && address == 0);
            Throws<EntryPointNotFoundException>(() => NativeLibrary.GetExport(module, Missing));
            Throws<ArgumentNullException>(() => NativeLibrary.TryGetExport(module, null!, out _), "name");
        }
        finally { NativeLibrary.Free(module); }
    }

    private static void Names()
    {
        Verify(NativeLibrary.Load(Library), Entry);
        if (OperatingSystem.IsAndroid())
        {
            Verify(NativeLibrary.Load("libc"), Entry);
            Require(ShortName() == Environment.ProcessId);
            foreach (string name in new[] { "c", "c.so", "libc", "libc.so" })
                Verify(NativeLibrary.Load(name, Owner, null), Entry);
            Require(NativeLibrary.TryLoad("log", Owner, null, out nint log));
            Verify(log, "__android_log_write");
            Require(!NativeLibrary.TryLoad("./libc", out nint path) && path == 0);
        }
        else
        {
            Verify(NativeLibrary.Load("kernel32", Owner, null), Entry);
        }
    }

    private static void Failure()
    {
        nint handle = 42;
        Require(!NativeLibrary.TryLoad(Missing, out handle) && handle == 0);
        handle = 42;
        Require(!NativeLibrary.TryLoad(Missing, Owner, null, out handle) && handle == 0);
        Throws<DllNotFoundException>(() => NativeLibrary.Load(Missing));
        Throws<DllNotFoundException>(() => NativeLibrary.Load(Missing, Owner, null));
        Throws<ArgumentNullException>(() => NativeLibrary.TryLoad(null!, out _), "libraryPath");
        Throws<ArgumentNullException>(() => NativeLibrary.Load(null!, null!, null), "libraryName");
        Throws<ArgumentNullException>(() => NativeLibrary.Load(Missing, null!, null), "assembly");
        Throws<ArgumentNullException>(() => NativeLibrary.GetExport(0, Entry), "handle");
        NativeLibrary.Free(0);
    }

    private static void ImportErrors()
    {
        // Repeat failed lookups to check the generated import cache.
        for (int i = 0; i < 2; ++i)
        {
            Throws<DllNotFoundException>(() => MissingModule());
            if (OperatingSystem.IsWindows())
                Throws<EntryPointNotFoundException>(() => MissingWindowsSymbol());
            else
                Throws<EntryPointNotFoundException>(() => MissingUnixSymbol());
        }
    }

    private static nint Resolve(string name, Assembly owner, DllImportSearchPath? search)
    {
        if (name != Alias) return 0;
        Require(owner == Owner && search == null);
        ++resolutions;
        // The binding holds this system library for the life of the process.
        return NativeLibrary.Load(Library);
    }

    private static void Resolver()
    {
        NativeLibrary.SetDllImportResolver(Owner, Resolve);
        Throws<InvalidOperationException>(() => NativeLibrary.SetDllImportResolver(Owner, Resolve));
        Require(!NativeLibrary.TryLoad(Alias, Owner, null, out _));
        Require(resolutions == 0);
        int pid = OperatingSystem.IsWindows() ? AliasWindows() : AliasUnix();
        Require(resolutions > 0 && pid == Environment.ProcessId);
    }

    private static void LastError()
    {
        Marshal.SetLastPInvokeError(173);
        Require(Marshal.GetLastPInvokeError() == 173);
        if (OperatingSystem.IsWindows())
        {
            Require(Attributes(Missing) == uint.MaxValue && Marshal.GetLastPInvokeError() == 2);
            Require(Attributes(".") != uint.MaxValue && Marshal.GetLastPInvokeError() == 0);
        }
        else
        {
            Require(Access(Missing, 0) == -1 && Marshal.GetLastPInvokeError() == 2);
            Require(Access(".", 0) == 0 && Marshal.GetLastPInvokeError() == 0);
        }
    }

    private static int Main()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid()) return 2;
        Check("Names", Names);
        Check("Failure", Failure);
        Check("ImportErrors", ImportErrors);
        Check("LastError", LastError);
        Check("Resolver", Resolver);
        Console.WriteLine(failures == 0 ? "PASS Interop" : "FAIL Interop");
        return failures == 0 ? 0 : 1;
    }
}
