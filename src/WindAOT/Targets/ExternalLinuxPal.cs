using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Dn2Cpp;

namespace WindAOT;

// Inspect every archive member. A valid ar magic or a compatible first object
// does not establish a target ABI. CMake still links the real requested imports.
internal static class ExternalLinuxPal
{
    // The same e_machine can represent incompatible calling conventions.
    // Mirror the target rules in CheckElf.cmake before accepting a foreign PAL.
    // ARM relocatable objects normally leave the float ABI bits clear. Their
    // AEABI attributes must still be checked by the target linker. For ET_DYN
    // the same zero bits mean the base procedure-call standard (AAELF32).
    internal static bool MatchesFlags(TargetCpu cpu, uint flags, bool shared) => cpu switch
    {
        TargetCpu.Arm32 => (flags & 0xff000600) == 0x05000400 ||
            !shared && (flags & 0xff000600) == 0x05000000,
        TargetCpu.Armv5 or TargetCpu.Armv6 => (flags & 0xff000600) is 0x05000000 or 0x05000200,
        TargetCpu.Ppc64 => (flags & 3) is 0 or 1,
        TargetCpu.Ppc64le => (flags & 3) is 0 or 2,
        TargetCpu.RiscV32 or TargetCpu.RiscV64 => (flags & 0xe) == 4,
        TargetCpu.Mips32 or TargetCpu.Mips32le => (flags & 0xf060) == 0x1000,
        TargetCpu.Mips64 or TargetCpu.Mips64le => (flags & 0xf060) == 0,
        TargetCpu.LoongArch32 or TargetCpu.LoongArch64 => (flags & 7) == 3,
        _ => true
    };

