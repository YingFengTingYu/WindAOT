using System.Runtime.InteropServices;
using System.Text;

// Environment.WorkingSet returns zero if its native process query failed.
// Compare a stable transcript without assuming a particular machine size.
long bytes = Environment.WorkingSet;
if (bytes <= 0 || bytes % Environment.SystemPageSize != 0)
    throw new InvalidOperationException("Invalid process working set");
Console.WriteLine("Process working set is positive and page aligned");

// XP supports local NTFS junctions. Do not require symlink privileges.
string root = Directory.CreateTempSubdirectory("WindAOT-").FullName;
string target = Path.Combine(root, "Junction target 文件");
string link = Path.Combine(root, "Junction");
string marker = Guid.NewGuid().ToString("N");
try
{
    Directory.CreateDirectory(target);
    Directory.CreateDirectory(link);
    File.WriteAllText(Path.Combine(target, marker), marker);
    Junction.Create(link, target);
    var resolved = Directory.ResolveLinkTarget(link, returnFinalTarget: true);
    // The temporary directory itself may be a short (8.3) path on XP.
    if (resolved == null || resolved.Name != Path.GetFileName(target) ||
        File.ReadAllText(Path.Combine(resolved.FullName, marker)) != marker ||
        Directory.ResolveLinkTarget(target, returnFinalTarget: true) != null)
        throw new IOException("Wrong final junction target");
    Console.WriteLine("Local directory junction resolved");
}
finally
{
    // Never recurse through a reparse point.
    if (Directory.Exists(link)) Directory.Delete(link);
    File.Delete(Path.Combine(target, marker));
    if (Directory.Exists(target)) Directory.Delete(target);
    Directory.Delete(root);
}

internal static unsafe class Junction
{
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateFileW(char* path, uint access, uint share, nint security,
        uint mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(nint file, uint code, byte* input, int size,
        nint output, int length, out int returned, nint overlapped);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint file);

    public static void Create(string link, string target)
    {
        string substitute = @"\??\" + target;
        byte[] names = Encoding.Unicode.GetBytes(substitute + "\0" + target + "\0");
        byte[] data = new byte[16 + names.Length];
        names.CopyTo(data, 16);
        fixed (byte* p = data)
        fixed (char* path = link)
        {
            *(uint*)p = 0xa0000003; // IO_REPARSE_TAG_MOUNT_POINT
            *(ushort*)(p + 4) = checked((ushort)(data.Length - 8));
            *(ushort*)(p + 10) = checked((ushort)(substitute.Length * 2));
            *(ushort*)(p + 12) = checked((ushort)((substitute.Length + 1) * 2));
            *(ushort*)(p + 14) = checked((ushort)(target.Length * 2));
            nint file = CreateFileW(path, 0x40000000, 7, 0, 3, 0x02200000, 0);
            if (file == -1) throw new IOException("Open junction " + Marshal.GetLastWin32Error());
            try
            {
                if (!DeviceIoControl(file, 0x900a4 /* FSCTL_SET_REPARSE_POINT */, p, data.Length, 0, 0, out _, 0))
                    throw new IOException("Set junction " + Marshal.GetLastWin32Error());
            }
            finally { CloseHandle(file); }
        }
    }
}
