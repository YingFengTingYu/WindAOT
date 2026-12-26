using System.Buffers.Binary;
using System.Reflection.PortableExecutable;

namespace WindAOT;

// Win32 application resources are data in the PE directory, independent of
// the CLI resources accessed by Assembly.GetManifestResourceStream.
internal sealed record WindowsResources(byte[] Data, bool Manifest, int Count)
{
    internal const string FileName = "application.res";
    private const ushort Icon = 3, IconGroup = 14, Version = 16, AppManifest = 24;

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
        IEnumerable<(ushort Id, int Offset)> Entries(int start, bool branch)
        {
            if (start < 0 || start > data.Length - 16)
                throw new BadImageFormatException("Truncated PE resource table.");
            int names = Word(start + 12), ids = Word(start + 14);
            if (names + ids > (data.Length - start - 16) / 8)
                throw new BadImageFormatException("Truncated PE resource entries.");
            for (int i = names; i < names + ids; ++i)
            {
                int item = start + 16 + i * 8;
                uint id = DWord(item), child = DWord(item + 4);
                if (id > ushort.MaxValue || (child >= 0x80000000u) != branch)
                    throw new BadImageFormatException("Unexpected PE resource identifier or depth.");
                yield return ((ushort)id, (int)(child & 0x7fffffffu));
            }
        }

        using var sink = new MemoryStream();
        using var writer = new BinaryWriter(sink);
        // RES starts with a zero-length header. Every following record has
        // two numeric identifiers and starts on a four-byte boundary.
        void Header(int size, ushort type, ushort id, ushort language, ushort flags)
        {
            writer.Write(size);
            writer.Write(32);
            writer.Write(ushort.MaxValue);
            writer.Write(type);
            writer.Write(ushort.MaxValue);
            writer.Write(id);
            writer.Write(0);
            writer.Write(flags);
            writer.Write(language);
            writer.Write(0);
            writer.Write(0);
        }
        Header(0, 0, 0, 0, 0);
        bool manifest = false;
        int count = 0;
        foreach (var type in Entries(0, true))
        {
            if (type.Id is not (Icon or IconGroup or Version or AppManifest)) continue;
            foreach (var item in Entries(type.Offset, true))
            foreach (var lang in Entries(item.Offset, false))
            {
                if (lang.Offset > data.Length - 16)
                    throw new BadImageFormatException("Truncated PE resource leaf.");
                long offset = (long)DWord(lang.Offset) - directory.RelativeVirtualAddress;
                uint size = DWord(lang.Offset + 4);
                if (offset < 0 || offset + size > data.Length)
                    throw new BadImageFormatException("Resource data lies outside the PE resource section.");
                if (size == 0) continue;
                Header((int)size, type.Id, item.Id, lang.Id, type.Id switch
                {
                    Icon => 0x1010,
                    IconGroup => 0x1030,
                    _ => 0x0030
                });
                writer.Write(data.AsSpan((int)offset, (int)size));
                while ((sink.Position & 3) != 0) writer.Write((byte)0);
                manifest |= type.Id == AppManifest && item.Id == 1;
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
            set_source_files_properties("${res_obj}" PROPERTIES EXTERNAL_OBJECT TRUE GENERATED TRUE)
            target_sources(program PRIVATE "${res_obj}")
        endif()
        """ + "\n";
}
