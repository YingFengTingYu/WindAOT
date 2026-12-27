using System.Buffers;
using System.Text;

namespace Dn2Cpp;

// Prototypes and definitions keep the same C++ symbols and types. A type alias
// describes a function, never a pointer or a replacement entry point.
internal sealed class MethodDeclarations
{
    private readonly record struct Signature(string Result, string Arguments);
    private readonly Dictionary<Signature, List<string>> _groups = new();
    private readonly Dictionary<string, string> _inline = new(StringComparer.Ordinal);
    private readonly StringBuilder _required = new();
    private static readonly SearchValues<char> Identifier = SearchValues.Create(
        "_abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");

    public void Add(StringBuilder header, string symbol, string prototype, bool promoted, bool ordinary)
    {
        int args = prototype.IndexOf('(');
        int space = args - symbol.Length - 1;
        // Keep qualifiers and unusual declarators in their original spelling.
        if (space > 0 && prototype[space] == ' ' && prototype.EndsWith(')')
            && prototype.AsSpan(space + 1, symbol.Length).SequenceEqual(symbol)
            && !symbol.AsSpan().ContainsAnyExcept(Identifier))
        {
            if (promoted && _inline.TryAdd(symbol, prototype))
                return;
            if (ordinary && !prototype.Contains("__restrict", StringComparison.Ordinal))
            {
                var signature = new Signature(prototype[..space], prototype[args..]);
                if (!_groups.TryGetValue(signature, out var group))
                    _groups.Add(signature, group = new());
                group.Add(symbol);
                return;
            }
        }
        header.Append(prototype).AppendLine(";");
    }

    public void AppendGroups(StringBuilder header)
    {
        int next = 0;
        foreach (var (signature, names) in _groups)
        {
            const int batch = 32;
            int width = signature.Result.Length + 1 + signature.Arguments.Length;
            // Include the alias, the bounded extern lists and indentation.
            if (names.Count < 8 || (long)(width - 4) * (names.Count - 1) < 64L + 48L * ((names.Count - 1) / batch + 1))
            {
                foreach (string name in names)
                    header.Append(signature.Result).Append(' ').Append(name).Append(signature.Arguments).AppendLine(";");
                continue;
            }
            string alias = "dn2cpp_method_signature_" + next++;
            header.Append("using ").Append(alias).Append(" = ").Append(signature.Result).Append(signature.Arguments).AppendLine(";");
            for (int i = 0; i < names.Count; i++)
            {
                if (i % batch == 0) header.Append("extern ").AppendLine(alias);
                header.Append("    ").Append(names[i]).AppendLine(i % batch == batch - 1 || i == names.Count - 1 ? ";" : ",");
            }
        }
        _groups.Clear();
    }

    // Header-defined functions need a prototype only when an earlier helper
    // or body references them. Scan the final generated spellings, including
    // casts and address loads that do not correspond to ordinary IL calls.
    public void InsertInlinePrototypes(StringBuilder header, int insertion,
        IEnumerable<(string Symbol, string Body)> bodies)
    {
        if (_inline.Count == 0) return;
        // StringBuilder chunks can split an identifier or a line continuation.
        // Reassemble only the partial line between chunks.
        var partial = new StringBuilder();
        foreach (var chunk in header.GetChunks())
        {
            var fragment = chunk.Span;
            int lf = fragment.IndexOf('\n');
            if (lf < 0)
            {
                partial.Append(fragment);
                continue;
            }
            if (partial.Length != 0)
            {
                partial.Append(fragment[..(lf + 1)]);
                RequireNames(partial.ToString());
                partial.Clear();
                fragment = fragment[(lf + 1)..];
            }
            int end = fragment.LastIndexOf('\n') + 1;
            RequireNames(fragment[..end]);
            partial.Append(fragment[end..]);
        }
        if (partial.Length != 0) RequireNames(partial.ToString());
        foreach (var (symbol, body) in bodies)
        {
            if (_inline.Count == 0) break;
            if (_inline.TryGetValue(symbol, out var prototype) && Defines(body, prototype))
                _inline.Remove(symbol);
            RequireNames(body);
        }
        // Preserve declarations for anything we could not prove was defined.
        foreach (string prototype in _inline.Values)
            _required.Append(prototype).AppendLine(";");
        if (_required.Length != 0)
            header.Insert(insertion, _required.ToString());
        _inline.Clear();
    }

    private static bool Defines(ReadOnlySpan<char> body, string prototype)
    {
        // Only a single generated source comment may precede the definition.
        if (body.StartsWith("//", StringComparison.Ordinal))
            body = body[(body.IndexOf('\n') + 1)..];
        return body.StartsWith(prototype, StringComparison.Ordinal)
            && body[prototype.Length..].TrimStart().StartsWith("{", StringComparison.Ordinal);
    }

    private void RequireNames(ReadOnlySpan<char> code)
    {
        // A preprocessor join could form an identifier absent from the text.
        if (code.Contains("##", StringComparison.Ordinal) || code.Contains("%:%:", StringComparison.Ordinal)
            || code.Contains("??=", StringComparison.Ordinal) || code.Contains("??/", StringComparison.Ordinal)
            || HasLineSplice(code))
        {
            foreach (string prototype in _inline.Values)
                _required.Append(prototype).AppendLine(";");
            _inline.Clear();
            return;
        }
        var lookup = _inline.GetAlternateLookup<ReadOnlySpan<char>>();
        while (_inline.Count != 0)
        {
            int start = code.IndexOfAny(Identifier);
            if (start < 0) break;
            code = code[start..];
            int length = code.IndexOfAnyExcept(Identifier);
            if (length < 0) length = code.Length;
            if (lookup.TryGetValue(code[..length], out var symbol, out var prototype))
            {
                _required.Append(prototype).AppendLine(";");
                _inline.Remove(symbol);
            }
            code = code[length..];
        }
    }

    private static bool HasLineSplice(ReadOnlySpan<char> code)
    {
        int slash;
        while ((slash = code.IndexOf('\\')) >= 0)
        {
            code = code[(slash + 1)..];
            int i = 0;
            while (i < code.Length && code[i] is ' ' or '\t' or '\f' or '\v') i++;
            if (i < code.Length && code[i] is '\r' or '\n') return true;
        }
        return false;
    }
}
