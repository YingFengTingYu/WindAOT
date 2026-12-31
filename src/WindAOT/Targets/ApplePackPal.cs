using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Dn2Cpp;

namespace WindAOT;

// Each PAL must be a single-slice BSD ar archive. A CPU match cannot distinguish
// arm64 macOS, iOS and the simulator. Check each object, including members
// without symbols, and read actual definitions rather than scanning strings.
internal sealed record ApplePackPal(Version Minimum, HashSet<string> Symbols, HashSet<string> MinipalImports)
{
    private static (string Capability, string Prefix) Describe(string archive) => archive switch
    {
        "libSystem.Native.a" => ("system", "SystemNative_"),
        "libaotminipal.a" => ("minipal", "minipal_"),
        "libSystem.Globalization.Native.a" => ("globalization", "GlobalizationNative_"),
        "libSystem.Net.Security.Native.a" => ("net-security", "NetSecurityNative_"),
        "libSystem.Security.Cryptography.Native.Apple.a" => ("apple-crypto", "AppleCryptoNative_"),
        _ => throw new InvalidDataException($"Unknown Apple PAL file '{archive}'.")
    };
    internal static string Capability(string archive) => Describe(archive).Capability;

    internal static ApplePackPal Read(ReadOnlySpan<byte> data, string file, TargetProfile profile)
    {
        var target = profile.Apple ?? throw new ArgumentException("Expected an Apple target.");
        string prefix = Describe(Path.GetFileName(file)).Prefix;
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);
        uint minimum = 0;
        InvalidDataException Invalid() => new($"Apple PAL archive or Mach-O ABI mismatch for {profile.ImplementationIdentifier}: {file}");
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
            uint version = InspectObject(member, profile.Cpu, target.MachPlatform, symbols, imports);
            if (version == 0) throw Invalid();
            minimum = Math.Max(version, minimum);
        }
        if (minimum == 0 || !symbols.Any(s => s.StartsWith(prefix, StringComparison.Ordinal))) throw Invalid();
        imports.ExceptWith(symbols);
        return new(new Version((int)(minimum >> 16), (int)(minimum >> 8 & 255), (int)(minimum & 255)), symbols, imports);
    }

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static uint InspectObject(ReadOnlySpan<byte> member, TargetCpu cpu, int platform,
        HashSet<string> symbols, HashSet<string> imports)
    {
        (int type, int subtype) = cpu switch
        {
            TargetCpu.X86 => (7, 3), TargetCpu.X64 => (0x01000007, 3),
            TargetCpu.Armv6 => (12, 6), TargetCpu.Arm32 => (12, 9),
            TargetCpu.Arm64 => (0x0100000c, 0),
            _ => throw new InvalidDataException($"Unsupported Mach-O CPU {cpu}.")
        };
        bool wide = (type & 0x01000000) != 0;
        int header = wide ? 32 : 28;
        if (member.Length < header || U32(member, 0) != (wide ? 0xfeedfacf : 0xfeedface) ||
            U32(member, 4) != type || U32(member, 8) != subtype || U32(member, 12) != 1 ||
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
                    int legacyPlatform = U32(command, 0) == 0x24 ? 1 : cpu is TargetCpu.X86 or TargetCpu.X64 ? 7 : 2;
                    if (minimum != 0 || length != 16 || legacyPlatform != platform) return 0;
                    minimum = U32(command, 8);
                    if (minimum == 0) return 0;
                    break;
                case 2: // LC_SYMTAB
                    if (length != 24 || !ReadSymbols(member, command, wide, symbols, imports)) return 0;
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
