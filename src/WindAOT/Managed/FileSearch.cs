using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace WindAOT.Managed;

internal static class FileSearch
{
    // WIN32_FIND_DATAW. Keep the two fixed names inline so the native call writes
    // directly into the buffer. Matching the long name avoids 8.3 alias matches.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Entry
    {
        internal FileAttributes Attributes;
        private fixed uint timesSizesAndReserved[10];
        private fixed char fileName[260];
        private fixed char alternateName[14];

        internal string Name
        {
            get { fixed (char* p = fileName) return new string(p); }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint FindFirstFileW(string path, out Entry data);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool FindNextFileW(nint handle, out Entry data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool FindClose(nint handle);

    internal static IEnumerable<string> EnumerateFiles(string path, string pattern, SearchOption option)
    {
        if ((uint)option > (uint)SearchOption.AllDirectories) throw new ArgumentOutOfRangeException(nameof(option));
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(pattern);
        if (Path.IsPathRooted(pattern) || pattern.Contains('\0')) throw new ArgumentException(nameof(pattern));
        string? prefix = Path.GetDirectoryName(pattern);
        if (!string.IsNullOrEmpty(prefix))
        {
            path = Path.Combine(path, prefix);
            pattern = Path.GetFileName(pattern);
        }

        // Resolve the input immediately and retain the caller's spelling for returned paths.
        string root = Path.GetFullPath(path);
        try { _ = File.GetAttributes(root); }
        catch (FileNotFoundException) { throw new DirectoryNotFoundException(root); }
        string expression = pattern is "" or "." or "*.*" ? "*" : FileSystemName.TranslateWin32Expression(pattern);
        return Traverse(root, path, expression, option == SearchOption.AllDirectories);
    }

    private static IEnumerable<string> Traverse(string root, string path, string expression, bool recursive)
    {
        var pending = new Queue<string>();
        pending.Enqueue("");
        while (pending.Count != 0)
        {
            string relative = pending.Dequeue();
            string current = Path.Combine(root, relative);
            nint handle = FindFirstFileW(Files.NativePath(Path.Combine(current, "*")), out var entry);
            if (handle == -1)
            {
                int code = Marshal.GetLastWin32Error();
                if (code == 2) continue; // Empty directory.
                throw Files.Failure(code, current);
            }
            try
            {
                do
                {
                    string name = entry.Name;
                    if ((entry.Attributes & FileAttributes.Directory) != 0)
                    {
                        // Directory links and junctions can lead outside the tree or back to an ancestor.
                        if (recursive && (entry.Attributes & FileAttributes.ReparsePoint) == 0 && name != "." && name != "..")
                            pending.Enqueue(Path.Combine(relative, name));
                    }
                    else if (expression == "*" || FileSystemName.MatchesWin32Expression(expression, name, true))
                        yield return Path.Combine(path, relative, name);
                }
                while (FindNextFileW(handle, out entry));
                int code = Marshal.GetLastWin32Error();
                if (code != 18) throw Files.Failure(code, current); // ERROR_NO_MORE_FILES
            }
            finally { FindClose(handle); }
        }
    }

    internal static string[] GetFiles(string path, string pattern, SearchOption option) =>
        new List<string>(EnumerateFiles(path, pattern, option)).ToArray();

    internal static IEnumerable<FileInfo> EnumerateInfo(DirectoryInfo directory, string pattern, SearchOption option) =>
        AsInfo(EnumerateFiles(directory.FullName, pattern, option));

    private static IEnumerable<FileInfo> AsInfo(IEnumerable<string> paths)
    {
        foreach (string path in paths) yield return new FileInfo(path);
    }

    internal static FileInfo[] GetInfo(DirectoryInfo directory, string pattern, SearchOption option) =>
        new List<FileInfo>(EnumerateInfo(directory, pattern, option)).ToArray();
}
