using System.IO.MemoryMappedFiles;
string path = Path.Combine(Path.GetTempPath(), "windaot-mmap-mode-" + Guid.NewGuid().ToString("N"));
try {
    using (var map = MemoryMappedFile.CreateFromFile(path, FileMode.CreateNew, null, 4096))
    using (var acc = map.CreateViewAccessor()) { acc.Write(0, (byte)91); acc.Flush(); }
    Console.WriteLine("create-new:" + new FileInfo(path).Length + "/" + File.ReadAllBytes(path)[0]);
    try { MemoryMappedFile.CreateFromFile(path, FileMode.CreateNew, null, 8192).Dispose(); Console.WriteLine("exists:unexpected"); }
    catch (IOException) { Console.WriteLine("exists:" + new FileInfo(path).Length + "/" + File.ReadAllBytes(path)[0]); }
    using (MemoryMappedFile.CreateFromFile(path, FileMode.Create, null, 1024)) {}
    Console.WriteLine("create-truncate:" + new FileInfo(path).Length + "/" + File.ReadAllBytes(path)[0]);
    using (var map = MemoryMappedFile.CreateFromFile(path, FileMode.OpenOrCreate, null, 1024))
    using (var acc = map.CreateViewAccessor()) { acc.Write(0, (byte)19); acc.Flush(); }
    using (MemoryMappedFile.CreateFromFile(path, FileMode.OpenOrCreate, null, 0)) {}
    Console.WriteLine("open-or-create:" + new FileInfo(path).Length + "/" + File.ReadAllBytes(path)[0]);
    File.Delete(path);
    try { MemoryMappedFile.CreateFromFile(path, FileMode.CreateNew).Dispose(); Console.WriteLine("empty:unexpected"); }
    catch (ArgumentException e) { Console.WriteLine("empty:" + (e.ParamName ?? "<null>") + "/" + File.Exists(path)); }
    try { MemoryMappedFile.CreateFromFile(path, FileMode.Create, null, 1024, MemoryMappedFileAccess.Read).Dispose(); Console.WriteLine("readonly:unexpected"); }
    catch (ArgumentException e) { Console.WriteLine("readonly:" + e.ParamName + "/" + File.Exists(path) + "/" + e.Message); }
} finally { if (File.Exists(path)) File.Delete(path); }
