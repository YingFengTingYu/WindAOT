using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;

[SupportedOSPlatform("windows")]
static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    static void Main()
    {
        string name = "WindAOT-Map-" + Guid.NewGuid().ToString("N");
        using (var first = MemoryMappedFile.CreateNew(name, 8192))
        using (var view = first.CreateViewAccessor(3, 1024))
        {
            Check(view.Capacity == 1024 && view.PointerOffset == 3, "view offset");
            view.Write(0, 123456789);
            byte[] data = Encoding.UTF8.GetBytes("map 演示");
            view.WriteArray(5, data, 0, data.Length);
            view.Flush();
            using var shared = MemoryMappedFile.OpenExisting(name);
            using var reader = shared.CreateViewStream();
            Check(reader.CanRead && reader.CanWrite && reader.Length >= 8192, "stream map");
            reader.Position = 8;
            var bytes = new byte[data.Length];
            reader.ReadExactly(bytes);
            Check(Encoding.UTF8.GetString(bytes) == "map 演示", "payload");
            reader.Position = 3;
            reader.WriteByte(66);
            reader.Flush();
            Check(view.ReadByte(0) == 66, "coherent views");
            using var readOnly = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            using var other = readOnly.CreateViewAccessor(0, 256, MemoryMappedFileAccess.Read);
            Check(other.ReadByte(3) == 66 && !other.CanWrite, "read only");
        }
        try { using var missing = MemoryMappedFile.OpenExisting(name); throw new Exception("leaked map"); }
        catch (FileNotFoundException) { }
        Console.WriteLine("Named mapping passed");

        string path = Path.Combine(Path.GetTempPath(), name + ".tmp");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.ReadWrite, 4096, FileOptions.DeleteOnClose);
        file.SetLength(4096);
        using (var map = MemoryMappedFile.CreateFromFile(file, null, 4096, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: true))
        using (var stream = map.CreateViewStream())
        {
            stream.WriteByte(0x5a);
            stream.Flush();
        }
        file.Position = 0;
        Check(file.ReadByte() == 0x5a, "file view");
        Console.WriteLine("File mapping passed");
    }
}
