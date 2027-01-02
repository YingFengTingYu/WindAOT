using System;
using System.IO;
using System.IO.MemoryMappedFiles;
#if PACKAGED
using System.Runtime.InteropServices;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;
#endif

internal static unsafe class Program
{
#if PACKAGED
    [WinRTMethod("Windows.Storage.IApplicationDataStatics", "get_Current")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_current", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Current(nint factory, nint* data);

    [WinRTMethod("Windows.Storage.IApplicationData", "get_LocalFolder")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_folder", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Folder(nint data, nint* folder);

    [WinRTMethod("Windows.Storage.IStorageItem", "get_Path")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_path", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ItemPath(nint folder, nint* path);

    private static string LocalPath()
    {
        nint factory = GetFactory("Windows.Storage.ApplicationData"), data = 0, folder = 0, path = 0;
        try
        {
            Check(Current(factory, &data));
            Check(Folder(data, &folder));
            Check(ItemPath(folder, &path));
            return ReadString(path);
        }
        finally
        {
            DeleteString(path);
            Release(folder);
            Release(data);
            Release(factory);
        }
    }
#endif

#if !PHONE
    private static bool Rejected(string file, FileMode mode, long capacity, MemoryMappedFileAccess access,
                                 string? parameter)
    {
        try
        {
            using var map = MemoryMappedFile.CreateFromFile(file, mode, null, capacity, access);
            return false;
        }
        catch (ArgumentException ex)
        {
            return ex.GetType() == typeof(ArgumentException) && ex.ParamName == parameter;
        }
    }

    private static int CreationModes(string file)
    {
        const MemoryMappedFileAccess rw = MemoryMappedFileAccess.ReadWrite;
        const MemoryMappedFileAccess read = MemoryMappedFileAccess.Read;
        if (!Rejected(file, FileMode.CreateNew, 4096, read, "access") || File.Exists(file)) return 10;
        if (!Rejected(file, FileMode.Create, 4096, read, "access") || File.Exists(file)) return 11;
        if (!Rejected(file, FileMode.CreateNew, 0, rw, null) || File.Exists(file)) return 12;
        if (!Rejected(file, FileMode.Create, 0, rw, null) || File.Exists(file)) return 13;
        using (var map = MemoryMappedFile.CreateFromFile(file, FileMode.CreateNew, null, 4096))
        using (var view = map.CreateViewAccessor())
        {
            view.Write(0, (byte)91);
            view.Write(4095, (byte)73);
            view.Flush();
        }
        try
        {
            using var duplicate = MemoryMappedFile.CreateFromFile(file, FileMode.CreateNew, null, 8192);
            return 14;
        }
        catch (IOException) { }
        if (!Rejected(file, FileMode.Truncate, 0, rw, "mode")) return 15;
        if (!Rejected(file, FileMode.Truncate, 4096, rw, "mode")) return 16;
        if (!Rejected(file, FileMode.Append, 4096, rw, "mode")) return 17;
        if (!Rejected(file, FileMode.Create, 1024, read, "access")) return 18;
        byte[] bytes = File.ReadAllBytes(file);
        if (bytes.Length != 4096 || bytes[0] != 91 || bytes[4095] != 73) return 19;

        using (var map = MemoryMappedFile.CreateFromFile(file, FileMode.Create, null, 1024))
        using (var view = map.CreateViewAccessor())
        {
            if (view.ReadByte(0) != 0) return 20;
            view.Write(0, (byte)19);
            view.Flush();
        }
        using (MemoryMappedFile.CreateFromFile(file, FileMode.OpenOrCreate, null, 0)) { }
        bytes = File.ReadAllBytes(file);
        if (bytes.Length != 1024 || bytes[0] != 19) return 21;
        // Create truncates before capacity validation, but only a newly
        // created file should be removed when that validation fails.
        if (!Rejected(file, FileMode.Create, 0, rw, null) || File.ReadAllBytes(file).Length != 0) return 22;
        File.Delete(file);
        using (MemoryMappedFile.CreateFromFile(file, FileMode.Create, null, 512)) { }
        if (File.ReadAllBytes(file).Length != 512) return 23;
        Console.WriteLine("PASS WindowsMapping creation modes");
        return 0;
    }
#endif

    private static int Main(string[] args)
    {
#if PACKAGED
        string root = LocalPath();
#else
        if (args.Length != 1) return 1;
        string root = args[0];
#endif
        string file = Path.Combine(root, "映射🌿.bin");
        if (File.Exists(file)) return 2;
        File.WriteAllBytes(file, [11, 22, 33, 44]);
        try
        {
#if PHONE
            try
            {
                using var unexpected = MemoryMappedFile.CreateFromFile(file);
                return 3;
            }
            catch (PlatformNotSupportedException)
            {
                if (File.ReadAllBytes(file)[1] != 22) return 4;
                Console.WriteLine("PASS WindowsMapping Phone unsupported");
            }
#else
            using (var map = MemoryMappedFile.CreateFromFile(file, FileMode.Open))
            using (var view = map.CreateViewAccessor(1, 2))
            {
                if (view.ReadByte(0) != 22) return 5;
                view.Write(1, (byte)77);
                view.Flush();
            }
            byte[] bytes = File.ReadAllBytes(file);
            if (bytes.Length != 4 || bytes[0] != 11 || bytes[1] != 22 || bytes[2] != 77 || bytes[3] != 44)
                return 6;
            using (var map = MemoryMappedFile.CreateFromFile(file, FileMode.Open, null, 0, MemoryMappedFileAccess.Read))
            using (var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
            {
                if (view.ReadByte(2) != 77) return 7;
            }
            File.Delete(file);
            try
            {
                using var invalid = MemoryMappedFile.CreateFromFile(file, FileMode.OpenOrCreate, null, 0);
                return 8;
            }
            catch (ArgumentException)
            {
                if (File.Exists(file)) return 9;
            }
            Console.WriteLine("PASS WindowsMapping Unicode");
            int status = CreationModes(file);
            if (status != 0) return status;
#endif
            return 0;
        }
        finally
        {
            File.Delete(file);
        }
    }
}
