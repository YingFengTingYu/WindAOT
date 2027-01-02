using System.Diagnostics;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

using Process self = Process.GetCurrentProcess();
ProcessModule? main = self.MainModule;
if (main == null || main.ModuleMemorySize <= 0 || main.BaseAddress == IntPtr.Zero ||
    !File.Exists(main.FileName) || !string.Equals(Path.GetFileName(main.FileName),
        main.ModuleName, StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Invalid main module");
bool executable = false, kernel = false;
foreach (ProcessModule module in self.Modules)
{
    executable |= module.BaseAddress == main.BaseAddress;
    kernel |= string.Equals(module.ModuleName, "kernel32.dll", StringComparison.OrdinalIgnoreCase);
}
if (!executable || !kernel) throw new InvalidOperationException("Missing process module");
Console.WriteLine("Main module and Kernel32 enumerated");

// Use only this test process. Exercise both queries without changing limits.
nint min = self.MinWorkingSet, max = self.MaxWorkingSet;
if (min <= 0 || max < min) throw new InvalidOperationException("Invalid working set");
self.MaxWorkingSet = max;
self.Refresh();
if (self.MinWorkingSet != min || self.MaxWorkingSet != max)
    throw new InvalidOperationException("Working set limits changed");
Console.WriteLine("Working set limits round-tripped");
