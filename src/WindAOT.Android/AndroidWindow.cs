using System.Runtime.InteropServices;

namespace WindAOT.Android;

public enum WindowEventKind
{
    Created = 1, Started = 2, Resumed = 3, Paused = 4, Stopped = 5, Destroyed = 6,
    Focus = 7, SurfaceAvailable = 8, SurfaceLost = 9, Touch = 10, Key = 11,
    Text = 12, EditorAction = 13, Permission = 14, CommandResult = 15, Overflow = 16
}

public enum WindowCommand
{
    ShowIme = 1, HideIme = 2, CheckPermission = 3, RequestPermission = 4, Finish = 5
}

public enum WindowResult
{
    Event = 1, Success = 0, InvalidArgument = -1, Stale = -2, BufferTooSmall = -3,
    SystemFailure = -4, SurfaceUnavailable = -5, Busy = -6
}

public enum PermissionResult
{
    Granted = 1, Denied = 0, NotDeclared = -1, Busy = -2, Canceled = -3,
    Unsupported = -4, PlatformFailure = -5
}

/// <summary>The eight signed words returned by a window event. TextLength counts UTF-16 code units.</summary>
public readonly struct WindowEvent
{
    public readonly WindowEventKind Kind;
    public readonly int Token;
    public readonly int Generation;
    public readonly int A, B, C, D;
    public readonly int TextLength;

    internal unsafe WindowEvent(int* words)
    {
        Kind = (WindowEventKind)words[0];
        Token = words[1];
        Generation = words[2];
        A = words[3];
        B = words[4];
        C = words[5];
        D = words[6];
        TextLength = words[7];
    }
}

/// <summary>Worker-thread access to the WindAOT Android window host. Use a single event consumer.</summary>
public static unsafe class AndroidWindow
{
    public const int MaxTextLength = 16384;
    public const int MaxTimeoutMilliseconds = 60000;

    /// <summary>
    /// Event delivers a header and text. Success means timeout. BufferTooSmall leaves the event
    /// queued and reports the required TextLength. Use 0 for a nonblocking poll or -1 to wait.
    /// </summary>
    public static WindowResult Poll(out WindowEvent header, char[]? text, int timeoutMilliseconds)
    {
        int* words = stackalloc int[8];
        fixed (char* buffer = text)
        {
            var result = (WindowResult)PollEvent(words, 8, buffer, text?.Length ?? 0, timeoutMilliseconds);
            header = result is WindowResult.Event or WindowResult.BufferTooSmall ? new WindowEvent(words) : default;
            return result;
        }
    }

    /// <summary>
    /// Success means the command was posted. Match the Permission or CommandResult event using
    /// the same token and positive request number. Destroyed ends all requests for that token.
    /// </summary>
    public static WindowResult Send(int token, WindowCommand command, int request, string? text = null)
    {
        fixed (char* buffer = text)
            return (WindowResult)Command(token, (int)command, request, buffer, text?.Length ?? 0);
    }

    /// <summary>
    /// Submit one opaque RGBA8888 frame with the exact dimensions of the current SurfaceAvailable
    /// event. The host consumes the bytes synchronously. The stride is measured in bytes.
    /// </summary>
    public static WindowResult Present(int token, int generation, byte[] rgba, int width, int height, int strideBytes)
    {
        fixed (byte* buffer = rgba)
            return (WindowResult)PresentRgba(token, generation, buffer, rgba.Length, width, height, strideBytes);
    }

    [DllImport("__Internal", EntryPoint = "windaot_android_poll_event", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int PollEvent(int* words, int wordCount, char* utf16, int capacity, int timeoutMs);

    [DllImport("__Internal", EntryPoint = "windaot_android_command", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int Command(int token, int command, int request, char* text, int length);

    [DllImport("__Internal", EntryPoint = "windaot_android_present_rgba", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int PresentRgba(int token, int generation, byte* rgba, int lengthBytes, int width, int height, int strideBytes);
}
