using System.Text;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private readonly struct MetadataValue
    {
        internal readonly string? Pointer;
        internal readonly ulong Encoded;
        internal readonly bool Present;
        internal readonly string? StringValue;
        internal readonly bool IsSigned;
        internal readonly long SignedNumber;

        private MetadataValue(string? pointer, ulong encoded, bool present = false, string? text = null, bool isSigned = false, long signedNumber = 0)
        {
            Pointer = pointer;
            Encoded = encoded;
            Present = present;
            StringValue = text;
            IsSigned = isSigned;
            SignedNumber = signedNumber;
        }

        internal static MetadataValue Ref(string? expression) =>
            new(expression is null or "nullptr" ? null : expression, 0);
        internal static MetadataValue Signed(long value) => new(null, unchecked((ulong)(value << 1) ^ (ulong)(value >> 63)), isSigned: true, signedNumber: value);
        internal static MetadataValue ExplicitSigned(long value) => new(null, unchecked((ulong)(value << 1) ^ (ulong)(value >> 63)), true, isSigned: true, signedNumber: value);
        internal static MetadataValue Unsigned(ulong value) => new(null, value);
        internal static MetadataValue Text(string? text) => new(null, 0, text: text);
    }

    private sealed class MetadataRow
    {
        internal readonly MetadataValue[] Values;

        internal MetadataRow(MetadataValue[] values) => Values = values;
    }

    private static string MetadataRowsKey(IReadOnlyList<MetadataRow> rows)
    {
        var key = new StringBuilder();
        foreach (MetadataRow record in rows)
        {
            MetadataValue[] row = record.Values;
            key.Append(row.Length).Append(':');
            foreach (MetadataValue value in row)
            {
                string pointer = value.Pointer ?? value.StringValue ?? "";
                key.Append(pointer.Length).Append(':').Append(pointer).Append(':').Append(value.Encoded).Append(value.Present ? '!' : ';').Append(value.StringValue is not null ? 's' : 'p');
            }
        }
        return key.ToString();
    }

    private static int MetadataMemberAttrs(int ilAttrs) =>
        ((ilAttrs & 0x10) != 0 ? 1 : 0) | ((ilAttrs & 7) == 6 ? 2 : (ilAttrs & 7) == 1 ? 4 : 0);

    private static int MetadataFieldAttrs(int ilAttrs) => MetadataMemberAttrs(ilAttrs)
        | ((ilAttrs & 0x20) != 0 ? 8 : 0) | ((ilAttrs & 0x40) != 0 ? 16 : 0);

    // A block identifies a pointer pool and optional image method and constructor
    // extents. Only blocks emitted in the same translation unit share a pool.
    private sealed class MetadataPointers(int id)
    {
        internal readonly int Id = id;
        internal readonly Dictionary<string, ulong> Indices = new(System.StringComparer.Ordinal);
        internal readonly List<string> Pointers = new();
        internal int DeferredChars;
    }

    private sealed class MetadataBlock(int id, MetadataPointers pool)
    {
        internal readonly int Id = id;
        internal readonly MetadataPointers Pool = pool;
        internal IReadOnlyList<string> Pointers => Pool.Pointers;
        internal StringBuilder? Methods, Constructors;

        internal ulong IndexOf(string reference)
        {
            if (!Pool.Indices.TryGetValue(reference, out ulong index))
            {
                index = (ulong)Pool.Pointers.Count + 1;
                Pool.Pointers.Add(reference);
                Pool.Indices.Add(reference, index);
                Pool.DeferredChars += reference.Length + "(const void*)(), ".Length;
            }
            return index;
        }
    }

    private MetadataBlock? _metadataRootBlock;
    private MetadataBlock? _metadataActiveBlock;
    private MetadataPointers? _metadataUnitPointers;
    private MetadataBlock? _metadataUnitRows;
    private readonly List<MetadataBlock> _metadataUnitMembers = new();
    private readonly StringBuilder _metadataMemberDeclarations = new();
    private readonly StringBuilder _typeTableDeclarations = new();
    private readonly StringBuilder _metadataPrivateCtorDeclarations = new();
    private MetadataExtent _metadataOwnerExtents;
    private bool _shareMetadataPointers;
    private readonly List<int> _metadataPointerIds = new();
    private readonly Dictionary<ulong, int> _metadataPresenceIds = new();
    private readonly List<ulong> _metadataPresenceMasks = new();
    // Storage labels are internal to one generated program. Their addresses,
    // emitted order and logical metadata keys must stay distinct. Use a single
    // deterministic sequence across translation units, including file-local
    // labels that can occur inside the key of a global initializer pool.
    private int _metadataStorageId;
    private string StorageLabel(string prefix) => prefix + _metadataStorageId++;
    private bool _metadataBlockOpen;
    private bool _metadataNativeRows;
    private readonly List<(string Symbol, int Size)> _metadataMethodRanges = new();
    private readonly List<(string Symbol, int Size)> _metadataCtorRanges = new();
    private readonly Dictionary<string, (string Storage, string[] Rows)> _metadataRecordAddresses = new(System.StringComparer.Ordinal);

    private string MetadataStorage(string prefix, string symbol)
    {
        if (_hotUpdateBase) return prefix + symbol;
        // The pointer-width alternatives of one table are mutually exclusive
        // definitions of the same symbol. References can follow the #endif.
        return _metadataRecordAddresses.TryGetValue(symbol, out var previous)
            && previous.Storage.StartsWith(prefix, StringComparison.Ordinal)
            ? previous.Storage : StorageLabel(prefix);
    }

    private MetadataBlock NewMetadataBlock(bool sharePointers = false)
    {
        int id = _metadataPointerIds.Count;
        var pool = sharePointers ? _metadataUnitPointers ??= new MetadataPointers(id) : new MetadataPointers(id);
        _metadataPointerIds.Add(pool.Id);
        _metadataMethodRanges.Add(("nullptr", 0));
        _metadataCtorRanges.Add(("nullptr", 0));
        return new MetadataBlock(id, pool);
    }

    private MetadataBlock RootMetadataBlock => _metadataRootBlock ??= NewMetadataBlock();

    private void BeginMetadataBlock(bool native, bool sharePointers = false)
    {
        if (_metadataBlockOpen)
            throw new InvalidOperationException("Nested metadata blocks.");
        _metadataBlockOpen = true;
        _metadataOwnerExtents = MetadataExtent.None;
        _metadataNativeRows = native || !_c.CompressMetadata;
        _shareMetadataPointers = sharePointers && !_hotUpdateBase;
    }

    private int EndMetadataBlock(StringBuilder sb)
    {
        if (!_metadataBlockOpen)
            throw new InvalidOperationException("No active metadata block.");
        int deferredChars = 0;
        if (_shareMetadataPointers && _metadataUnitPointers is { } pool)
        {
            deferredChars = pool.DeferredChars;
            pool.DeferredChars = 0;
        }
        else if (_metadataActiveBlock is { } block)
            EmitMetadataPointers(sb, block.Pool);
        _metadataActiveBlock = null;
        _metadataBlockOpen = false;
        _metadataNativeRows = false;
        _shareMetadataPointers = false;
        return deferredChars;
    }

    private void FinishMetadataUnit(CppOutput output)
    {
        _typeInfoTables?.FinishUnit(output, _typeTableDeclarations);
        if (_metadataUnitPointers is not { } pool)
            return;
        void FinishArray(StringBuilder? contents, (string Symbol, int Size) range)
        {
            if (contents is null)
                return;
            // MSVC needs the bound before it can evaluate a constexpr handle
            // into this array, even when the offset is just the tag byte.
            _metadataMemberDeclarations.AppendLine($"extern const uint8_t {range.Symbol}[{range.Size}];");
            output.MetadataTail.Append(contents).AppendLine("};");
        }
        foreach (var block in _metadataUnitMembers)
        {
            FinishArray(block.Methods, _metadataMethodRanges[block.Id]);
            FinishArray(block.Constructors, _metadataCtorRanges[block.Id]);
        }
        _metadataUnitMembers.Clear();
        _metadataUnitRows = null;
        // Private symbols for every contributing block are visible here.
        // Only the primary unit's block directory references this array.
        output.Data.AppendLine($"extern const void* const md_ptr_{pool.Id}[];");
        EmitMetadataPointers(output.MetadataTail, pool);
        _metadataUnitPointers = null;
    }

    private void EmitMetadataPointers(StringBuilder sb, MetadataPointers block)
    {
        string symbol = "md_ptr_" + block.Id;
        if (_hotUpdateBase)
            _metadataHeader.AppendLine($"extern const void* const {symbol}[];");
        var values = new List<string>();
        foreach (string pointer in block.Pointers)
            values.Add("(const void*)(" + pointer + ")");
        // The live image root makes the codec ABI check survive linker dead stripping.
        // Append after all indexed entries so their original ids do not move.
        if (block.Id == 0)
            values.Add("&dn2cpp_metadata_row_layout_v18");
        if (values.Count == 0)
            values.Add("nullptr");
        sb.AppendLine($"extern const void* const {symbol}[] = {{ {string.Join(", ", values)} }};");
    }

    private void FinishMetadataEncoding(CppOutput output)
    {
        var sb = output.Data;
        _ = RootMetadataBlock;
        if (_typeTableDeclarations.Length != 0)
        {
            // The prefix precedes the header's usual visibility block. Preserve
            // hidden linkage at the declaration as well as the definition.
            BeginHiddenDeclarations(_metadataMemberDeclarations);
            _metadataMemberDeclarations.Append(_typeTableDeclarations);
            EndHiddenDeclarations(_metadataMemberDeclarations);
        }
        if (_metadataMemberDeclarations.Length != 0)
            InsertMetadataDeclarations(_metadataMemberDeclarations);
        FinishMetadataStrings(output);
        EmitMetadataPointers(sb, RootMetadataBlock.Pool);
        sb.Append(_metadataPrivateCtorDeclarations);
        sb.AppendLine("const void* const dn2cpp_metadata_blocks[] = {");
        foreach (int id in _metadataPointerIds)
            sb.AppendLine($"    md_ptr_{id},");
        sb.AppendLine("};");
        sb.AppendLine($"const std::size_t dn2cpp_metadata_block_count = {_metadataPointerIds.Count};");
        EmitMetadataImage(sb);
    }

    // Each group indexes the actually present method/constructor extents of 16
    // blocks. Taking a rank in its mask locates a block's ranges in O(1), without
    // per-block range pointers or any dependence on linker symbol ordering.
    private void EmitMetadataImage(StringBuilder sb)
    {
        var groups = new StringBuilder();
        var extents = new StringBuilder();
        uint count = 0, mask = 0, first = 0;
        for (int i = 0; i < _metadataPointerIds.Count; i++)
        {
            int shift = 2 * (i % 16);
            var method = _metadataMethodRanges[i];
            var ctor = _metadataCtorRanges[i];
            if (method.Size != 0)
            {
                mask |= 1u << shift;
                extents.AppendLine($"    {{ {method.Symbol}, {method.Size} }},");
                count++;
            }
            if (ctor.Size != 0)
            {
                mask |= 2u << shift;
                extents.AppendLine($"    {{ {ctor.Symbol}, {ctor.Size} }},");
                count++;
            }
            if (i % 16 == 15 || i == _metadataPointerIds.Count - 1)
            {
                groups.AppendLine($"    {{ {first}u, {mask}u }},");
                first = count;
                mask = 0;
            }
        }
        if (count != 0)
        {
            sb.AppendLine("static const Dn2CppMetadataExtentGroup md_extent_groups[] = {");
            sb.Append(groups).AppendLine("};");
            sb.AppendLine("static const Dn2CppMetadataExtent md_extents[] = {");
            sb.Append(extents).AppendLine("};");
        }
        if (_metadataPresenceMasks.Count != 0)
        {
            sb.AppendLine("static const uint64_t md_presence_masks[] = {");
            foreach (ulong bits in _metadataPresenceMasks)
                sb.AppendLine($"    {bits}ULL,");
            sb.AppendLine("};");
        }
        string runs = EmitMethodRuns(sb);
        sb.AppendLine("const Dn2CppMetadataImage dn2cpp_metadata_image = { "
            + (_metadataHasPackedText ? "&md_image_text" : "nullptr") + ", "
            + (count != 0 ? "md_extent_groups, md_extents" : "nullptr, nullptr") + ", "
            + (_metadataPresenceMasks.Count != 0 ? $"md_presence_masks, {_metadataPresenceMasks.Count}" : "nullptr, 0")
            + ", " + runs + " };");
    }

    private string MetadataPointer(string expression)
    {
        if (_metadataRecordAddresses.TryGetValue(expression, out var table))
            return table.Rows[0];
        return expression;
    }

    private static void WriteMetadataUnsigned(List<byte> output, ulong value)
    {
        do
        {
            byte part = (byte)(value & 0x7f);
            value >>= 7;
            output.Add((byte)(part | (value != 0 ? 0x80 : 0)));
        } while (value != 0);
    }

    private static int MetadataUnsignedLength(ulong value)
    {
        int length = 1;
        while (value >= 0x80)
        {
            value >>= 7;
            length++;
        }
        return length;
    }

    [Flags]
    private enum MetadataExtent { None = 0, Methods = 1, Constructors = 2 }

    private MetadataBlock MetadataBlockForTable(bool useRootBlock, MetadataExtent extent)
    {
        // Allocate the root first even when the first table belongs to a split unit.
        var root = RootMetadataBlock;
        if (useRootBlock || !_metadataBlockOpen)
            return root;
        if (!_shareMetadataPointers)
            return _metadataActiveBlock ??= NewMetadataBlock();
        // Only registered members can publish invoke plans. In particular, keep
        // auxiliary method rows out of both member arrays and their block.
        if (extent == MetadataExtent.None)
            return _metadataUnitRows ??= NewMetadataBlock(true);
        if ((_metadataOwnerExtents & extent) != 0)
            throw new InvalidOperationException("An owner can emit only one table of each member kind.");
        _metadataOwnerExtents |= extent;

        // Roll between complete tables. Even an oversized table stays contiguous
        // so indexed lookup and cursors always follow the original row lengths.
        if (_metadataUnitMembers.Count != 0)
        {
            var last = _metadataUnitMembers[^1];
            if ((long)_metadataMethodRanges[last.Id].Size + _metadataCtorRanges[last.Id].Size < 64 * 1024)
                return last;
        }
        var block = NewMetadataBlock(true);
        _metadataUnitMembers.Add(block);
        return block;
    }

    private void EmitMetadataTable(StringBuilder sb, string rowType, string symbol,
        IReadOnlyList<MetadataRow> rows, bool external = false, bool? native = null,
        bool shareMethodShape = false, bool useRootBlock = false, MetadataExtent extent = MetadataExtent.None,
        bool rawReferencesOnly = false)
    {
        if (rows.Count == 0)
            throw new InvalidOperationException("An empty metadata table has no address.");
        if (!_c.CompressMetadata || (native ?? _metadataNativeRows))
        {
            EmitNativeMetadataTable(sb, rowType, symbol, rows, external);
            return;
        }
        // An owner that emits only shared or native rows needs no registry slot.
        MetadataBlock block = MetadataBlockForTable(useRootBlock, extent);
        var ranges = extent switch
        {
            MetadataExtent.Methods => _metadataMethodRanges,
            MetadataExtent.Constructors => _metadataCtorRanges,
            _ => null,
        };
        bool poolRecords = _shareMetadataPointers && !useRootBlock && ranges is not null;
        int offset = ranges is null ? 0 : ranges[block.Id].Size;
        if (offset != 0 && !poolRecords)
            throw new InvalidOperationException("A metadata block owns one method table and one constructor table.");
        var bytes = new List<byte>();
        var addresses = new string[rows.Count];
        string recordSymbol = offset == 0 ? MetadataStorage("md_record_", symbol) : ranges![block.Id].Symbol;
        var draft = poolRecords && extent == MetadataExtent.Methods && shareMethodShape
            && rowType == "Dn2CppMethodInfo" && rows.Count is >= 32 and <= ushort.MaxValue
            ? new MethodRunDraft(rows.Count, block.Pool.Id) : null;
        var token = DefinitionTokenColumn(rowType);
        for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            MetadataValue[] row = rows[rowIndex].Values;
            if (row.Length > 64)
                throw new InvalidOperationException("Metadata schema exceeds its presence mask.");
            if (draft is null)
                addresses[rowIndex] = recordSymbol + " + " + checked(offset + bytes.Count) + " + 1";
            else
                draft.Offsets[rowIndex] = checked(offset + bytes.Count);
            int shape = shareMethodShape ? InternRepeatedMethodShape(row) : -1;
            ulong presence = 0;
            var payload = new List<byte>();
            for (int field = 0; field < row.Length; field++)
            {
                MetadataValue value = row[field];
                if (shape >= 0 && (MethodShapeFields & (1UL << field)) != 0)
                {
                    if (field == (int)MethodColumn.MetadataToken)
                    {
                        presence |= 1UL << field;
                        WriteMetadataUnsigned(payload, (ulong)shape * 2 + 1);
                    }
                    continue;
                }
                if (rowType == "Dn2CppFieldInfo" && field == 3)
                {
                    int ilAttrs = (int)((long)(row[8].Encoded >> 1) ^ -((long)row[8].Encoded & 1));
                    if (value.Encoded == MetadataValue.Signed(MetadataFieldAttrs(ilAttrs)).Encoded)
                        continue;
                }
                if (rowType == "Dn2CppMethodInfo" && field == (int)MethodColumn.Attrs)
                {
                    int ilAttrs = (int)row[(int)MethodColumn.IlAttrs].SignedNumber;
                    int derived = MetadataMemberAttrs(ilAttrs) | ((ilAttrs & 0x800) != 0 ? 0x20 : 0)
                        | (row[(int)MethodColumn.GenericParamCount].Encoded != 0 ? 0x40 : 0);
                    if (value.Encoded == MetadataValue.Signed(derived).Encoded)
                        continue;
                }
                ulong encoded = value.Encoded;
                if (value.StringValue is { } text)
                {
                    _metadataHasPackedText = true;
                    encoded = 1UL + (ulong)InternMetadataNameId(text);
                }
                else if (value.Pointer is { } reference)
                {
                    encoded = block.IndexOf(MetadataPointer(reference));
                }
                else if ((field == token.Column || rowType == "Dn2CppMethodInfo" && field == (int)MethodColumn.GvmRootToken)
                    && value.SignedNumber > 0 && (value.SignedNumber & 0x00ffffff) != 0)
                {
                    // The table number is implicit in a definition column.
                    // XOR also round trips nonstandard high bytes. Keep nil
                    // tokens unchanged and preserve the low method-shape bit.
                    encoded = MetadataValue.Signed(value.SignedNumber ^ token.Table).Encoded;
                }
                if (encoded == 0 && !value.Present)
                    continue;
                presence |= 1UL << field;
                WriteMetadataUnsigned(payload, encoded);
            }
            // Presence describes column positions only. A shared mask does not
            // change the row schema, pointer pool or handle identity.
            if (!_metadataPresenceIds.TryGetValue(presence, out int maskId))
            {
                maskId = _metadataPresenceMasks.Count;
                _metadataPresenceIds.Add(presence, maskId);
                _metadataPresenceMasks.Add(presence);
            }
            int bodyLength = MetadataUnsignedLength((ulong)block.Id) + MetadataUnsignedLength((ulong)maskId) + payload.Count;
            int totalLength = bodyLength + 1;
            while (true)
            {
                int next = bodyLength + MetadataUnsignedLength((ulong)totalLength);
                next += next & 1;
                if (next == totalLength)
                    break;
                totalLength = next;
            }
            int start = bytes.Count;
            WriteMetadataUnsigned(bytes, (ulong)block.Id);
            WriteMetadataUnsigned(bytes, (ulong)totalLength);
            WriteMetadataUnsigned(bytes, (ulong)maskId);
            bytes.AddRange(payload);
            while (bytes.Count - start < totalLength)
                bytes.Add(0);
            var decoded = ValidateMetadataRow(rowType, symbol, rowIndex, row, block, bytes, start);
            draft?.Observe(rowIndex, shape, presence, decoded, block.Pointers.Count);
        }
        if (draft is not null)
        {
            TryWriteMethodRun(draft, block, recordSymbol, offset, bytes);
            for (int i = 0; i < rows.Count; i++)
                addresses[i] = recordSymbol + " + " + draft.Offsets[i] + " + 1";
        }
        _metadataRecordAddresses[symbol] = (recordSymbol, addresses);
        if (ranges is not null)
            ranges[block.Id] = (recordSymbol, checked(offset + bytes.Count));
        if (poolRecords)
        {
            // Keep distinct addresses even when two owners emit identical bytes.
            // Whole rows are already even-sized and need no inter-table padding.
            var array = extent == MetadataExtent.Methods
                ? block.Methods ??= new StringBuilder()
                : block.Constructors ??= new StringBuilder();
            int start = array.Length;
            if (offset == 0)
                array.AppendLine($"alignas(2) extern const uint8_t {recordSymbol}[] = {{");
            AppendMetadataBytes(array, bytes);
            array.AppendLine(",");
            block.Pool.DeferredChars += array.Length - start;
        }
        else
        {
            if (external || extent == MetadataExtent.Constructors)
                (external ? _metadataHeader : _metadataPrivateCtorDeclarations)
                    .AppendLine($"extern const uint8_t {recordSymbol}[{bytes.Count}];");
            sb.Append($"alignas(2) {(external || ranges is not null ? "extern" : "static")} const uint8_t {recordSymbol}[] = {{ ");
            AppendMetadataBytes(sb, bytes);
            sb.AppendLine(" };");
        }
        // A packed parent stores an address from MetadataPointer. A type's
        // reflection data also uses the raw record handle directly.
        // Keep names that other backends and patch imports can address.
        if (_hotUpdateBase || _backend is not ConsoleBackend
            || !rawReferencesOnly && rowType != "Dn2CppTypeReflection")
        {
            string address = offset == 0 ? recordSymbol : recordSymbol + " + " + offset;
            (external ? _metadataHeader : sb).AppendLine($"DN2CPP_MAYBE_UNUSED static constexpr auto {symbol} = Dn2CppMetadataTable<{rowType}>::from_static({address});");
        }
    }

    private static void AppendMetadataBytes(StringBuilder sb, List<byte> bytes)
    {
        for (int i = 0; i < bytes.Count; i++)
        {
            if (i != 0) sb.Append(',');
            sb.Append(bytes[i]);
        }
    }

    private void EmitNativeMetadataTable(StringBuilder sb, string rowType, string symbol,
        IReadOnlyList<MetadataRow> rows, bool external)
    {
        string recordSymbol = MetadataStorage("md_native_", symbol);
        var addresses = new string[rows.Count];
        if (external)
            _metadataHeader.AppendLine($"extern const {rowType} {recordSymbol}[{rows.Count}];");
        sb.AppendLine($"{(external ? "extern" : "static")} const {rowType} {recordSymbol}[] = {{");
        for (int i = 0; i < rows.Count; i++)
        {
            addresses[i] = recordSymbol + " + " + i;
            var row = rows[i].Values;
            int count = row.Length;
            bool method = rowType == "Dn2CppMethodInfo";
            // Native method records are aggregates. Omitted trailing members
            // are value-initialized, including null attribute tables.
            if (method)
                while (count > 0 && row[count - 1] is { Pointer: null, StringValue: null, Encoded: 0, Present: false })
                    count--;
            var fields = new List<string>(count);
            for (int field = 0; field < count; field++)
            {
                var value = row[field];
                string expression;
                if (method && (MethodColumn)field is MethodColumn.Parameters or MethodColumn.CustomAttrs or MethodColumn.ReturnCustomAttrs)
                {
                    // Name the original tagged or native address without a
                    // temporary typed table object in the static initializer.
                    expression = value.Pointer is { } handle ? "{ " + MetadataPointer(handle) + " }" : "{}";
                }
                else if (value.StringValue is { } text)
                    expression = InternMetadataName(text);
                else if (value.Pointer is { } pointer)
                    expression = (rowType == "Dn2CppPropInfo" && field is 3 or 4)
                        || (rowType == "Dn2CppEventInfo" && field is 3 or 4 or 5)
                        ? $"Dn2CppMetadataHandle<Dn2CppMethodInfo>::from_raw({pointer})"
                        : pointer;
                else if (value.IsSigned)
                    expression = value.SignedNumber == long.MinValue
                        ? "(-9223372036854775807LL - 1)" : value.SignedNumber + "LL";
                else
                    expression = value.Encoded == 0 ? "0" : value.Encoded + "ULL";
                fields.Add(expression);
            }
            sb.AppendLine("    { " + string.Join(", ", fields) + " },");
        }
        sb.AppendLine("};");
        _metadataRecordAddresses[symbol] = (recordSymbol, addresses);
        (external ? _metadataHeader : sb).AppendLine($"DN2CPP_MAYBE_UNUSED static constexpr Dn2CppMetadataTable<{rowType}> {symbol}{{ {recordSymbol} }};");
    }

    private string MetadataTableKey(IReadOnlyList<MetadataRow> rows) =>
        (!_c.CompressMetadata || _metadataNativeRows ? "native:" : "packed:") + MetadataRowsKey(rows);

    private string MetadataRowAddress(string symbol, int row) => _metadataRecordAddresses[symbol].Rows[row];
}
