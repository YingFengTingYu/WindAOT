using System.IO.MemoryMappedFiles;

internal static partial class Program
{
    private static void Mappings()
    {
        // Cross a real page boundary, including devices with 16 KiB pages.
        int page = Environment.SystemPageSize;
        Check(page > 16, "mapping page size");
        string path = Path.Combine(Path.GetTempPath(), $"wind-map-{Guid.NewGuid():N}");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.ReadWrite, 4096, FileOptions.DeleteOnClose);
        file.SetLength(2 * page);
        using (var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: true))
        {
            using var writer = map.CreateViewAccessor(page - 3, 12);
            using var reader = map.CreateViewStream(page - 1, 4, MemoryMappedFileAccess.Read);
            Check(writer.PointerOffset == page - 3 && writer.Capacity == 12 && reader.Length == 4 &&
                !reader.CanWrite, "mapping offset and extent");
            byte[] data = [11, 22, 33, 44];
            writer.WriteArray(2, data, 0, data.Length);
            writer.Flush();
            using (var copy = map.CreateViewAccessor(page - 1, 4, MemoryMappedFileAccess.CopyOnWrite))
            {
                copy.Write(0, (byte)55);
                copy.Flush();
                Check(copy.ReadByte(0) == 55 && writer.ReadByte(2) == 11, "private mapping");
            }

            map.Dispose();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            foreach (byte value in data) Check(reader.ReadByte() == value, "view after map disposal");
            Check(reader.ReadByte() == -1, "mapping end");
        }
        file.Position = page - 1;
        Check(file.ReadByte() == 11 && file.ReadByte() == 22, "mapping flush and leaveOpen");

        using var anonymous = MemoryMappedFile.CreateNew(null, page);
        using var first = anonymous.CreateViewAccessor();
        using var second = anonymous.CreateViewStream();
        Check(first.ReadByte(0) == 0, "anonymous zero fill");
        first.Write(0, (byte)73);
        Check(second.ReadByte() == 73, "shared anonymous views");
#pragma warning disable CA1416 // Unix rejects named maps, including in installed applications.
        Unsupported(() => MemoryMappedFile.OpenExisting("wind-probe").Dispose(), "named mapping");
#pragma warning restore CA1416
        Console.WriteLine("PASS memory maps shared private anonymous lifetime");
    }
}
