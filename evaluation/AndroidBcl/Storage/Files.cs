internal static partial class Program
{
    private const string Case = "Files";

    private static void Run(string directory, long offset)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "数据.bin");
        string moved = Path.Combine(directory, "renamed.bin");
        try
        {
            string full = Path.GetFullPath(path);
            Require(Path.GetFullPath(Path.Combine(directory, ".", "sub", "..", "数据.bin")) == full,
                "path normalization");
            using (var file = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.Read,
                BufferSize = 1, Options = FileOptions.RandomAccess, PreallocationSize = 4096
            }))
            {
                Require(file.Length == 0, "preallocation grew the file");
                file.SetLength(offset + 32);
                file.Position = 7;
                file.WriteByte(0x55);
                RandomAccess.Write(file.SafeFileHandle, new byte[] { 0xab, 0xcd }, offset + 7);
                Require(file.Position == 8 && RandomAccess.GetLength(file.SafeFileHandle) == offset + 32,
                    "position or length changed");
                byte[] bytes = new byte[2];
                Require(RandomAccess.Read(file.SafeFileHandle, bytes, offset + 7) == 2
                    && bytes[0] == 0xab && bytes[1] == 0xcd, "positioned I/O");
                Require(file.Seek(-25, SeekOrigin.End) == offset + 7 && file.ReadByte() == 0xab, "seek from end");
                file.Position = 7;
                Require(file.ReadByte() == 0x55, "first marker");
                if (offset > uint.MaxValue)
                {
                    file.Position = 65543;
                    Require(file.ReadByte() == 0, "offset truncated to 32 bits");
                }
            }
            File.Move(path, moved);
            Require(!File.Exists(path) && new FileInfo(moved).Length == offset + 32, "rename and stat");
            Require(Directory.GetFiles(directory, "*.bin").Length == 1, "directory enumeration");
            using var reopened = File.OpenRead(moved);
            reopened.Position = offset + 7;
            Require(reopened.ReadByte() == 0xab, "reopen and read");
        }
        finally
        {
            File.Delete(path);
            File.Delete(moved);
            Directory.Delete(directory);
        }
    }
}
