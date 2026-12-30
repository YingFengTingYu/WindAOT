// Exercise ILP32 Linux file/time ABI, where pointer width is independent of
// native large-file and time64 support. The file is sparse and removed even
// on failure; do not fill several gigabytes of storage.
string path = Path.Combine(Path.GetTempPath(), "wind-time64-" + Guid.NewGuid().ToString("N"));
const long offset = (1L << 32) + 17;
try
{
    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
    {
        file.Position = offset;
        file.WriteByte(0x6d);
        file.Flush();
        if (file.Length != offset + 1) return 11;
        file.Position = offset;
        if (file.ReadByte() != 0x6d) return 12;
    }
    if (new FileInfo(path).Length != offset + 1) return 13;
    var expected = new DateTime(2042, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(path, expected);
    var actual = File.GetLastWriteTimeUtc(path);
    if (actual != expected) return 14;
    Console.WriteLine("large-file-and-time64: pass");
    return 0;
}
finally
{
    File.Delete(path);
}
