namespace DnHttp.Dn2CppInterop;

// Single request at a time. The test controls when the native read can return.
internal static class Http2Native
{
    internal const int BodyNone = 0, BodyComplete = 1, BodyIncremental = 2;
    internal static Func<byte[], int, int> Read = null!;
    internal static bool Aborted;
    internal static int OpenOptions;
    internal static int OpenVersionPolicy;
    internal static TaskCompletionSource Freed = null!;

    internal static IntPtr dn2cpp_http2_call_open(
        string method, string url, string[] headers, int headerCount,
        int bodyMode, byte[] body, int bodyLen, int httpVersion, int versionPolicy,
        int maxIdleSeconds, int maxLifetimeSeconds, int maxConnsPerServer, int options)
    {
        if (method != "GET" || bodyMode != BodyNone)
            throw new NotSupportedException();
        OpenOptions = options;
        OpenVersionPolicy = versionPolicy;
        Aborted = false;
        Freed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return 1;
    }

    internal static int dn2cpp_http2_call_wait_headers(IntPtr c) => 1;
    internal static int dn2cpp_http2_call_status(IntPtr c) => 200;
    internal static int dn2cpp_http2_call_http_version(IntPtr c) => 11;
    internal static IntPtr dn2cpp_http2_call_reason(IntPtr c) => 0;
    internal static IntPtr dn2cpp_http2_call_error(IntPtr c) => 0;
    internal static int dn2cpp_http2_call_header_count(IntPtr c) => 0;
    internal static int dn2cpp_http2_call_trailer_count(IntPtr c) => 0;
    internal static int dn2cpp_http2_call_read(IntPtr c, byte[] buf, int cap) => Read(buf, cap);
    internal static void dn2cpp_http2_call_abort(IntPtr c) => Aborted = true;
    internal static void dn2cpp_http2_call_free(IntPtr c) => Freed.SetResult();

    internal static int dn2cpp_http2_call_write(IntPtr c, byte[] buf, int len) => throw new NotSupportedException();
    internal static int dn2cpp_http2_call_await_send_drain(IntPtr c) => throw new NotSupportedException();
    internal static void dn2cpp_http2_call_finish_send(IntPtr c) => throw new NotSupportedException();
    internal static IntPtr dn2cpp_http2_call_header_name(IntPtr c, int i) => throw new NotSupportedException();
    internal static IntPtr dn2cpp_http2_call_header_value(IntPtr c, int i) => throw new NotSupportedException();
    internal static IntPtr dn2cpp_http2_call_trailer_name(IntPtr c, int i) => throw new NotSupportedException();
    internal static IntPtr dn2cpp_http2_call_trailer_value(IntPtr c, int i) => throw new NotSupportedException();
}
