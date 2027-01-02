using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Dn2Cpp;

namespace WindAOT;

// A fat table identifies CPUs, not platforms. Inspect the load commands of
// every member even if the final application might never pull that member
// out of the archive. This also protects a static export before any link.
internal static class AppleStaticArchive
{
    internal static void Validate(string file, TargetProfile profile)
    {
        var data = SelectSlice(File.ReadAllBytes(file), file, profile);
        Version minimum = ReadSlice(data, file, profile);
        if (minimum > AppleTarget.VersionNumber(profile.MinOS!, "--min-os"))
            throw new InvalidDataException($"{file} requires --min-os {minimum} or later for {profile.ImplementationIdentifier}.");
    }

    internal static ReadOnlySpan<byte> SelectSlice(ReadOnlySpan<byte> data, string file, TargetProfile profile)
    {
        if (data.Length < 8 || data[..4] is not [0xca, 0xfe, 0xba, 0xbe or 0xbf]) return data;
        bool wide = data[3] == 0xbf;
        int stride = wide ? 32 : 20;
        long count = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        InvalidDataException Invalid() => new($"Expected one {profile.Apple!.NativeArchitecture} slice in {file}.");
        if (count > (data.Length - 8) / stride) throw Invalid();
        var (type, subtype) = Cpu(profile.Cpu);
        ReadOnlySpan<byte> result = default;
        for (int i = 0; i < count; ++i)
        {
            var row = data.Slice(8 + i * stride, stride);
            if (BinaryPrimitives.ReadInt32BigEndian(row) != type ||
                BinaryPrimitives.ReadInt32BigEndian(row[4..]) != subtype) continue;
            ulong offset = wide ? BinaryPrimitives.ReadUInt64BigEndian(row[8..]) : BinaryPrimitives.ReadUInt32BigEndian(row[8..]);
            ulong size = wide ? BinaryPrimitives.ReadUInt64BigEndian(row[16..]) : BinaryPrimitives.ReadUInt32BigEndian(row[12..]);
            if (!result.IsEmpty || offset < (ulong)(8 + stride * count) || offset > (ulong)data.Length ||
                size == 0 || size > (ulong)data.Length - offset) throw Invalid();
            result = data.Slice((int)offset, (int)size);
        }
        if (result.IsEmpty) throw Invalid();
        return result;
    }

    // The locked PAL contract accepts only a thin archive and also asks
    // for strong definitions and unresolved minipal imports.
    internal static Version ReadSlice(ReadOnlySpan<byte> data, string file, TargetProfile profile,
        HashSet<string>? symbols = null, HashSet<string>? imports = null)
    {
        var target = profile.Apple ?? throw new ArgumentException("Expected an Apple target.");
        uint minimum = 0;
        InvalidDataException Invalid() => new($"Apple static archive or Mach-O ABI mismatch for {profile.ImplementationIdentifier}: {file}");
        if (!data.StartsWith("!<arch>\n"u8)) throw Invalid();
        data = data[8..];
        bool first = true;
        while (!data.IsEmpty)
        {
            if (data.Length < 60 || !data[58..60].SequenceEqual("\x60\n"u8) ||
                !int.TryParse(data[48..58], NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int size)
                || size > data.Length - 60 - (size & 1)) throw Invalid();
            string name = Encoding.ASCII.GetString(data[..16]).TrimEnd();
            var member = data.Slice(60, size);
            data = data[(60 + size + (size & 1))..];
            if (name.StartsWith("#1/", StringComparison.Ordinal))
            {
                if (!int.TryParse(name.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out int length)
                    || length == 0 || length > size) throw Invalid();
                name = Encoding.ASCII.GetString(member[..length]).TrimEnd('\0');
                member = member[length..];
            }
            if (first && name is "__.SYMDEF" or "__.SYMDEF SORTED" or "__.SYMDEF_64" or "__.SYMDEF_64 SORTED")
            {
                first = false;
                continue;
            }
            first = false;
            uint version = InspectImage(member, profile.Cpu, target.MachPlatform, 1, symbols, imports, null);
            if (version == 0) throw Invalid();
            minimum = Math.Max(version, minimum);
        }
        if (minimum == 0) throw Invalid();
        return Deployment(minimum);
    }

    internal delegate void LoadCommand(uint kind, ReadOnlySpan<byte> command);

    // The same Mach-O platform and deployment checks apply to every member
    // of an archive (MH_OBJECT) and the image in a dynamic framework (MH_DYLIB).
    internal static Version InspectDylib(ReadOnlySpan<byte> data, string file, TargetProfile profile, LoadCommand inspect)
    {
        uint version = InspectImage(data, profile.Cpu, profile.Apple!.MachPlatform, 6, null, null, inspect);
        if (version == 0)
            throw new InvalidDataException($"Expected an MH_DYLIB image for {profile.ImplementationIdentifier}: {file}.");
        return Deployment(version);
    }

