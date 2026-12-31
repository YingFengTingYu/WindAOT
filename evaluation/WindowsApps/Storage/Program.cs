using System;
using System.IO;
using System.Runtime.InteropServices;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

// No AnalyticsInfo dependency. Exercise the same directory APIs on 8.x
// providers and UWP, including providers with only path-based searches.
internal static unsafe class Program
{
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

    private static int Main()
    {
        string root = Path.Combine(LocalPath(), "storage");
        string child = Path.Combine(root, "风🌿", "nested");
        if (!Path.IsPathFullyQualified(child)) return 1;
        Directory.CreateDirectory(child);
        if (Directory.GetFiles(child).Length != 0) return 2;

        string save = Path.Combine(child, "存档.txt");
        File.WriteAllText(save, "ready 🌿");
        if (File.ReadAllText(save) != "ready 🌿") return 3;
        File.WriteAllText(Path.Combine(root, "root.txt"), "root");
        for (int i = 0; i < 80; i++)
            File.WriteAllBytes(Path.Combine(child, "sample-" + i + ".bin"), [(byte)i]);

        // Two active searches on the same directory must not share a cursor.
        // Disposing one early must not close the other.
        using (var first = Directory.EnumerateFiles(child, "*.bin").GetEnumerator())
        {
            if (!first.MoveNext()) return 4;
            using (var second = Directory.EnumerateFiles(child, "*.bin").GetEnumerator())
            {
                if (!second.MoveNext()) return 5;
            }
            bool[] seen = new bool[80];
            int count = 0;
            do
            {
                byte[] sample = File.ReadAllBytes(first.Current);
                if (sample.Length != 1 || sample[0] >= seen.Length || seen[sample[0]]) return 6;
                seen[sample[0]] = true;
                count++;
            } while (first.MoveNext());
            if (count != seen.Length) return 7;
        }
        for (int round = 0; round < 2; round++)
        {
            var files = Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories);
            if (files.Length != 2 || Array.IndexOf(files, save) < 0) return 8;
        }
        File.Delete(save);
        if (File.Exists(save) || Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length != 81)
            return 9;
        Console.WriteLine("PASS WindowsStorage");
        return 0;
    }
}
