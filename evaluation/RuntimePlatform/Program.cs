using System.Runtime.InteropServices;

// Keep the direct and reflective paths independent of the conversion host.
var process = RuntimeInformation.ProcessArchitecture;
var system = RuntimeInformation.OSArchitecture;
var reflected = typeof(RuntimeInformation).GetProperty(nameof(RuntimeInformation.ProcessArchitecture))!.GetMethod!;
var readArchitecture = reflected.CreateDelegate<Func<Architecture>>();
Console.WriteLine($"process={process}");
Console.WriteLine($"os={system}");
Console.WriteLine($"process64={Environment.Is64BitProcess}");
Console.WriteLine($"system64={Environment.Is64BitOperatingSystem}");
Console.WriteLine($"ridData={AppContext.GetData("RUNTIME_IDENTIFIER") ?? "<null>"}");
Console.WriteLine($"rid={RuntimeInformation.RuntimeIdentifier}");
Console.WriteLine($"width={IntPtr.Size}");
Console.WriteLine($"target={(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : "other")}");

if (process != readArchitecture() || !process.Equals(reflected.Invoke(null, null))) return 11;
if (!Environment.Is64BitProcess.Equals(typeof(Environment).GetProperty(nameof(Environment.Is64BitProcess))!.GetValue(null))) return 12;
if (!Environment.Is64BitOperatingSystem.Equals(typeof(Environment).GetProperty(nameof(Environment.Is64BitOperatingSystem))!.GetValue(null))) return 13;
if (!IntPtr.Size.Equals(typeof(IntPtr).GetProperty(nameof(IntPtr.Size))!.GetValue(null))) return 14;
if (!UIntPtr.Size.Equals(typeof(UIntPtr).GetProperty(nameof(UIntPtr.Size))!.GetValue(null))) return 15;
if (!system.Equals(typeof(RuntimeInformation).GetProperty(nameof(RuntimeInformation.OSArchitecture))!.GetValue(null))) return 16;
// Optional Linux link fixture in os-query.cpp exercises both edges of the OS query.
if (args is ["unknown"] && system != process) return 17;
if (args is ["aarch64"] && (system != Architecture.Arm64 || !Environment.Is64BitOperatingSystem)) return 18;
return 0;
