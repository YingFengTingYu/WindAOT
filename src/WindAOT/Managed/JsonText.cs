namespace WindAOT.Managed;

// The default JSON encoder escapes non-ASCII code units, so the staged
// bytes can be read as ASCII or written to a UTF-8 stream without a BOM.
internal abstract class JsonText
{
    protected readonly MemoryStream buffer = new();

    protected void Put(char c) => buffer.WriteByte((byte)c);
    protected void Ascii(string value)
    {
        for (int i = 0; i < value.Length; i++) Put(value[i]);
    }
    private void Escape(char c)
    {
        const string hex = "0123456789ABCDEF";
        Ascii("\\u");
        Put(hex[c >> 12]);
        Put(hex[(c >> 8) & 15]);
        Put(hex[(c >> 4) & 15]);
        Put(hex[c & 15]);
    }
    protected void Quoted(string value)
    {
        Put('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '\b': Ascii("\\b"); break;
                case '\t': Ascii("\\t"); break;
                case '\n': Ascii("\\n"); break;
                case '\f': Ascii("\\f"); break;
                case '\r': Ascii("\\r"); break;
                case '\\': Ascii("\\\\"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        Escape(c);
                        Escape(value[++i]);
                    }
                    else if (char.IsSurrogate(c)) Escape('\uFFFD');
                    else if (c is < ' ' or > '~' or '"' or '&' or '\'' or '+' or '<' or '>' or '`') Escape(c);
                    else Put(c);
                    break;
            }
        }
        Put('"');
    }
}
