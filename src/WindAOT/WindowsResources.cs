using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace WindAOT;

// Win32 application resources are data in the PE directory, independent of
// the CLI resources accessed by Assembly.GetManifestResourceStream.
internal sealed record WindowsResources(byte[] Data, bool Manifest, int Count)
{
    internal const string FileName = "application.res";
    private const ushort Icon = 3, IconGroup = 14, AppManifest = 24;

    // A PE string is length-prefixed. RES uses a UTF-16 terminator instead.
    // Keep the original code units so names are independent of the host locale.
    private readonly record struct Identifier(ushort Ordinal, ReadOnlyMemory<byte>? Name = null)
    {
        internal int Size => Name is { } text ? text.Length + 2 : 4;

        internal void Write(BinaryWriter writer)
        {
            if (Name is { } text)
            {
                writer.Write(text.Span);
                writer.Write((ushort)0);
            }
            else
            {
                writer.Write(ushort.MaxValue);
                writer.Write(Ordinal);
            }
        }
    }

    internal static WindowsResources? Read(string path)
    {
        using var input = File.OpenRead(path);
        using var pe = new PEReader(input);
        var directory = pe.PEHeaders.PEHeader?.ResourceTableDirectory ?? default;
        if (directory.Size == 0) return null;
        var block = pe.GetSectionData(directory.RelativeVirtualAddress);
        if (directory.Size < 16 || directory.Size > block.Length)
            throw new BadImageFormatException("Invalid PE resource directory.");
        var data = block.GetContent(0, directory.Size);

        // The three levels in an IMAGE_RESOURCE_DIRECTORY are type, name
        // and language. Offsets in the tree are relative to its root. Only
        // the data leaf contains a virtual address.
        ushort Word(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
        uint DWord(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        Identifier Named(int offset)
        {
            if (offset > data.Length - 2)
                throw new BadImageFormatException("Truncated PE resource name.");
            int length = Word(offset) * 2;
            offset += 2;
            if (length > data.Length - offset)
                throw new BadImageFormatException("Truncated PE resource name.");
            for (int i = 0; i < length; i += 2)
            {
                ushort ch = Word(offset + i);
                if (ch == 0 || (i == 0 && ch == ushort.MaxValue))
                    throw new BadImageFormatException("PE resource name cannot be represented in RES.");
            }
            return new Identifier(0, data.AsMemory().Slice(offset, length));
        }
        IEnumerable<(Identifier Id, int Offset)> Entries(int start, bool branch)
        {
            if (start < 0 || start > data.Length - 16)
                throw new BadImageFormatException("Truncated PE resource table.");
            int names = Word(start + 12), ids = Word(start + 14);
            if (names + ids > (data.Length - start - 16) / 8)
                throw new BadImageFormatException("Truncated PE resource entries.");
            for (int i = 0; i < names + ids; ++i)
            {
                int item = start + 16 + i * 8;
                uint id = DWord(item), child = DWord(item + 4);
                bool named = (id & 0x80000000u) != 0;
                if (named != (i < names) || (named ? !branch : id > ushort.MaxValue) ||
                    (child >= 0x80000000u) != branch)
                    throw new BadImageFormatException("Unexpected PE resource identifier or depth.");
                yield return (named ? Named((int)(id & 0x7fffffffu)) : new Identifier((ushort)id),
                    (int)(child & 0x7fffffffu));
            }
        }

        using var sink = new MemoryStream();
        using var writer = new BinaryWriter(sink);
        void Align()
        {
            while ((sink.Position & 3) != 0) writer.Write((byte)0);
        }
        // Both the fixed fields after the identifiers and the next record
        // must start on a four-byte boundary.
        void Header(int size, Identifier type, Identifier id, ushort language, ushort flags)
        {
            writer.Write(size);
            writer.Write(24 + ((type.Size + id.Size + 3) & ~3));
            type.Write(writer);
            id.Write(writer);
            Align();
            writer.Write(0);
            writer.Write(flags);
            writer.Write(language);
            writer.Write(0);
            writer.Write(0);
        }
        Header(0, default, default, 0, 0);
        bool manifest = false;
        int count = 0;
        foreach (var type in Entries(0, true))
        {
            foreach (var item in Entries(type.Offset, true))
            foreach (var lang in Entries(item.Offset, false))
            {
                if (lang.Offset > data.Length - 16)
                    throw new BadImageFormatException("Truncated PE resource leaf.");
                uint rva = DWord(lang.Offset);
                uint size = DWord(lang.Offset + 4);
                if (rva > int.MaxValue || size > int.MaxValue)
                    throw new BadImageFormatException("Invalid PE resource data location.");
                Header((int)size, type.Id, item.Id, lang.Id.Ordinal, type.Id.Ordinal switch
                {
                    Icon => 0x1010,
                    IconGroup => 0x1030,
                    _ => 0x0030
                });
                if (size != 0)
                {
                    var payload = pe.GetSectionData((int)rva);
                    if (size > payload.Length)
                        throw new BadImageFormatException("Truncated PE resource data.");
                    writer.Write(payload.GetContent(0, (int)size).AsSpan());
                }
                Align();
                manifest |= type.Id.Ordinal == AppManifest && item.Id.Ordinal == 1;
                count++;
            }
        }
        return count == 0 ? null : new WindowsResources(sink.ToArray(), manifest, count);
    }

    internal string CMake => $$"""
        set(app_res "${CMAKE_CURRENT_SOURCE_DIR}/application.res")
        if(MSVC)
            target_link_libraries(program PRIVATE "${app_res}")
            {{(Manifest ? "target_link_options(program PRIVATE /MANIFEST:NO)" : "")}}
        elseif(MINGW)
            enable_language(RC)
            set(res_obj "${CMAKE_CURRENT_BINARY_DIR}/application.res.obj")
            add_custom_command(OUTPUT "${res_obj}"
                COMMAND "${CMAKE_RC_COMPILER}" -J res -O coff -i "${app_res}" -o "${res_obj}"
                DEPENDS "${app_res}" VERBATIM)
            # program belongs to the runtime subdirectory. A generator such
            # as Ninja needs a consumer of this rule in its own directory.
            add_custom_target(windaot_resources DEPENDS "${res_obj}")
            add_dependencies(program windaot_resources)
            set_source_files_properties("${res_obj}" PROPERTIES EXTERNAL_OBJECT TRUE GENERATED TRUE)
            target_sources(program PRIVATE "${res_obj}")
        endif()
        """ + "\n";
}
