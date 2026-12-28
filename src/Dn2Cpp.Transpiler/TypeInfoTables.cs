using System.Buffers;
using System.Text;

namespace Dn2Cpp;

// A type or delegate still has its full logical symbol while the compiler calculates
// identities, dispatch, shared bodies, embedded Type objects and reflection.
// Assign an array position only when emitting its complete metadata block.
internal sealed class TypeInfoTables
{
    internal const string SymbolPrefix = "dn2cpp_type_rows_";
    internal const string DelegatePrefix = "dn2cpp_delegate_rows_";

    private sealed class Position
    {
        internal int Table = -1;
        internal int Row;
        internal string? Address;
    }

    private readonly Dictionary<string, Position> _positions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Position> _delegates = new(StringComparer.Ordinal);
    private readonly List<(Position Position, string Initializer)> _pending = new();
    private int _scheduledChars, _tables, _placed;
    private const int RowsPerTable = 512;

    internal bool Reserve(ClassInfo type)
    {
        // Include ordinary closed arguments when the handle is at least as
        // long as the widest possible table reference. Even an unnested
        // Dictionary or delegate can repeat that handle in hundreds of TUs.
        if (type.GenericArity == 0 || type.IsEnum || type.IntrinsicCppName is not null
            || (type.CppTypeInfoName.Length < SymbolPrefix.Length + "2147483647[511]".Length
                && !type.CppName.Contains("_Ginst", StringComparison.Ordinal))
            || type.CppTypeInfoName != type.CppTypeInfoDefName
            || Compilation.ContainsCanonPlaceholder(type) || Compilation.ContainsGenericVar(type))
            return false;
        if (!_positions.TryAdd(type.CppTypeInfoName, new Position()))
            throw new InvalidOperationException("Duplicate type-info reservation " + type.CppTypeInfoName);
        return true;
    }

    internal bool Defer(string symbol, string initializer)
    {
        if (!_positions.TryGetValue(symbol, out var position))
            return false;
        if (position.Table != -1)
            throw new InvalidOperationException("Duplicate type-info row " + symbol);
        position.Table = -2;
        _pending.Add((position, initializer));
        _scheduledChars = checked(_scheduledChars + initializer.Length + 8);
        return true;
    }

    // The finalizer expression is known only after resolving the effective
    // override. Keep its real function address for reflection and isolate any
    // dynamic initialization from unrelated rows in the same translation unit.
    internal void KeepIndividual(string symbol, StringBuilder declarations)
    {
        if (!_positions.Remove(symbol, out var position))
            return;
        if (position.Table != -1)
            throw new InvalidOperationException("Late type-info layout change " + symbol);
        declarations.AppendLine($"extern const Dn2CppTypeInfo {symbol};");
    }

    internal int TakeDeferredChars()
    {
        int chars = _scheduledChars;
        _scheduledChars = 0;
        return chars;
    }

    // A row can name file-local helpers. Never carry a batch across a TU
    // boundary. Publish the exact bound for C++11 constant initialization.
    internal void FinishUnit(CppOutput output, StringBuilder declarations)
    {
        for (int first = 0; first < _pending.Count; first += RowsPerTable)
        {
            int count = Math.Min(_pending.Count - first, RowsPerTable);
            int table = _tables++;
            string symbol = SymbolPrefix + table;
            declarations.AppendLine($"extern const Dn2CppTypeInfo {symbol}[{count}];");
            var tail = output.MetadataTail;
            tail.AppendLine($"const Dn2CppTypeInfo {symbol}[{count}] = {{");
            for (int index = 0; index < count; ++index)
            {
                var (position, init) = _pending[first + index];
                position.Table = table;
                position.Row = index;
                position.Address = $"&{symbol}[{index}]";
                tail.Append("    ").Append(init).AppendLine(",");
                _placed++;
            }
            tail.AppendLine("};");
        }
        _pending.Clear();
    }

