using System.Reflection;
using System.Text;

var assembly = Assembly.GetEntryAssembly()!;
Console.WriteLine(assembly.GetManifestResourceNames()[0]);
using var stream = assembly.GetManifestResourceStream("test.txt")!;
using var lines = new StreamReader(stream);
Console.WriteLine(lines.ReadLine());
Console.WriteLine(lines.ReadLine());
string path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".tmp");
try
{
    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        output.Write([1,2,3,4,5,6]);
        output.Flush(true);
    }
    Console.WriteLine(File.Exists(path));
    Console.WriteLine(new FileInfo(path).Length);
    Console.WriteLine(File.ReadAllBytes(path)[3]);
    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
    Span<byte> data = stackalloc byte[3];
    Console.WriteLine(RandomAccess.Read(input.SafeFileHandle, data, 2));
    Console.WriteLine(data[2]);
    Stream reader = input;
    reader.Position = 0;
    using var memory = new MemoryStream();
    reader.CopyTo(memory);
    memory.Position = 0;
    using var binary = new BinaryReader(memory);
    Console.WriteLine(binary.ReadInt32());
    Console.WriteLine(binary.ReadByte());
    Console.WriteLine(binary.ReadBytes(9).Length);
    Console.WriteLine(memory.ToArray().Length);
    using Stream custom = new Custom([9, 8, 7, 6, 5]);
    custom.ReadExactly(data);
    Console.WriteLine(data[2]);
    Console.WriteLine(custom.ReadByte());
}
finally
{
    File.Delete(path);
}
Console.WriteLine(File.Exists(path));

try
{
    using (var created = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        created.WriteByte(19);
    using (var appended = new FileStream(path, FileMode.Append))
    {
        Console.WriteLine(!appended.CanRead && appended.CanWrite && appended.Position == 1);
        appended.WriteByte(23);
    }
    using (var opened = new FileStream(path, FileMode.Open))
        Console.WriteLine(opened.CanRead && opened.CanWrite && opened.ReadByte() + opened.ReadByte() == 42);
    try { using var invalid = new FileStream(path, FileMode.Truncate, FileAccess.Read); }
    catch (ArgumentException) { Console.WriteLine(new FileInfo(path).Length); }
    try { using var invalid = new FileStream(path, FileMode.Append, FileAccess.ReadWrite); }
    catch (ArgumentException) { Console.WriteLine("invalid append"); }
}
finally
{
    File.Delete(path);
}

try
{
    File.WriteAllText(path, "风😀\0\r\n");
    Console.WriteLine(Convert.ToHexString(File.ReadAllBytes(path)));
    Console.WriteLine(File.ReadAllText(path) == "风😀\0\r\n");
    File.WriteAllText(path, "a测试b".AsSpan(1, 2));
    Console.WriteLine(File.ReadAllText(path));
    byte[] bytes = [255, 0, 127, 1];
    File.WriteAllBytes(path, bytes);
    Console.WriteLine(Convert.ToHexString(File.ReadAllBytes(path)));
    File.WriteAllBytes(path, bytes.AsSpan(1, 2));
    Console.WriteLine(Convert.ToHexString(File.ReadAllBytes(path)));
    try { File.WriteAllBytes(path, (byte[])null!); }
    catch (ArgumentNullException) { Console.WriteLine(new FileInfo(path).Length); }
    File.WriteAllText(path, null);
    Console.WriteLine(new FileInfo(path).Length);
    try { File.WriteAllText(path, "\ud800"); }
    catch (EncoderFallbackException) { Console.WriteLine("invalid UTF-16"); }
    Console.WriteLine(new FileInfo(path).Length);
    try { File.WriteAllBytes(null!, bytes); }
    catch (ArgumentNullException) { Console.WriteLine("null write path"); }
    try { File.WriteAllText("", "bad"); }
    catch (ArgumentException) { Console.WriteLine("empty path"); }
    try { File.WriteAllBytes(Path.Combine(path + ".missing", "a"), bytes); }
    catch (DirectoryNotFoundException) { Console.WriteLine("missing directory"); }
}
finally
{
    File.Delete(path);
}

Console.WriteLine(Path.GetRelativePath("a/b/..", "A/"));
Console.WriteLine(Path.GetRelativePath("资源/旧", "资源/新/./纹理.png"));
Console.WriteLine(Path.GetRelativePath("C:/Data/abc", @"c:\DATA\abcd\"));
Console.WriteLine(Path.GetRelativePath("C:/Data/test/", "C:/Data/"));
Console.WriteLine(Path.GetRelativePath("C:/Data", "D:/other/file"));
Console.WriteLine(Path.GetRelativePath(@"\\host\share\a", @"\\HOST\share\b"));
Console.WriteLine(Path.GetRelativePath(@"\\host\share\a", @"\\host\other\b"));
Console.WriteLine(Path.GetRelativePath(@"\\?\C:\a", @"\\?\D:\b"));
try { Console.WriteLine(Path.GetRelativePath(null!, ".")); }
catch (ArgumentNullException) { Console.WriteLine("null path"); }
try { Console.WriteLine(Path.GetRelativePath(".", "bad\0path")); }
catch (ArgumentException) { Console.WriteLine("invalid path"); }
FileSearchChecks.Run();
TemporaryChecks.Run();
ReaderChecks.Run();

sealed class Custom(byte[] data) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => data.Length;
    public override long Position { get; set; }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position == Length) return 0;
        buffer[offset] = data[Position++];
        return 1;
    }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() { }
    protected override void Dispose(bool disposing) { Console.WriteLine(disposing); base.Dispose(disposing); }
}
