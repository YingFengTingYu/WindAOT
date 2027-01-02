using System.Diagnostics;
using System.Runtime.Versioning;
using static System.Environment;

[assembly: SupportedOSPlatform("windows")]

foreach (SpecialFolder folder in new[] { SpecialFolder.Windows, SpecialFolder.UserProfile,
    SpecialFolder.ApplicationData, SpecialFolder.LocalApplicationData, SpecialFolder.DesktopDirectory })
{
    string path = GetFolderPath(folder);
    if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path) ||
        path != GetFolderPath(folder, SpecialFolderOption.DoNotVerify))
        throw new InvalidOperationException(folder.ToString());
}
if (!string.Equals(GetFolderPath(SpecialFolder.Windows), Path.GetDirectoryName(SystemDirectory),
    StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Unexpected Windows directory");
Console.WriteLine("System and user folders resolved");

FileVersionInfo version = FileVersionInfo.GetVersionInfo(Path.Combine(SystemDirectory, "kernel32.dll"));
if (version.FileMajorPart < 5 || version.FileBuildPart <= 0 || string.IsNullOrEmpty(version.FileVersion))
    throw new InvalidOperationException("Missing system version resource");
string plain = Path.GetTempFileName();
try
{
    if (FileVersionInfo.GetVersionInfo(plain).FileVersion != null)
        throw new InvalidOperationException("Unexpected version for an empty file");
}
finally
{
    File.Delete(plain);
}
Console.WriteLine("File version resources and empty file checked");
