using System.IO.MemoryMappedFiles;

// Cross-compile this same IL on Windows and Unix. A nonzero view offset
// exercises both the platform mapping and the generic base-class accessors.
if (Type.GetType("System.IO.MemoryMappedFiles.MemoryMappedFile, System.IO.MemoryMappedFiles") != typeof(MemoryMappedFile)
    || Type.GetType("System.IO.MemoryMappedFiles.MemoryMappedViewAccessor, System.IO.MemoryMappedFiles") != typeof(MemoryMappedViewAccessor)
    || Type.GetType("System.IO.UnmanagedMemoryAccessor") != typeof(UnmanagedMemoryAccessor))
    throw new Exception("Mapped type identity mismatch");

string path = Path.GetRandomFileName();
using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
    FileShare.ReadWrite, 4096, FileOptions.DeleteOnClose);
file.SetLength(4096);
using (var map = MemoryMappedFile.CreateFromFile(file, null, 4096,
    MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true))
{
    using var writer = map.CreateViewAccessor(3, 128);
    using var reader = map.CreateViewAccessor(0, 256, MemoryMappedFileAccess.Read);
    int[] values = [11, 22, 33, 44];
    writer.WriteArray(1, values, 0, values.Length);
    writer.Flush();
    UnmanagedMemoryAccessor accessor = reader;
    int[] copy = new int[values.Length];
    if (accessor.ReadArray(4, copy, 0, copy.Length) != values.Length)
        throw new Exception("Incomplete mapped read");
    for (int i = 0; i < copy.Length; i++)
        if (copy[i] != values[i] || accessor.ReadInt32(4 + i * sizeof(int)) != values[i])
            throw new Exception("Incoherent mapped views");
    writer.Write(32, (byte)0x5a);
    writer.Flush();
}
file.Position = 35;
if (file.ReadByte() != 0x5a)
    throw new Exception("Mapped byte was not persisted");
Console.WriteLine("Mapped file passed");