    private static Version Deployment(uint value) =>
        new((int)(value >> 16), (int)(value >> 8 & 255), (int)(value & 255));

    private static (int Type, int Subtype) Cpu(TargetCpu cpu) => cpu switch
    {
        TargetCpu.X86 => (7, 3), TargetCpu.X64 => (0x01000007, 3),
        TargetCpu.Armv6 => (12, 6), TargetCpu.Arm32 => (12, 9),
        TargetCpu.Arm64 => (0x0100000c, 0),
        // CPU_ARCH_ABI64_32 uses a 32-bit Mach header and nlist, not nlist_64.
        TargetCpu.Arm64_32 => (0x0200000c, 1), TargetCpu.Armv7k => (12, 12),
        _ => throw new InvalidDataException($"Unsupported Mach-O CPU {cpu}.")
    };

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static uint InspectImage(ReadOnlySpan<byte> member, TargetCpu cpu, int platform, uint fileType,
        HashSet<string>? symbols, HashSet<string>? imports, LoadCommand? inspect)
    {
        var (type, subtype) = Cpu(cpu);
        bool wide = (type & 0x01000000) != 0;
        int header = wide ? 32 : 28;
        if (member.Length < header || U32(member, 0) != (wide ? 0xfeedfacf : 0xfeedface) ||
            U32(member, 4) != type || U32(member, 8) != subtype || U32(member, 12) != fileType ||
            U32(member, 20) > member.Length - header) return 0;
        var commands = member.Slice(header, (int)U32(member, 20));
        uint minimum = 0;
        for (uint i = 0; i < U32(member, 16); i++)
        {
            if (commands.Length < 8) return 0;
            uint length = U32(commands, 4);
            if (length < 8 || length > commands.Length || length % (wide ? 8 : 4) != 0) return 0;
            var command = commands[..(int)length];
            commands = commands[(int)length..];
            inspect?.Invoke(U32(command, 0), command);
            switch (U32(command, 0))
            {
                case 0x32: // LC_BUILD_VERSION
                    if (minimum != 0 || length < 24 || U32(command, 8) != platform ||
                        U32(command, 20) > (length - 24) / 8) return 0;
                    minimum = U32(command, 12);
                    if (minimum == 0) return 0;
                    break;
                case 0x24: // LC_VERSION_MIN_MACOSX
                case 0x25: // LC_VERSION_MIN_IPHONEOS predates arm64 simulators.
                case 0x2f: // LC_VERSION_MIN_TVOS
                case 0x30: // LC_VERSION_MIN_WATCHOS
                    bool intel = cpu is TargetCpu.X86 or TargetCpu.X64;
                    int legacyPlatform = U32(command, 0) switch
                    {
                        0x24 => 1, 0x25 => intel ? 7 : 2, 0x2f => intel ? 8 : 3, _ => intel ? 9 : 4
                    };
                    if (minimum != 0 || length != 16 || legacyPlatform != platform) return 0;
                    minimum = U32(command, 8);
                    if (minimum == 0) return 0;
                    break;
                case 2: // LC_SYMTAB
                    if (length != 24 || (symbols != null && !ReadSymbols(member, command, wide, symbols, imports!))) return 0;
                    break;
            }
        }
        return commands.IsEmpty ? minimum : 0;
    }

    private static bool ReadSymbols(ReadOnlySpan<byte> member, ReadOnlySpan<byte> command, bool wide,
        HashSet<string> symbols, HashSet<string> imports)
    {
        uint table = U32(command, 8), count = U32(command, 12), names = U32(command, 16), size = U32(command, 20);
        int stride = wide ? 16 : 12;
        if (table > member.Length || count > (member.Length - table) / stride ||
            names > member.Length || size > member.Length - names) return false;
        var strings = member.Slice((int)names, (int)size);
        for (int i = 0; i < count; i++)
        {
            int index = (int)table + stride * i;
            // Keep external definitions (including private externs) separate
            // from strong undefined references. Ignore weak imports, common
            // symbols, debug records, local symbols and indirect aliases.
            int type = member[index + 4] & 0xef;
            bool defined = type == 0x0f && member[index + 5] != 0;
            bool required = type == 1 && member[index + 5] == 0 && (member[index + 6] & 0x40) == 0 &&
                U32(member, index + 8) == 0 && (!wide || U32(member, index + 12) == 0);
            if (!defined && !required) continue;
            uint offset = U32(member, index);
            if (offset >= size) return false;
            var name = strings[(int)offset..];
            int end = name.IndexOf((byte)0);
            if (end < 0) return false;
            if (end <= 1 || name[0] != '_') continue;
            if (defined) symbols.Add(Encoding.ASCII.GetString(name[1..end]));
            else if (name[..end].StartsWith("_minipal_"u8)) imports.Add(Encoding.ASCII.GetString(name[1..end]));
        }
        return true;
    }
}
