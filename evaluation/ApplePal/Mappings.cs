using System.IO.MemoryMappedFiles;

internal static partial class Program
{
    private static void CheckMappingLimit(Action create, string parameter)
    {
        try
        {
            create();
            throw new InvalidOperationException("oversized mapping accepted for " + parameter);
        }
        catch (ArgumentOutOfRangeException error)
        {
            Check(error.ParamName == parameter, "mapping limit parameter " + parameter);
        }
    }

    private static void Mappings()
    {
        // Cross the second page boundary so mmap needs a nonzero file offset.
        int page = Environment.SystemPageSize;
        Check(page > 16, "mapping page size");
        long boundary = 2L * page;
        string path = Path.Combine(Path.GetTempPath(), $"wind-map-{Guid.NewGuid():N}");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.ReadWrite, 4096, FileOptions.DeleteOnClose);
        file.SetLength(3L * page);
        byte[] guard = [71, 72, 73, 74];
        byte[] data = [11, 22, 33, 44];
        file.Position = page - 1;
        file.Write(guard);
        file.Flush();
        using (var map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: true))
        {
            if (IntPtr.Size == 4)
            {
                // Check the public size guards before any backing store or view is allocated.
                const long tooLarge = 1L << 32;
                CheckMappingLimit(() =>
                    MemoryMappedFile.CreateNew(null, tooLarge, MemoryMappedFileAccess.Read).Dispose(), "capacity");
                CheckMappingLimit(() => map.CreateViewAccessor(0, tooLarge).Dispose(), "size");
                CheckMappingLimit(() => map.CreateViewStream(0, tooLarge).Dispose(), "size");
            }
            using var writer = map.CreateViewAccessor(boundary - 3, 12);
            using var reader = map.CreateViewStream(boundary - 1, 4, MemoryMappedFileAccess.Read);
            Check(writer.PointerOffset == page - 3 && writer.Capacity == 12 &&
                reader.PointerOffset == page - 1 && reader.Length == 4 && !reader.CanWrite, "mapping offset and extent");
            writer.WriteArray(2, data, 0, data.Length);
            writer.Flush();
            using (var copy = map.CreateViewAccessor(boundary - 1, 4, MemoryMappedFileAccess.CopyOnWrite))
            {
                Check(copy.PointerOffset == page - 1 && copy.ReadByte(0) == 11 && copy.ReadByte(3) == 44,
                    "private mapping offset");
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
        byte[] actual = new byte[data.Length];
        file.Position = page - 1;
        file.ReadExactly(actual);
        Check(actual.AsSpan().SequenceEqual(guard), "mapping aliased the preceding page");
        file.Position = boundary - 1;
        file.ReadExactly(actual);
        Check(actual.AsSpan().SequenceEqual(data), "mapping flush and leaveOpen");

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
