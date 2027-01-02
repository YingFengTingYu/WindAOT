using System.IO.MemoryMappedFiles;

internal static partial class Program
{
    private const string Case = "Mapping";

    private static void Run(string path, long offset)
    {
        const long integer = -0x102030405060708L;
        const ulong unsigned = 0xfedcba9876543210UL;
        bool created = false;
        try
        {
            using (var map = MemoryMappedFile.CreateFromFile(path, FileMode.CreateNew, null, offset + 128))
            {
                created = true;
                using var writer = map.CreateViewAccessor(offset + 3, 64);
                using var reader = map.CreateViewAccessor(offset, 128, MemoryMappedFileAccess.Read);
                Require(writer.Capacity == 64 && writer.PointerOffset == 3, "view geometry");
                map.Dispose(); // The descriptor owner need not outlive its views.
                writer.Write(0, integer);
                writer.Write(8, unsigned);
                writer.Write(16, -17.25);
                writer.Write(24, 0.125f);
                writer.Write(28, (short)-123);
                writer.Write(30, true);
                writer.Write(31, (byte)0x80);
                Require(reader.ReadInt64(3) == integer && reader.ReadUInt64(11) == unsigned, "64-bit values");
                Require(reader.ReadDouble(19) == -17.25 && reader.ReadSingle(27) == 0.125f, "floating point");
                Require(reader.ReadInt16(31) == -123 && reader.ReadByte(33) == 1 && reader.ReadBoolean(34),
                    "sign extension and booleans");
                try
                {
                    writer.Write(57, integer);
                    throw new InvalidOperationException("write crossed view boundary");
                }
                catch (ArgumentException error) when (error.ParamName == "position") { }
                writer.Flush();
            }
            if (offset > uint.MaxValue)
            {
                // Opening an already large file also needs O_LARGEFILE on ILP32.
                using var reopened = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0,
                    MemoryMappedFileAccess.Read);
                using var tail = reopened.CreateViewAccessor(offset + 3, 8, MemoryMappedFileAccess.Read);
                Require(tail.ReadInt64(0) == integer, "reopen large map");
            }
            using var file = File.OpenRead(path);
            Require(file.Length == offset + 128, "mapping capacity");
            file.Position = offset + 3;
            byte[] bytes = new byte[8];
            file.ReadExactly(bytes);
            Require(BitConverter.ToInt64(bytes, 0) == integer, "persisted value");
            if (offset > uint.MaxValue)
            {
                file.Position = 65539;
                Require(file.ReadByte() == 0, "offset truncated to 32 bits");
            }
        }
        finally
        {
            if (created) File.Delete(path);
        }
    }
}