    internal static void Check(string file, TargetProfile profile, IEnumerable<string>? required = null)
    {
        int machine = profile.Cpu switch
        {
            TargetCpu.X86 => 3, TargetCpu.X64 => 62, TargetCpu.Arm32 or TargetCpu.Armv5 or TargetCpu.Armv6 => 40,
            TargetCpu.Arm64 => 183, TargetCpu.Ppc32 => 20, TargetCpu.Ppc64 or TargetCpu.Ppc64le => 21,
            TargetCpu.RiscV32 or TargetCpu.RiscV64 => 243, TargetCpu.S390x => 22,
            TargetCpu.Mips32 or TargetCpu.Mips32le or TargetCpu.Mips64 or TargetCpu.Mips64le => 8,
            TargetCpu.Sh4 => 42, TargetCpu.Sparc64 => 43, TargetCpu.LoongArch32 or TargetCpu.LoongArch64 => 258,
            _ => throw new InvalidDataException($"No Linux ELF contract for {profile.ImplementationIdentifier}.")
        };
        bool big = profile.Endian == ByteOrder.Big, wide = profile.PointerBits == 64;
        int Word(ReadOnlySpan<byte> data) => big ? BinaryPrimitives.ReadUInt16BigEndian(data) :
            BinaryPrimitives.ReadUInt16LittleEndian(data);
        uint DWord(ReadOnlySpan<byte> data) => big ? BinaryPrimitives.ReadUInt32BigEndian(data) :
            BinaryPrimitives.ReadUInt32LittleEndian(data);
        InvalidDataException Invalid() => new($"Linux PAL file, symbols or ELF ABI mismatch for {profile.ImplementationIdentifier}: {file}");
        bool Elf(ReadOnlySpan<byte> member, int type) =>
            member.Length >= (wide ? 64 : 52) && member.StartsWith("\u007fELF"u8) &&
            member[4] == (wide ? 2 : 1) && member[5] == (big ? 2 : 1) && member[6] == 1 &&
            Word(member[16..]) == type && Word(member[18..]) == machine && DWord(member[20..]) == 1 &&
            MatchesFlags(profile.Cpu, DWord(member[(wide ? 48 : 36)..]), shared: type == 3);
        byte[] image = File.ReadAllBytes(file);
        var missing = new HashSet<string>(required ?? [], StringComparer.Ordinal);
        void CheckMissing()
        {
            if (missing.Count != 0)
                throw new InvalidDataException($"Missing Linux PAL export '{missing.Order(StringComparer.Ordinal).First()}' in {file}.");
        }
        if (Path.GetFileName(file) == RuntimePack.OpenSslLibrary)
        {
            missing.Add("CryptoNative_OpenSslAvailable");
            missing.Add("CryptoNative_OpenSslVersionNumber");
            if (!Elf(image, 3) || !ElfExports.Match(image, wide, big, missing) ||
                missing.Contains("CryptoNative_OpenSslAvailable") || missing.Contains("CryptoNative_OpenSslVersionNumber"))
                throw Invalid();
            CheckMissing();
            return;
        }
        string symbol = Path.GetFileName(file) switch
        {
            "libSystem.Native.a" => "SystemNative_Read",
            "libSystem.Globalization.Native.a" => "GlobalizationNative_GetICUVersion",
            "libSystem.Security.Cryptography.Native.OpenSsl.a" => "CryptoNative_OpenSslVersionNumber",
            _ => throw new InvalidDataException($"Unknown Linux PAL: {file}")
        };
        ReadOnlySpan<byte> bytes = image;
        if (!bytes.StartsWith("!<arch>\n"u8)) throw Invalid();
        bytes = bytes[8..];
        int count = 0;
        bool indexed = false;
        while (!bytes.IsEmpty)
        {
            if (bytes.Length < 60 || !bytes[58..60].SequenceEqual("\x60\n"u8) ||
                !int.TryParse(Encoding.ASCII.GetString(bytes[48..58]).TrimEnd(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int size) || size > bytes.Length - 60 - (size & 1))
                throw Invalid();
            string name = Encoding.ASCII.GetString(bytes[..16]).TrimEnd();
            var member = bytes.Slice(60, size);
            bytes = bytes[(60 + size + (size & 1))..];
            if (name == "//") continue;
            if (name is "/" or "/SYM64/")
            {
                // GNU ar's symbol count and offsets are big-endian on every CPU.
                int stride = name == "/" ? 4 : 8;
                if (member.Length < stride) throw Invalid();
                ulong entries = stride == 4 ? BinaryPrimitives.ReadUInt32BigEndian(member) :
                    BinaryPrimitives.ReadUInt64BigEndian(member);
                if (entries > (ulong)(member.Length / stride - 1)) throw Invalid();
                var strings = member.Slice(((int)entries + 1) * stride);
                for (ulong n = 0; n < entries; n++)
                {
                    int end = strings.IndexOf((byte)0);
                    if (end < 0) throw Invalid();
                    string export = Encoding.ASCII.GetString(strings[..end]);
                    indexed |= export == symbol;
                    missing.Remove(export);
                    strings = strings[(end + 1)..];
                }
                continue;
            }
            if (!Elf(member, 1)) throw Invalid();
            count++;
        }
        if (!indexed || count == 0) throw Invalid();
        CheckMissing();
    }

}

internal static class ElfExports
{
    // External providers must retain the dynamic symbol table. Validate actual
    // exported functions, not coincidental strings in code or debug sections.
    internal static bool Match(byte[] image, bool wide, bool big, HashSet<string> missing)
    {
        int U16(int i) => big ? BinaryPrimitives.ReadUInt16BigEndian(image.AsSpan(i)) :
            BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(i));
        int U32(int i) => big ? BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(i)) :
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(i));
        int Size(int i) => !wide ? U32(i) : checked((int)(big ? BinaryPrimitives.ReadUInt64BigEndian(image.AsSpan(i)) :
            BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(i))));
        int table = Size(wide ? 40 : 32), count = U16(wide ? 60 : 48), stride = wide ? 64 : 40;
        if (U16(wide ? 58 : 46) != stride || table <= 0 || table > image.Length - count * stride) return false;
        (int offset, int length) Range(int i) => (Size(i + (wide ? 24 : 16)), Size(i + (wide ? 32 : 20)));
        for (int i = 0; i < count; ++i)
        {
            int section = table + stride * i;
            if (U32(section + 4) != 11) continue; // SHT_DYNSYM
            int index = U32(section + (wide ? 40 : 24)), entry = wide ? 24 : 16;
            if ((uint)index >= count || Size(section + (wide ? 56 : 36)) != entry) return false;
            int strings = table + index * stride;
            if (U32(strings + 4) != 3) return false; // SHT_STRTAB
            var (start, size) = Range(section);
            var (names, length) = Range(strings);
            if (start < 0 || size <= 0 || start > image.Length - size || size % entry != 0 ||
                names < 0 || length <= 0 || names > image.Length - length) return false;
            for (int s = start; s < start + size; s += entry)
            {
                int info = s + (wide ? 4 : 12);
                if (image[info] is not (0x12 or 0x22) || (image[info + 1] & 3) != 0 || U16(info + 2) == 0) continue;
                int offset = U32(s);
                if ((uint)offset >= length) return false;
                var text = image.AsSpan(names + offset, length - offset);
                if (missing.Count != 0)
                {
                    int end = text.IndexOf((byte)0);
                    if (end < 0) return false;
                    missing.Remove(Encoding.ASCII.GetString(text[..end]));
                }
            }
            return true;
        }
        return false;
    }
}
