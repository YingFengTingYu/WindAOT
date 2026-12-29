static void Check(bool value, string operation)
{
    if (!value) throw new InvalidOperationException(operation);
}

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException(typeof(T).Name);
}

string root = Path.GetFullPath("links-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    const string name = "数据-Ω.txt";
    const string payload = "café 🍵";
    string source = Path.Combine(root, name);
    string hard = Path.Combine(root, "hard");
    string first = Path.Combine(root, "first");
    string second = Path.Combine(root, "second");
    File.WriteAllText(source, payload);
    var linked = File.CreateHardLink(hard, source);
    Check(linked.Exists && linked.LinkTarget == null && File.ReadAllText(hard) == payload, "hard link");
    File.WriteAllText(hard, "shared");
    Check(File.ReadAllText(source) == "shared", "shared content");
    File.Delete(hard);
    Check(File.Exists(source), "delete hard link");
    Console.WriteLine("hard link ok");

    var entry = File.CreateSymbolicLink(first, name);
    var chain = File.CreateSymbolicLink(second, "first");
    Check(entry.LinkTarget == name && chain.LinkTarget == "first", "relative link text");
    Check(File.ResolveLinkTarget(second, false)?.FullName == first, "immediate target");
    Check(chain.ResolveLinkTarget(true)?.FullName == source, "final target");
    Check(File.ReadAllText(second) == "shared" && File.ResolveLinkTarget(source, false) == null, "read through chain");
    Console.WriteLine("relative file chain ok");

    string directory = Path.Combine(root, "目录");
    string alias = Path.Combine(root, "alias");
    Directory.CreateDirectory(directory);
    var folder = Directory.CreateSymbolicLink(alias, directory);
    Check(folder.LinkTarget == directory && Directory.ResolveLinkTarget(alias, true)?.FullName == directory, "directory target");
    File.WriteAllText(Path.Combine(alias, name), payload);
    Check(File.ReadAllText(Path.Combine(directory, name)) == payload, "directory write");
    Directory.Delete(alias);
    Check(Directory.Exists(directory) && !Directory.Exists(alias), "delete directory link");
    Console.WriteLine("directory link ok");

    Expect<IOException>(() => File.CreateSymbolicLink(first, "other"));
    Expect<DirectoryNotFoundException>(() => File.CreateSymbolicLink(Path.Combine(root, "absent", name), name));
    Check(new FileInfo(first).LinkTarget == name, "unmodified link");
    string missing = Path.Combine(root, "dangling");
    string target = new string('x', 144) + "/" + new string('y', 120) + "/" + name;
    var dangling = File.CreateSymbolicLink(missing, target);
    dangling.Refresh();
    Check(dangling.LinkTarget == target && dangling.ResolveLinkTarget(true)?.FullName == Path.Combine(root, target), "dangling target");
    Console.WriteLine("errors and long dangling target ok");
}
finally
{
    Directory.Delete(root, recursive: true);
}
Check(!Directory.Exists(root), "cleanup");