    // Delegate records live in the primary TU. Keep their sorted, unique
    // addresses even if two entries happen to have identical initializers.
    internal void PlaceDelegates(List<(string Symbol, string Initializer)> rows,
        StringBuilder definitions, StringBuilder declarations)
    {
        for (int first = 0; first < rows.Count; first += RowsPerTable)
        {
            int count = Math.Min(rows.Count - first, RowsPerTable);
            int table = first / RowsPerTable;
            string symbol = DelegatePrefix + table;
            declarations.AppendLine($"extern const Dn2CppDelegateMethodIdentity {symbol}[{count}];");
            definitions.AppendLine($"const Dn2CppDelegateMethodIdentity {symbol}[{count}] = {{");
            for (int index = 0; index < count; ++index)
            {
                var (name, init) = rows[first + index];
                _delegates.Add(name, new Position { Table = table, Row = index, Address = $"&{symbol}[{index}]" });
                definitions.Append("    ").Append(init).AppendLine(",");
            }
            definitions.AppendLine("};");
        }
    }

    internal bool Ready
    {
        get
        {
            if (_placed != _positions.Count || _pending.Count != 0 || _scheduledChars != 0)
                throw new InvalidOperationException("Incomplete type-info table layout");
            return _placed != 0 || _delegates.Count != 0;
        }
    }

    internal void WriteLayout(TextWriter writer, TextWriter delegates)
    {
        foreach (var (name, location) in _positions.OrderBy(k => k.Value.Table).ThenBy(k => k.Value.Row))
            writer.WriteLine($"{name}\t{SymbolPrefix}{location.Table}\t{location.Row}");
        foreach (var (name, location) in _delegates.OrderBy(k => k.Value.Table).ThenBy(k => k.Value.Row))
            delegates.WriteLine($"{name}\t{DelegatePrefix}{location.Table}\t{location.Row}");
    }

    // A reference can occur in a body streamed before metadata placement.
    // Lower only compiler-produced address expressions in the final source.
    // An identifier such as szcursor_ti_X is a different symbol. Text, literals
    // and comments must stay byte-for-byte identical, even for embedded source.
    private static readonly SearchValues<string> Starts = SearchValues.Create(
        new[] { "&ti_", "&dgid_", "&dgidv_", "//", "/*", "\"", "'" }, StringComparison.Ordinal);

    internal static bool HasSites(string source) =>
        source.Contains("&ti_", StringComparison.Ordinal) || source.Contains("&dgid", StringComparison.Ordinal);

    internal void WriteSource(string path, string source, bool alreadyWritten = false)
    {
        if (Ready && HasSites(source) && WriteBoundSource(path, source))
            return;
        if (!alreadyWritten)
            File.WriteAllText(path, source);
    }

    private bool WriteBoundSource(string path, string source)
    {
        // In particular, generated.h can be hundreds of MiB. Keep neither
        // another StringBuilder nor a second copy of its bound text.
        StreamWriter? result = null;
        try
        {
            WriteReferences(path, source, ref result);
            return result is not null;
        }
        finally { result?.Dispose(); }
    }

    private void WriteReferences(string path, string source, ref StreamWriter? result)
    {
        var lookup = _positions.GetAlternateLookup<ReadOnlySpan<char>>();
        var delegates = _delegates.GetAlternateLookup<ReadOnlySpan<char>>();
        int copied = 0;
        int i = 0;
        while (i < source.Length)
        {
            int next = source.AsSpan(i).IndexOfAny(Starts);
            if (next < 0)
                break;
            i += next;
            char ch = source[i];
            if (ch == '&')
            {
                int end = i + 4;
                while (end < source.Length && (char.IsAsciiLetterOrDigit(source[end]) || source[end] == '_'))
                    ++end;
                var positions = source[i + 1] == 'd' ? delegates : lookup;
                if (positions.TryGetValue(source.AsSpan(i + 1, end - i - 1), out var pos))
                {
                    result ??= new StreamWriter(path, false, new UTF8Encoding(false), 65536);
                    result.Write(source.AsSpan(copied, i - copied));
                    result.Write(pos.Address);
                    copied = end;
                }
                i = end;
            }
            else if (ch == '/')
            {
                bool line = source[i + 1] == '/';
                int end = line ? source.IndexOf('\n', i + 2) : source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                    break;
                i = end + (line ? 1 : 2);
            }
            else
            {
                ++i;
                while (i < source.Length)
                {
                    char current = source[i++];
                    if (current == ch)
                        break;
                    if (current == '\\' && i < source.Length)
                        ++i;
                }
            }
        }
        if (result is not null)
            result.Write(source.AsSpan(copied));
    }
}
