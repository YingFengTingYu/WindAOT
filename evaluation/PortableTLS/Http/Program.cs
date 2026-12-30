Console.WriteLine("ordinary startup: 42");
if (args.Length == 0) return 0;
try {
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(15) };
    string body = await client.GetStringAsync(args[0]);
    if (args.Length > 1 || body != "portable-tls-ok") return 2;
    Console.WriteLine("HTTP body PASS");
    return 0;
} catch (HttpRequestException ex) {
    if (args.Length <= 1) { Console.WriteLine(ex); return 3; }
    Console.WriteLine("TLS rejected: " + ex.GetType().Name);
    return 0;
} catch (PlatformNotSupportedException) {
    if (args.Length <= 1) return 4;
    Console.WriteLine("TLS rejected: PlatformNotSupportedException");
    return 0;
}
