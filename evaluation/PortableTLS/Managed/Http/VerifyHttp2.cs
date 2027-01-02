using System.Net;

internal static class VerifyHttp2
{
    public static int Send(HttpClient http, string uri)
    {
        // Exceed the default HTTP/2 flow control window in both directions.
        byte[] bytes = new byte[98317];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = unchecked((byte)(i * 31 + 17));
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(bytes)
        };
        using var reply = http.SendAsync(request).GetAwaiter().GetResult();
        if (reply.Version != HttpVersion.Version20 || reply.StatusCode != HttpStatusCode.OK)
            return 2;
        Array.Reverse(bytes);
        if (!reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult().AsSpan().SequenceEqual(bytes)) return 2;
        Console.WriteLine("PASS verified HTTP/2");
        return 0;
    }
}
