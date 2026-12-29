static void Check(bool condition, string detail)
{
    if (!condition) throw new InvalidOperationException(detail);
}

static void Throws<T>(Action action, string? parameter = null) where T : Exception
{
    try { action(); }
    catch (Exception ex) when (ex.GetType() == typeof(T))
    {
        if (parameter != null)
            Check(ex is ArgumentException arg && arg.ParamName == parameter, "parameter " + parameter);
        return;
    }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

static void Files(string directory)
{
    Directory.CreateDirectory(directory);
    string file = Path.Combine(directory, "数据 文件.txt");
    string alias = Path.Combine(directory, "硬链接 Ω.txt");
    string missing = Path.Combine(directory, "不存在");
    Check(Directory.Exists(directory) && Directory.Exists(directory + Path.DirectorySeparatorChar), "directory");
    Check(!File.Exists(directory) && !Directory.Exists(missing) && !File.Exists(missing), "missing");
    File.WriteAllText(file, "内容");
    Check(File.Exists(file) && !Directory.Exists(file) && File.ReadAllText(file) == "内容", "text");

    var link = File.CreateHardLink(alias, file);
    Check(link.Exists && link.FullName == alias, "hard link");
    File.AppendAllText(alias, "+");
    Check(File.ReadAllText(file) == "内容+", "shared content");
    Throws<IOException>(() => File.CreateHardLink(alias, file));
    Throws<FileNotFoundException>(() => File.CreateHardLink(missing, missing + ".target"));
    File.Delete(file);
    Check(!File.Exists(file) && File.ReadAllText(alias) == "内容+", "unlink");

    byte[] data = [0, 42, 193, 255];
    File.WriteAllBytes(file, data);
    Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(data), "bytes");
    // Address-taken calls must agree with direct calls on long paths.
    Func<string, bool> exists = Directory.Exists;
    Func<string, byte[]> read = File.ReadAllBytes;
    Action<string> delete = File.Delete;
    Check(exists(directory) && !exists(file) && read(file).AsSpan().SequenceEqual(data), "delegates");
    delete(file);
    File.Delete(alias);
    Check(!File.Exists(file) && !File.Exists(alias), "delete");
}

string original = Environment.CurrentDirectory;
string root = Directory.CreateTempSubdirectory("wind-paths-").FullName;
try
{
    string shortPath = Path.Combine(root, "中文 路径 Ω");
    Files(shortPath);
    Console.WriteLine("text bytes links delete");

    Directory.SetCurrentDirectory(shortPath);
    Check(Directory.GetCurrentDirectory() == shortPath && Environment.CurrentDirectory == shortPath, "cwd");
    File.WriteAllText("文件.txt", "x");
    Check(Directory.Exists(".") && !Directory.Exists("文件.txt") && File.Exists("文件.txt"), "relative");
    Throws<IOException>(() => Directory.SetCurrentDirectory("文件.txt"));
    Throws<IOException>(() => Environment.CurrentDirectory = "文件.txt");
    Throws<DirectoryNotFoundException>(() => Directory.SetCurrentDirectory("找不到"));
    Throws<DirectoryNotFoundException>(() => Environment.CurrentDirectory = "找不到");
    Environment.CurrentDirectory = "..";
    Check(Directory.GetCurrentDirectory() == root && Environment.CurrentDirectory == root, "parent");
    Check(!Directory.Exists(null) && !Directory.Exists("") && !Directory.Exists(shortPath + "\0bad"), "invalid");
    Throws<ArgumentNullException>(() => Directory.SetCurrentDirectory(null!), "path");
    Throws<ArgumentException>(() => Directory.SetCurrentDirectory(""), "path");
    Throws<ArgumentException>(() => Directory.SetCurrentDirectory(shortPath + "\0bad"), "path");
    Throws<ArgumentNullException>(() => Environment.CurrentDirectory = null!, "value");
    Throws<ArgumentException>(() => Environment.CurrentDirectory = "", "value");
    Throws<ArgumentNullException>(() => File.CreateHardLink(null!, shortPath), "path");
    Throws<ArgumentException>(() => File.CreateHardLink("unused", ""), "pathToTarget");
    Console.WriteLine("current directory errors");

    string longPath = shortPath;
    string part = "子目录 " + new string('路', 75);
    for (int i = 0; i < 4; i++) longPath = Path.Combine(longPath, part);
    Check(longPath.Length > 260, "long path");
    Files(longPath);
    Console.WriteLine("long paths");
}
finally
{
    Environment.CurrentDirectory = original;
    Directory.Delete(root, recursive: true);
}
