using System.IO.MemoryMappedFiles;

static class Program
{
    // The Windows-only annotation is exactly the behavior under test on Unix.
#pragma warning disable CA1416
    static void Reject(int overload, string? name, MemoryMappedFileRights rights,
        HandleInheritability inherit, string expected)
    {
        try
        {
            using var map = overload switch
            {
                1 => MemoryMappedFile.OpenExisting(name!),
                2 => MemoryMappedFile.OpenExisting(name!, rights),
                _ => MemoryMappedFile.OpenExisting(name!, rights, inherit)
            };
        }
        catch (Exception ex)
        {
            string actual = ex.GetType().Name;
            if (ex is ArgumentException arg) actual += ":" + arg.ParamName;
            if (actual != expected) throw;
            Console.WriteLine(actual);
            if (ex is PlatformNotSupportedException) Console.WriteLine(ex.Message);
            return;
        }
        throw new Exception("A named map opened on Unix.");
    }
#pragma warning restore CA1416

    static void Main()
    {
#pragma warning disable CA1418 // WindAOT also supplies the visionOS platform identifier.
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() &&
            !OperatingSystem.IsMacCatalyst() && !OperatingSystem.IsTvOS() && !OperatingSystem.IsWatchOS() &&
            !OperatingSystem.IsOSPlatform("visionos")) return;
#pragma warning restore CA1418
        const string unsupported = "PlatformNotSupportedException";
        const string invalidRights = "ArgumentOutOfRangeException:desiredAccessRights";
        const string invalidInherit = "ArgumentOutOfRangeException:inheritability";
        const string map = "WindAOT mapping";
        Reject(1, null, 0, 0, "ArgumentNullException:mapName");
        Reject(1, "", 0, 0, "ArgumentException:mapName");
        Reject(1, map, 0, 0, unsupported);
        Reject(2, null, (MemoryMappedFileRights)(-1), 0, "ArgumentNullException:mapName");
        Reject(2, map, (MemoryMappedFileRights)0x10, 0, invalidRights);
        Reject(2, map, MemoryMappedFileRights.Read, 0, unsupported);
        Reject(3, "", (MemoryMappedFileRights)(-1), (HandleInheritability)2, "ArgumentException:mapName");
        Reject(3, map, (MemoryMappedFileRights)(-1), (HandleInheritability)2, invalidInherit);
        Reject(3, map, 0, (HandleInheritability)(-1), invalidInherit);
        Reject(3, map, (MemoryMappedFileRights)(-1), 0, invalidRights);
        Reject(3, map, 0, 0, unsupported);
        Reject(3, " ", MemoryMappedFileRights.FullControl, HandleInheritability.Inheritable, unsupported);

        // The file-backed path on the same platform must still map and write.
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.ReadWrite, 4096, FileOptions.DeleteOnClose);
        file.SetLength(4096);
        using var mapped = MemoryMappedFile.CreateFromFile(file, null, 4096,
            MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: true);
        using var view = mapped.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.ReadWrite);
        view.Write(4, 1234567);
        view.Flush();
        if (view.ReadInt32(4) != 1234567) throw new Exception("File-backed view mismatch.");
        using (var stream = mapped.CreateViewStream(3, 64))
        {
            if (stream.Length != 64 || !stream.CanRead || !stream.CanWrite)
                throw new Exception("Offset view shape.");
            stream.Position = 8;
            stream.WriteByte(79);
            stream.Flush();
            if (view.ReadByte(11) != 79) throw new Exception("Incoherent views.");
        }
        using (var reader = mapped.CreateViewStream(11, 1, MemoryMappedFileAccess.Read))
        {
            if (reader.CanWrite || reader.ReadByte() != 79 || reader.ReadByte() != -1)
                throw new Exception("Read-only stream mismatch.");
        }
        using var whole = mapped.CreateViewStream();
        mapped.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        whole.Position = 11;
        if (whole.ReadByte() != 79) throw new Exception("View lost its independent lifetime.");
        Console.WriteLine("File mapping passed");
    }
}
