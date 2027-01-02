internal static class Program
{
    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static void Expect(Type type, Action action, string label)
    {
        try { action(); }
        catch (Exception error)
        {
            if (error.GetType() == type) return;
            throw new InvalidOperationException($"{label} threw {error.GetType().Name}, expected {type.Name}");
        }
        throw new InvalidOperationException($"{label} did not throw {type.Name}");
    }

    private static void Check(string root)
    {
        string target = Path.Combine(root, "target");
        string marker = Path.Combine(target, "marker");
        Directory.CreateDirectory(target);
        File.WriteAllText(marker, "kept");
        Require(!File.Exists(target) && File.Exists(marker), "ordinary file kinds");
        Expect(typeof(UnauthorizedAccessException), () => File.Delete(target), "delete directory");
        Expect(typeof(UnauthorizedAccessException), () => File.ReadAllText(target), "read directory");

        if (OperatingSystem.IsWindows()) return; // Windows runs only the common controls.

        string link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, "target");
        Require(Directory.Exists(link) && !File.Exists(link), "directory link");
        Require(new DirectoryInfo(link).LinkTarget == "target", "relative target");
        File.Delete(link);
        Require(!Directory.Exists(link) && Directory.Exists(target) && File.ReadAllText(marker) == "kept",
            "unlink must keep the target");

        File.CreateSymbolicLink(link, "missing");
        Require(File.Exists(link) && !Directory.Exists(link), "dangling link");
        Require(new FileInfo(link).LinkTarget == "missing", "dangling target");
        File.Delete(link);
        Require(!File.Exists(link), "remove dangling link");
        File.Delete(link); // Deleting a missing leaf is harmless.

        string tooLong = Path.Combine(root, new string('界', 100)); // 300 UTF-8 bytes in one component.
        Require(!File.Exists(tooLong), "long component exists");
        Expect(typeof(PathTooLongException), () => File.ReadAllText(tooLong), "read long component");
        Expect(typeof(PathTooLongException), () => File.WriteAllText(tooLong, "x"), "write long component");
        Expect(typeof(PathTooLongException), () => File.Delete(tooLong), "delete long component");

        UnixFileMode original = File.GetUnixFileMode(target);
        try
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Expect(typeof(UnauthorizedAccessException), () => File.WriteAllText(Path.Combine(target, "new"), "x"),
                "create without directory write permission");
            Expect(typeof(UnauthorizedAccessException), () => File.Delete(marker), "unlink without directory write permission");
        }
        finally
        {
            File.SetUnixFileMode(target, original);
        }
        Require(File.ReadAllText(marker) == "kept", "permission failure changed marker");
    }

    private static int Main()
    {
        try
        {
            string parent = OperatingSystem.IsAndroid() ? "." : Path.GetTempPath();
            string root = Path.Combine(parent, "wa-links-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try { Check(root); }
            finally { Directory.Delete(root, recursive: true); }
            string platform = OperatingSystem.IsAndroid() ? "android" :
                OperatingSystem.IsWindows() ? "windows-controls" : "unix-host";
            Console.WriteLine($"AndroidStorage PASS Symlink {platform} {IntPtr.Size * 8}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"AndroidStorage FAIL Symlink {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }
}
