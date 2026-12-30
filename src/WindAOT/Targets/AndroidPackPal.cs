using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace WindAOT;

internal static class AndroidPackPal
{
    internal const string CryptoLibrary = "libSystem.Security.Cryptography.Native.Android.so";
    internal const string CryptoJar = "libSystem.Security.Cryptography.Native.Android.jar";

    // Different RIDs may ship differently signed containers with identical
    // Java classes. Only one set of matching classes can go into an APK.
    internal static string JavaIdentity(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in archive.Entries)
        {
            if (!item.FullName.EndsWith(".class", StringComparison.Ordinal)) continue;
            if (item.Length is <= 0 or > 4194304 || entries.Count >= 1024 || item.FullName.Contains("..") ||
                item.FullName.StartsWith('/') || item.FullName.Contains('\\'))
                throw new InvalidDataException("Invalid Android cryptography Java class.");
            using var stream = item.Open();
            byte[] data = new byte[item.Length];
            stream.ReadExactly(data);
            if (stream.ReadByte() != -1 || data.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(data) != 0xcafebabe ||
                !entries.TryAdd(item.FullName, Convert.ToHexString(SHA256.HashData(data))))
                throw new InvalidDataException($"Invalid Android cryptography class {item.FullName}.");
        }
        foreach (string name in new[] { "DotnetProxyTrustManager", "DotnetX509KeyManager", "PalPbkdf2" })
            if (!entries.ContainsKey($"net/dot/android/crypto/{name}.class"))
                throw new InvalidDataException($"Missing Android cryptography class {name}.");
        return string.Join("\n", entries.Select(p => $"{p.Key} {p.Value}"));
    }

    internal static void CheckCrypto(byte[] bytes, bool wide, IEnumerable<string> imports)
    {
        var missing = new HashSet<string>(imports, StringComparer.Ordinal)
            { "JNI_OnLoad", "AndroidCryptoNative_X509Decode", "AndroidCryptoNative_X509Encode" };
        if (!ElfExports.Match(bytes, wide, big: false, missing))
            throw new InvalidDataException($"Invalid dynamic symbols in {CryptoLibrary}.");
        if (missing.Count != 0)
            throw new InvalidDataException($"Missing export {missing.Order(StringComparer.Ordinal).First()} in {CryptoLibrary}.");
    }

    // Read the ELF program headers. The loader does not need section names or
    // debug sections, which may have been stripped from a runtime pack.
    internal static void Check(byte[] bytes, string name, Architecture arch, int? minApi)
    {
        if (name == CryptoJar) { JavaIdentity(bytes); return; }
        bool wide = arch is Architecture.Arm64 or Architecture.X64;
        int machine = arch switch
        {
            Architecture.X86 => 3,
            Architecture.Arm => 40,
            Architecture.X64 => 62,
            Architecture.Arm64 => 183,
            _ => throw new NotSupportedException($"No Android ELF target for {arch}."),
        };
        InvalidDataException Invalid() => new($"Invalid Android ELF or ABI for {name} ({arch}).");
        ReadOnlySpan<byte> Slice(int start, int length)
        {
            if (start < 0 || length < 0 || start > bytes.Length - length) throw Invalid();
            return bytes.AsSpan(start, length);
        }
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(Slice(at, 2));
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(at, 4));
        int Word(int at) => checked((int)(wide
            ? BinaryPrimitives.ReadUInt64LittleEndian(Slice(at, 8)) : U32(at)));

        if (bytes.Length < (wide ? 64 : 52) || U32(0) != 0x464c457f ||
            bytes[4] != (wide ? 2 : 1) || bytes[5] != 1 || bytes[6] != 1 ||
            U16(16) != 3 || U16(18) != machine || U32(20) != 1)
            throw Invalid();
        // Android armeabi-v7a uses EABI5 without the hard-float calling convention.
        if (arch == Architecture.Arm && (U32(36) & 0xff000400) != 0x05000000) throw Invalid();
        int table = Word(wide ? 32 : 28);
        int stride = U16(wide ? 54 : 42);
        int count = U16(wide ? 56 : 44);
        if (stride != (wide ? 56 : 32) || count == 0) throw Invalid();
        Slice(table, count * stride);

        int api = 0, strings = 0, stringSize = 0, soname = -1;
        for (int i = 0; i < count; i++)
        {
            int header = table + i * stride;
            uint type = U32(header);
            if (type is not (1 or 2 or 4)) continue;
            int start = Word(header + (wide ? 8 : 4));
            int size = Word(header + (wide ? 32 : 16));
            Slice(start, size);
            int end = start + size;
            if (type == 4) // PT_NOTE
            {
                for (int p = start; p < end;)
                {
                    if (end - p < 12) throw Invalid();
                    int names = checked((int)U32(p)), desc = checked((int)U32(p + 4));
                    int data = checked(p + 12 + ((names + 3) & ~3));
                    int next = checked(data + ((desc + 3) & ~3));
                    if (next > end) throw Invalid();
                    if (U32(p + 8) == 1 && Slice(p + 12, names).SequenceEqual("Android\0"u8))
                    {
                        if (desc < 4 || api != 0) throw Invalid();
                        api = checked((int)U32(data));
                    }
                    p = next;
                }
            }
            if (type == 2) // PT_DYNAMIC
            {
                int word = wide ? 8 : 4;
                for (int p = start; p <= end - word * 2; p += word * 2)
                {
                    int tag = Word(p);
                    if (tag == 0) break;
                    if (tag == 5) strings = Word(p + word);
                    if (tag == 10) stringSize = Word(p + word);
                    if (tag == 14) soname = Word(p + word);
                }
            }
        }
        if (api < 1 || strings <= 0 || soname < 0 || soname >= stringSize) throw Invalid();
        if (minApi < api)
            throw new InvalidDataException($"{name} requires Android API {api} or higher, requested API {minApi}.");
        for (int i = 0; i < count; i++)
        {
            int header = table + i * stride;
            if (U32(header) != 1) continue; // PT_LOAD maps the dynamic string table.
            int relative = strings - Word(header + (wide ? 16 : 8));
            if (relative < 0 || relative > Word(header + (wide ? 32 : 16)) - stringSize) continue;
            int start = Word(header + (wide ? 8 : 4)) + relative + soname;
            if (stringSize - soname > name.Length &&
                Slice(start, name.Length + 1).SequenceEqual(Encoding.ASCII.GetBytes(name + "\0")))
            {
                if (name == CryptoLibrary) CheckCrypto(bytes, wide, []);
                return;
            }
        }
        throw new InvalidDataException($"Missing or incorrect Android SONAME for {name}.");
    }
}
