using System;
using System.IO;
using System.Runtime.InteropServices;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

internal static unsafe partial class Program
{
    [WinRTMethod("Windows.Storage.IApplicationDataStatics", "get_Current")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_data", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Current(nint factory, nint* data);

    [WinRTMethod("Windows.Storage.IApplicationData", "get_LocalFolder")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_local", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Local(nint data, nint* folder);

    [WinRTMethod("Windows.Storage.IStorageItem", "get_Path")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_path", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int ItemPath(nint folder, nint* path);

    private static string LocalFolder()
    {
        nint factory = GetFactory("Windows.Storage.ApplicationData"), data = 0, folder = 0, text = 0;
        try
        {
            Check(Current(factory, &data));
            Check(Local(data, &folder));
            Check(ItemPath(folder, &text));
            return ReadString(text);
        }
        finally
        {
            DeleteString(text);
            Release(folder);
            Release(data);
            Release(factory);
        }
    }

    private static int Main(string[] args)
    {
#if UWP_IO
        // The relinked control lives in a disposable directory. Only normal
        // package activation uses the application's LocalFolder.
        bool control = args.Length == 1 && args[0] == "desktop-control";
        string local = control ? AppContext.BaseDirectory : LocalFolder();
        if (!Path.IsPathFullyQualified(local) || Environment.OSVersion.Version.Major != 10) return 1;
        Console.WriteLine(control ? "Desktop file control" : "WinRT LocalFolder and OSVersion OK");
#else
        string local = LocalFolder();
        if (!Path.IsPathFullyQualified(local) || Environment.OSVersion.Version.Major != 10) return 1;
        Console.WriteLine("WinRT LocalFolder and OSVersion OK");
#endif
        string root = Path.Combine(local, "files");
        string child = Path.Combine(root, "风🌿", "nested");
        Directory.CreateDirectory(child);
        if (Directory.GetFiles(child).Length != 0) return 2;
#if UWP_IO
        DirectoryQueries(root);
        AsyncFiles.RoundTrip(Path.Combine(child, "async.bin")).GetAwaiter().GetResult();
#endif
        File.WriteAllText(Path.Combine(root, "readme.txt"), "root");
        File.WriteAllText(Path.Combine(child, "ignored.bin"), "not text");
        string file = Path.Combine(child, "存档.txt");
        File.WriteAllText(file, "ready 🌿");
        if (File.ReadAllText(file) != "ready 🌿") return 3;
        Console.WriteLine("File read and write OK");
        for (int i = 0; i < 80; ++i)
            File.WriteAllBytes(Path.Combine(child, "sample-" + i + ".txt"), [(byte)i]);
        if (Directory.GetFiles(root, "*.txt").Length != 1) return 4;
        for (int i = 0; i < 2; ++i)
        {
            string[] files = Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories);
            if (files.Length != 82 || Array.IndexOf(files, file) < 0) return 5;
        }
        Console.WriteLine("Recursive directory enumeration and filtering OK");
        File.Delete(file);
        if (File.Exists(file)) return 6;
        Console.WriteLine("PASS UwpFiles");
        return 0;
    }
}
