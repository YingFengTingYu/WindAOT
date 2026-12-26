using System.Diagnostics;
using System.Text;

internal sealed record Result(int Exit, string Output, string Error);

internal static class ProcessRunner
{
    internal static string DesktopHost(string target, bool required = false)
    {
        string arch = target == "x86" ? "X86" : "X64";
        var folder = target == "x86" ? Environment.SpecialFolder.ProgramFilesX86 : Environment.SpecialFolder.ProgramFiles;
        string root = Environment.GetEnvironmentVariable("DOTNET_ROOT_" + arch) ??
            Path.Combine(Environment.GetFolderPath(folder), "dotnet");
        string host = Path.Combine(root, "dotnet.exe");
        string app = Path.Combine(root, "shared", "Microsoft.NETCore.App");
        if (File.Exists(host) && Directory.Exists(app) && Directory.EnumerateDirectories(app, "10.*").Any()) return host;
        if (required) throw new FileNotFoundException($"Set DOTNET_ROOT_{arch} to a .NET 10 {target} runtime to compare matching graphics drivers.");
        return "dotnet";
    }

    private static async Task<string> ReadText(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var bytes = buffer.GetBuffer();
        int n = checked((int)buffer.Length);
        // A redirected .NET console on Windows can use the system code page.
        // WindAOT emits UTF-8. Compare decoded characters including e.g. ±.
        try { return new UTF8Encoding(false, true).GetString(bytes, 0, n); }
        catch (DecoderFallbackException) when (OperatingSystem.IsWindows())
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(0)!.GetString(bytes, 0, n);
        }
    }

    internal static Result Run(string cwd, string app, IEnumerable<string> args,
        Dictionary<string, string>? environment = null, int? expected = 0, int timeout = 180_000)
    {
        using var process = new Process();
        var info = process.StartInfo;
        info.FileName = app;
        info.WorkingDirectory = cwd;
        info.UseShellExecute = false;
        // Inherit the verifier's UTF-8 console for both PATH and absolute
        // dotnet hosts. A new console can replace non-BMP characters before
        // a managed child even writes them to the redirected output pipe.
        info.CreateNoWindow = !Path.GetFileNameWithoutExtension(app).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        info.WindowStyle = ProcessWindowStyle.Hidden;
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        foreach (var arg in args) info.ArgumentList.Add(arg);
        if (environment != null)
            foreach (var item in environment) info.Environment[item.Key] = item.Value;
        if (!process.Start()) throw new Exception("Unable to launch " + app);
        var output = ReadText(process.StandardOutput.BaseStream);
        var error = ReadText(process.StandardError.BaseStream);
        if (!process.WaitForExit(timeout))
        {
            process.Kill(true);
            process.WaitForExit();
            throw new Exception($"Process timed out: {app}");
        }
        var result = new Result(process.ExitCode, output.Result.ReplaceLineEndings("\n"), error.Result.ReplaceLineEndings("\n"));
        if (expected != null && result.Exit != expected)
            throw new Exception($"{app} {string.Join(' ', args)}: exit {process.ExitCode}\n{result.Output}\n{result.Error}");
        return result;
    }
}
