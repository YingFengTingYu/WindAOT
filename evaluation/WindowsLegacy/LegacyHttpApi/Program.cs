using System.Net;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

try
{
    // Accessing TimeoutManager initializes the HTTP Server API v2 session.
    // Do not reserve a URL, start listening or require an elevated account.
    using var listener = new HttpListener();
    if (listener.TimeoutManager is null || listener.IsListening)
        throw new InvalidOperationException("Unexpected listener configuration");
    Console.WriteLine("HTTP Server API v2 session opened");
    return 0;
}
catch (PlatformNotSupportedException e)
{
    Console.WriteLine("HTTP Server API v2 unsupported: " + e.Message);
    return 77;
}
