using System.Text;
using System.Text.Json;

namespace WindAOT.Managed;

internal sealed class JsonInput(string source, JsonDocumentOptions options)
{
    private int position;
    private readonly int depthLimit = options.MaxDepth > 0 ? options.MaxDepth : 64;
    private readonly bool trailingComma = options.AllowTrailingCommas;
    private readonly bool skipComments = options.CommentHandling == JsonCommentHandling.Skip;
    private char Peek => position < source.Length ? source[position] : '\0';
    private static readonly Encoding utf8 = new UTF8Encoding(false, true);

    internal static string Utf8(ReadOnlySpan<byte> source)
    {
        try { return utf8.GetString(source); }
        catch (DecoderFallbackException) { throw JsonTree.Invalid(); }
    }
    internal static JsonTree ReadBytes(ReadOnlySpan<byte> bytes) => ReadText(Utf8(bytes));
    internal static JsonTree ReadText(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new JsonInput(source, default).Read();
    }

    private void White()
    {
        while (true)
        {
            while (Peek is ' ' or '\r' or '\n' or '\t') ++position;
            if (Peek != '/' || !skipComments) return;
            ++position;
            if (Take('/'))
            {
                while (position < source.Length && Peek != '\r' && Peek != '\n') ++position;
            }
            else if (Take('*'))
            {
                int end = source.IndexOf("*/", position, StringComparison.Ordinal);
                if (end < 0) throw JsonTree.Invalid();
                position = end + 2;
            }
            else throw JsonTree.Invalid();
        }
    }
    private bool Take(char c)
    {
        if (Peek != c) return false;
        ++position;
        return true;
    }
    private void Require(char c) { if (!Take(c)) throw JsonTree.Invalid(); }
    private JsonTree Constant(string word, JsonValueKind kind)
    {
        for (int i = 0; i < word.Length; ++i) Require(word[i]);
        return new JsonScalar(kind, word);
    }
    private void Digits()
    {
        if (!char.IsAsciiDigit(Peek)) throw JsonTree.Invalid();
        do { ++position; } while (char.IsAsciiDigit(Peek));
    }
    private JsonTree Number()
    {
        int start = position;
        Take('-');
        if (!Take('0')) Digits();
        if (Take('.')) Digits();
        if (Take('e') || Take('E'))
        {
            if (!Take('-')) Take('+');
            Digits();
        }
        return new JsonScalar(JsonValueKind.Number, source.Substring(start, position - start));
    }
    private char CodeUnit()
    {
        int code = 0;
        for (int i = 0; i < 4; ++i)
        {
            char ch = Peek;
            int digit = ch is >= '0' and <= '9' ? ch - '0' :
                ch is >= 'a' and <= 'f' ? ch - 'a' + 10 :
                ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : throw JsonTree.Invalid();
            code = code * 16 + digit;
            ++position;
        }
        return (char)code;
    }
    private string StringValue()
    {
        Require('"');
        int start = position;
        StringBuilder? text = null;
        while (position < source.Length)
        {
            char ch = source[position++];
            if (ch == '"')
            {
                if (text == null) return source.Substring(start, position - start - 1);
                text.Append(source, start, position - start - 1);
                return text.ToString();
            }
            if (ch < ' ') throw JsonTree.Invalid();
            if (ch != '\\') continue;
            text ??= new StringBuilder();
            text.Append(source, start, position - start - 1);
            char escape = Peek;
            ++position;
            if (escape == 'u')
            {
                char c = CodeUnit();
                if (char.IsLowSurrogate(c)) throw JsonTree.Invalid();
                text.Append(c);
                if (char.IsHighSurrogate(c))
                {
                    Require('\\'); Require('u');
                    c = CodeUnit();
                    if (!char.IsLowSurrogate(c)) throw JsonTree.Invalid();
                    text.Append(c);
                }
            }
            else text.Append(escape switch
            {
                '\\' or '"' or '/' => escape,
                'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f',
                _ => throw JsonTree.Invalid()
            });
            start = position;
        }
        throw JsonTree.Invalid();
    }

    private JsonTree Value(int depth)
    {
        White();
        int start = position;
        var item = ValueCore(depth);
        item.Source = source;
        item.Start = start;
        item.Length = position - start;
        return item;
    }

    private JsonTree ValueCore(int depth)
    {
        switch (Peek)
        {
            case 't': return Constant("true", JsonValueKind.True);
            case 'f': return Constant("false", JsonValueKind.False);
            case 'n': return Constant("null", JsonValueKind.Null);
            case '"': return new JsonScalar(JsonValueKind.String, StringValue());
            case '[': case '{': break;
            default: return Number();
        }
        if (depth >= depthLimit) throw JsonTree.Invalid();
        bool map = source[position++] == '{';
        JsonTree result = map ? new JsonMap(null) : new JsonList();
        char end = map ? '}' : ']';
        White();
        if (Take(end)) return result;
        while (true)
        {
            string? key = null;
            if (map)
            {
                key = StringValue();
                White();
                Require(':');
            }
            var value = Value(depth + 1);
            value.Name = key;
            value.Parent = result;
            result.Children!.Add(value);
            White();
            if (Take(end)) return result;
            Require(',');
            White();
            if (trailingComma && Take(end)) return result;
        }
    }
    public JsonTree Read()
    {
        var value = Value(0);
        White();
        if (position != source.Length) throw JsonTree.Invalid();
        return value;
    }
}
