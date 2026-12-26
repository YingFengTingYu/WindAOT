using System;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Loaded once by Measure.ps1. The child is run directly and both pipes are
// drained concurrently. No polling timer competes with the measured process.
public static class ProcessProbe
{
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, [Out] byte[] counters, int size);

    public sealed class RunResult
    {
        public double WallMs;
        public long PeakWorkingSetBytes;
        public string Output;
        public string Error;
        public int ExitCode;
    }

    public static RunResult Run(string exe, string cwd, string[] args, IDictionary env, int timeoutSeconds)
    {
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args) info.ArgumentList.Add(arg);
        foreach (DictionaryEntry pair in env) info.Environment[(string)pair.Key] = (string)pair.Value;
        foreach (string key in new[] { "DOTNET_GCStress", "COMPlus_GCStress", "WINDAOT_GC_STRESS",
                                       "WINDAOT_GC_STATS", "WINDAOT_PROFILE", "WINDAOT_WATCH", "WINDAOT_TRACE" })
            info.Environment.Remove(key);
        info.Environment["DOTNET_EnableDiagnostics"] = "0";

        using var process = new Process { StartInfo = info };
        long start = Stopwatch.GetTimestamp();
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(checked(timeoutSeconds * 1000)))
        {
            process.Kill(true);
            process.WaitForExit();
            throw new TimeoutException(exe + " exceeded " + timeoutSeconds + " s");
        }
        long elapsed = Stopwatch.GetTimestamp() - start;
        // PROCESS_MEMORY_COUNTERS starts with two DWORDs, then eight SIZE_T
        // fields. Query the retained handle after exit, even for short runs.
        byte[] counters = new byte[8 + 8 * IntPtr.Size];
        if (!GetProcessMemoryInfo(process.Handle, counters, counters.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new RunResult
        {
            WallMs = elapsed * 1000.0 / Stopwatch.Frequency,
            PeakWorkingSetBytes = IntPtr.Size == 8 ? BitConverter.ToInt64(counters, 8) : BitConverter.ToUInt32(counters, 8),
            Output = stdout.GetAwaiter().GetResult(),
            Error = stderr.GetAwaiter().GetResult(),
            ExitCode = process.ExitCode
        };
    }
}
