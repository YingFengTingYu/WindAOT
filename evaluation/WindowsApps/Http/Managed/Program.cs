using System;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // A Store activation delivers one opaque argument. Don't log URLs or response data.
        string input = args.Length == 0 ? "https://example.com/" : args[0];
        bool echo = input.StartsWith("echo ", StringComparison.Ordinal);
        if (args.Length > 1 || !Uri.TryCreate(echo ? input[5..] : input, UriKind.Absolute, out Uri? url) ||
            url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 ||
            (echo && (url.Host != "127.0.0.1" || url.Scheme != "http" || url.PathAndQuery != "/")))
        {
            Console.Error.WriteLine("Supply one HTTP(S) URL, or echo http://127.0.0.1:<port>/");
            return 2;
        }

        string stage = "setup";
        try
        {
            using var client = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false, UseProxy = false
            })
            {
                Timeout = TimeSpan.FromSeconds(15),
                MaxResponseContentBufferSize = 1024 * 1024
            };
            stage = "pre-cancel";
            await Cancel(client, url, pending: false);
            stage = "GET";
            await Read(client, url, HttpMethod.Get);
            stage = "HEAD";
            await Read(client, url, HttpMethod.Head);
            if (echo)
            {
                stage = "POST";
                await Echo(client, url);
                stage = "pending cancellation";
                await Cancel(client, new Uri(url, "headers"), pending: true);
            }
            Console.WriteLine("PASS HttpProbe");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAIL {stage}");
            for (Exception? e = error; e != null; e = e.InnerException)
                Report(e);
            return 1;
        }
    }

    // Framework exception text can include the input URI. Only expose known
    // transport messages and the numeric HRESULT from the Store socket layer.
    private static void Report(Exception error)
    {
        Console.Error.WriteLine($"{error.GetType().Name} 0x{error.HResult:X8}");
        string text = error.Message;
        const string marker = " (HRESULT 0x";
        int index = text.LastIndexOf(marker, StringComparison.Ordinal);
        if (index >= 0 && text.Length == index + marker.Length + 9 && text[^1] == ')' &&
            uint.TryParse(text.AsSpan(index + marker.Length, 8), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out uint code))
        {
            Console.Error.WriteLine($"Store HRESULT 0x{code:X8}");
            text = text[..index];
        }
        if (text is "Initializing WinRT for HTTP" or "Getting WinRT factory" or "Creating StreamSocket" or
            "Creating HTTP hostname" or "Querying TLS socket capabilities" or "Starting HTTP connection" or
            "HTTPS connection or TLS validation failed" or "HTTP connection failed" or
            "Registering HTTP completion" or "Starting HTTP write" or "Writing HTTP request" or
            "Starting HTTP read" or "Reading HTTP response" or "HTTP request aborted." or
            "Invalid HTTP status line." or "Conflicting HTTP response framing." or
            "Unsupported or conflicting HTTP transfer coding." or "Unsupported HTTP request header." or
            "Truncated HTTP response." or "Truncated HTTP response body." or
            "StreamSocket HTTP supports HTTP/1.0 and HTTP/1.1 only." or
            "StreamSocket HTTP does not implement custom connection pool settings." or
            "StreamSocket HTTP transport failure.")
            Console.Error.WriteLine(text);
    }

    private static async Task Read(HttpClient client, Uri url, HttpMethod method)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await client.SendAsync(request);
        // Content-Length can be synthesized from buffered content. Require a wire header.
        string header = response.Headers.Contains("Date") ? "Date" :
            response.Content.Headers.Contains("Content-Type") ? "Content-Type" :
            response.Headers.Contains("ETag") ? "ETag" : "missing";
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        Console.WriteLine($"{method} {(int)response.StatusCode} header={header} bytes={body.Length}");
        response.EnsureSuccessStatusCode();
        if (header == "missing" || (method == HttpMethod.Get ? body.Length == 0 : body.Length != 0))
            throw new InvalidOperationException();
    }

    private static async Task Echo(HttpClient client, Uri url)
    {
        byte[] bytes = [0, 127, 128, 255];
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(bytes) };
        request.Headers.Add("X-Probe", "WindAOT");
        using var response = await client.SendAsync(request);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        if ((int)response.StatusCode != 201 || !body.AsSpan().SequenceEqual(bytes) ||
            !response.Headers.TryGetValues("X-Received", out var values) || string.Join(",", values) != "WindAOT")
            throw new InvalidOperationException();
        Console.WriteLine("POST 201 echo OK");
    }

    private static async Task Cancel(HttpClient client, Uri url, bool pending)
    {
        using var stop = new CancellationTokenSource();
        if (!pending) stop.Cancel();
        var task = client.GetAsync(url, stop.Token);
        if (pending) stop.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            using var response = await task;
            throw new InvalidOperationException();
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token && task.IsCanceled)
        {
            Console.WriteLine(pending ? "Pending cancellation OK" : "Pre-cancellation OK");
        }
    }
}
