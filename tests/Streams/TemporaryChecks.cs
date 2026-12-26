static class TemporaryChecks
{
    internal static void Run()
    {
        string temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        string name = Path.GetRandomFileName();
        Console.WriteLine(name.Length == 12 && name[8] == '.' && Path.GetFileName(name) == name);

        string file = Path.GetTempFileName();
        try
        {
            Console.WriteLine(Path.GetDirectoryName(file) == temp && Path.GetExtension(file) == ".tmp");
            Console.WriteLine(new FileInfo(file).Length);
            File.WriteAllText(file, "新");
            Console.WriteLine(File.ReadAllText(file));
            try { Directory.Delete(file, true); }
            catch (IOException) { Console.WriteLine(File.Exists(file)); }
        }
        finally { File.Delete(file); }

        const string prefix = "风😀-";
        var root = Directory.CreateTempSubdirectory(prefix);
        var sibling = Directory.CreateTempSubdirectory();
        try
        {
            Console.WriteLine(root.Exists && root.Name.StartsWith(prefix, StringComparison.Ordinal));
            Console.WriteLine(Path.GetDirectoryName(root.FullName) == temp && Path.GetDirectoryName(sibling.FullName) == temp);
            Console.WriteLine(root.FullName != sibling.FullName && sibling.Name.Length == 12);
            string branch = Path.Combine(root.FullName, "分支");
            string deep = Path.Combine(branch, new string('x', 120), new string('y', 120));
            Directory.CreateDirectory(deep);
            File.WriteAllText(Path.Combine(deep, "data.txt"), "abc");
            File.WriteAllText(Path.Combine(root.FullName, "keep"), "sibling");
            try { root.Delete(false); }
            catch (IOException) { Console.WriteLine("nonempty"); }
            Directory.Delete(branch + "\\", true);
            Console.WriteLine(!Directory.Exists(branch) && File.Exists(Path.Combine(root.FullName, "keep")));
            try { Directory.Delete(branch, true); }
            catch (DirectoryNotFoundException) { Console.WriteLine("already gone"); }
            Directory.CreateDirectory(Path.Combine(root.FullName, "empty"));
        }
        finally
        {
            root.Delete(true);
            Console.WriteLine(!Directory.Exists(root.FullName) && sibling.Exists);
            Directory.Delete(sibling.FullName, false);
        }
        try { Directory.CreateTempSubdirectory("bad/prefix"); }
        catch (ArgumentException) { Console.WriteLine("invalid prefix"); }
        try { Directory.CreateTempSubdirectory(@"bad\prefix"); }
        catch (ArgumentException) { Console.WriteLine("invalid prefix"); }
        try { Directory.Delete(null!, true); }
        catch (ArgumentNullException) { Console.WriteLine("null directory"); }
        try { Directory.Delete("bad\0path", true); }
        catch (ArgumentException) { Console.WriteLine("invalid directory"); }
    }
}
