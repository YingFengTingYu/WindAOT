namespace WindAOT.Managed;

// Work from the existing canonical absolute URI. A query edit must not
// discard an existing fragment, unescape a path delimiter, or lose a port.
internal sealed class WebAddressBuilder
{
    private readonly string address;
    private string query;
    private string fragment;
    private Uri? cached;

    public WebAddressBuilder(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri) throw new InvalidOperationException();
        string text = uri.AbsoluteUri;
        int hash = text.IndexOf('#');
        fragment = hash < 0 ? "" : text.Substring(hash);
        if (hash >= 0) text = text.Substring(0, hash);
        int question = text.IndexOf('?');
        query = question < 0 ? "" : text.Substring(question);
        address = question < 0 ? text : text.Substring(0, question);
        cached = uri;
    }

    public string Query
    {
        get => query;
        set
        {
            query = string.IsNullOrEmpty(value) ? "" : value[0] == '?' ? value : "?" + value;
            cached = null;
        }
    }

    public string Fragment
    {
        get => fragment;
        set
        {
            fragment = string.IsNullOrEmpty(value) ? "" : value[0] == '#' ? value : "#" + value;
            cached = null;
        }
    }

    public Uri Uri => cached ??= new Uri(address + query + fragment);
}
