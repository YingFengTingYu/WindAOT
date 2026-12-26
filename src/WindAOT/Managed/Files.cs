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

    internal static void WriteText(string path, string? text)
    {
        using var output = new DiskStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        if (!string.IsNullOrEmpty(text))
            output.Write(new UTF8Encoding(false, true).GetBytes(text));
    }

    internal static byte[] ReadBytes(string path)
    {
        using var input = OpenRead(path);
        using var bytes = new MemoryStream();
        input.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static string ReadText(string path)
    {
        using var stream = OpenRead(path);
        return ReadTextFrom(stream);
    }

    internal static string ReadTextFrom(Stream stream)
    {
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        byte[] data = bytes.ToArray();
        if (data.Length >= 2 && data[0] == 255 && data[1] == 254)
            return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        int start = data.Length >= 3 && data[0] == 239 && data[1] == 187 && data[2] == 191 ? 3 : 0;
        return Encoding.UTF8.GetString(data, start, data.Length - start);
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

internal sealed class Lines : IDisposable
{
    private readonly Stream stream;
    private readonly string text;
    private int position;
    public Lines(Stream source)
    {
        stream = source;
        text = Files.ReadTextFrom(source);
    }
    public string? ReadLine()
    {
        if (position >= text.Length) return null;
        int start = position;
        while (position < text.Length && text[position] != '\r' && text[position] != '\n') ++position;
        string line = text.Substring(start, position - start);
        if (position < text.Length && text[position++] == '\r' && position < text.Length && text[position] == '\n') ++position;
        return line;
    }
    public void Dispose() => stream.Dispose();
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

    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync)
        : this(path, mode, access, share, bufferSize) { }
    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share) : this(path, mode, access, share, 4096) { }
    public DiskStream(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (bufferSize < 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
        if ((uint)mode is < 1 or > 6 || (uint)access is < 1 or > 3) throw new ArgumentException();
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
