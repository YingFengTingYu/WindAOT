using System.Runtime.InteropServices;

internal static class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "VerifyLoopbackHttp2")]
    public static int VerifyLoopbackHttp2(int port, int useIp)
    {
        if (port is < 1 or > 65535 || useIp is not (0 or 1)) return 1;
        try
        {
            string host = useIp == 1 ? "127.0.0.1" : "localhost";
            using var transport = new SocketsHttpHandler { UseProxy = false };
            using var http = new HttpClient(transport) { Timeout = TimeSpan.FromSeconds(10) };
            return VerifyHttp2.Send(http, $"https://{host}:{port}/verified");
        }
        catch (HttpRequestException e)
        {
            Console.WriteLine("REJECT " + e.Message);
            return 3;
        }
        catch (Exception)
        {
            // Unexpected failures must not escape the native entry point.
            return 4;
        }
    }
}
