using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace WindAOT.Managed;

// These method bodies are lowered to target C++ along with each input. The
// compiler itself never opens a target file or calls the Windows functions.
internal static class Files
{
    // Add the extended prefix only at the Win32 boundary. Public paths keep their original roots.
    [MethodImpl(MethodImplOptions.InternalCall)]
    internal static extern string NativePath(string fullPath);

    internal static Work CopyAsync(Stream input, Stream output) => Work.Run(() => input.CopyTo(output));
    internal static Stream? Embedded(byte[]? data) => data == null ? null : new MemoryStream(data, false);
    internal static DiskStream Create(string path) => new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
    internal static DiskStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    internal static void WriteBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        WriteSpan(path, bytes);
    }

    internal static void WriteSpan(string path, ReadOnlySpan<byte> bytes)
    {
        using var output = new DiskStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        output.Write(bytes);
    }

    internal static void WriteText(string path, string? text) => WriteEncoded(path, text, new UTF8Encoding(false, true));

    internal static void WriteEncoded(string path, string? text, Encoding encoding)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(encoding);
        using var output = new DiskStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        ReadOnlySpan<byte> preamble = encoding.Preamble;
        if (!preamble.IsEmpty) output.Write(preamble);
        if (!string.IsNullOrEmpty(text)) output.Write(encoding.GetBytes(text));
    }

    internal static byte[] ReadBytes(string path)
    {
        using var input = OpenRead(path);
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static string ReadText(string path) => ReadEncoded(path, Encoding.UTF8);

    internal static string ReadEncoded(string path, Encoding encoding)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(encoding);
        using var stream = OpenRead(path);
        return ReadTextFrom(stream, encoding);
    }

    internal static string ReadTextFrom(Stream stream, Encoding? encoding = null)
    {
        using var reader = new StreamReader(stream, encoding, true, 1024, leaveOpen: true);
        return reader.ReadToEnd();
    }

    internal static Exception Failure(int code, string? path) => code switch
    {
        2 => new FileNotFoundException("File not found.", path),
        3 => new DirectoryNotFoundException(path),
        5 => new UnauthorizedAccessException(path),
        206 => new PathTooLongException(path),
        _ => new IOException("Windows file operation failed.", unchecked((int)0x80070000) | code)
    };
}

internal sealed unsafe class DiskStream : Stream
{
    private readonly SafeFileHandle handle;
    private readonly FileAccess access;
    private readonly long appendStart = -1;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenFile(string path, uint access, uint share, nint security, uint mode, uint attributes, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileSizeEx(SafeFileHandle h, out long size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(SafeFileHandle h, long distance, out long position, uint method);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FlushFileBuffers(SafeFileHandle h);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetEndOfFile(SafeFileHandle h);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle h, byte* data, int size, out int count, nint overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle h, byte* data, int size, out int count, nint overlapped);

    public DiskStream(string path, FileMode mode)
        : this(path, mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite) { }
    public DiskStream(string path, FileMode mode, FileAccess access)
        : this(path, mode, access, FileShare.Read) { }
    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync)
        : this(path, mode, access, share, bufferSize) { }
    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share) : this(path, mode, access, share, 4096) { }
    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if ((uint)mode is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(mode));
        if ((uint)access is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(access));
        if ((uint)(share & ~FileShare.Inheritable) > 7) throw new ArgumentOutOfRangeException(nameof(share));
        if (bufferSize < 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
        if (access == FileAccess.Read && mode is FileMode.CreateNew or FileMode.Create or FileMode.Truncate ||
            mode == FileMode.Append && access != FileAccess.Write)
            throw new ArgumentException("Incompatible file mode and access.");
        this.access = access;
        uint desired = ((access & FileAccess.Read) == 0 ? 0u : 0x80000000u) |
                       ((access & FileAccess.Write) == 0 ? 0u : 0x40000000u);
        handle = OpenFile(Files.NativePath(Path.GetFullPath(path)), desired, (uint)share & 7, 0, mode == FileMode.Append ? 4u : (uint)mode, 0x80, 0);
        if (handle.IsInvalid) throw Failure(path);
        if (mode == FileMode.Append) appendStart = Seek(0, SeekOrigin.End);
    }

    private static Exception Failure(string? path = null) => Files.Failure(Marshal.GetLastWin32Error(), path);

    public SafeFileHandle SafeFileHandle => handle;
    public override bool CanRead => !handle.IsClosed && (access & FileAccess.Read) != 0;
    public override bool CanWrite => !handle.IsClosed && (access & FileAccess.Write) != 0;
    public override bool CanSeek => !handle.IsClosed;
    public override long Length => GetFileSizeEx(handle, out long n) ? n : throw Failure();
    public override long Position { get => Seek(0, SeekOrigin.Current); set => Seek(value, SeekOrigin.Begin); }
    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!SetFilePointerEx(handle, offset, out long position, (uint)origin)) throw Failure();
        if (position < appendStart) throw new IOException("Cannot seek before the start of an append stream.");
        return position;
    }

    public override void SetLength(long value)
    {
        if (!CanWrite) throw new NotSupportedException();
        long previous = Position;
        Position = value;
        if (!SetEndOfFile(handle)) throw Failure();
        Position = Math.Min(previous, value);
    }
    public override void Flush() => ObjectDisposedException.ThrowIf(handle.IsClosed, this);
    public void Flush(bool flushToDisk)
    {
        Flush();
        if (flushToDisk && CanWrite && !FlushFileBuffers(handle)) throw Failure();
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        if (!CanRead) throw new NotSupportedException();
        if (buffer.IsEmpty) return 0;
        fixed (byte* ptr = buffer)
        {
            if (!ReadFile(handle, ptr, buffer.Length, out int count, 0)) throw Failure();
            return count;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (!CanWrite) throw new NotSupportedException();
        fixed (byte* ptr = buffer)
        {
            int i = 0;
            while (i < buffer.Length)
            {
                if (!WriteFile(handle, ptr + i, buffer.Length - i, out int count, 0) || count == 0) throw Failure();
                i += count;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) handle?.Dispose();
        base.Dispose(disposing);
    }
}
