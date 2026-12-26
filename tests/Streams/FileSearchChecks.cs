static class FileSearchChecks
{
    internal static void Run()
    {
        string root = "./风-" + Guid.NewGuid().ToString("N") + "/";
        string subdirectory = Path.Combine(root, "图像");
        string nested = Path.Combine(subdirectory, "子目录");
        var info = Directory.CreateDirectory(nested);
        string image = Path.Combine(root, "a.PNG");
        string longExtension = Path.Combine(root, "a.png2");
        string other = Path.Combine(subdirectory, "无扩展名");
        string deepImage = Path.Combine(nested, "云😀.png");
        try
        {
            Console.WriteLine(info.Exists && info.Name == "子目录");
            Console.WriteLine(Directory.Exists(root) && !File.Exists(root));
            File.WriteAllText(image, "first");
            File.WriteAllText(longExtension, "");
            File.WriteAllText(other, "");
            Console.WriteLine(File.Exists(image) && !File.Exists(image + "\0bad"));
            var files = Directory.EnumerateFiles(root, "*.png", SearchOption.AllDirectories);
            using (var iterator = files.GetEnumerator()) Console.WriteLine(iterator.MoveNext());
            File.WriteAllText(deepImage, "云");
            foreach (string file in files)
            {
                Console.WriteLine(file.StartsWith(root, StringComparison.Ordinal));
                Console.WriteLine(Path.GetRelativePath(root, file));
            }
            Console.WriteLine(Directory.GetFiles(root).Length);
            Console.WriteLine(Directory.GetFiles(root, "*.png", SearchOption.TopDirectoryOnly).Length);
            Console.WriteLine(Directory.GetFiles(root, "图像/*.png", SearchOption.AllDirectories).Length);
            Console.WriteLine(Directory.GetFiles(root, "*.*", SearchOption.AllDirectories).Length);
            Console.WriteLine(Directory.GetFiles(root, "a?.png").Length);
            Console.WriteLine(Directory.GetFiles(root, "missing.*").Length);
            foreach (string file in Directory.EnumerateFiles(subdirectory)) Console.WriteLine(Path.GetFileName(file));
            foreach (var file in info.EnumerateFiles("*.PNG")) Console.WriteLine(file.Name);
            Console.WriteLine(new DirectoryInfo(root).GetFiles("*.PNG", SearchOption.AllDirectories).Length);

            try { _ = Directory.EnumerateFiles(root, "*.png", (SearchOption)2); }
            catch (ArgumentOutOfRangeException) { Console.WriteLine("bad option"); }
            try { _ = Directory.EnumerateFiles(root, null!); }
            catch (ArgumentNullException) { Console.WriteLine("null pattern"); }
            try { _ = Directory.EnumerateFiles(root, "C:*.png"); }
            catch (ArgumentException) { Console.WriteLine("rooted pattern"); }
            try { _ = Directory.EnumerateFiles(Path.Combine(root, "missing")); }
            catch (DirectoryNotFoundException) { Console.WriteLine("missing root"); }
            try { File.Delete(image + "\0bad"); }
            catch (ArgumentException) { Console.WriteLine(File.Exists(image)); }
            LongPaths(root);
        }
        finally
        {
            File.Delete(image);
            File.Delete(longExtension);
            File.Delete(other);
            File.Delete(deepImage);
            info.Delete();
            Directory.Delete(subdirectory);
            Directory.Delete(root);
        }
        Console.WriteLine(Directory.Exists(root));
    }

    private static void LongPaths(string root)
    {
        string first = Path.Combine(root, new string('a', 120));
        string second = Path.Combine(first, new string('b', 120));
        string file = Path.Combine(second, "长路径.txt");
        Directory.CreateDirectory(second);
        try
        {
            File.WriteAllText(file, "你好");
            Console.WriteLine(Directory.Exists(second) && File.Exists(file));
            Console.WriteLine(new FileInfo(file).Length);
            Console.WriteLine(Directory.GetFiles(second, "*.txt")[0] == file);
            Console.WriteLine(File.ReadAllText(file));
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(second);
            Directory.Delete(first);
        }
    }
}
