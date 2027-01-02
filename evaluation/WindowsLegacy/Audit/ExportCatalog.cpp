// Build twice with the XP-capable toolset. Read published PE export tables
// in the process architecture's system directory. No DLL is executed,
// copied out of the guest or looked up on PATH. The separate opt-in
// WINDAOT_AUDIT_WINHTTP build also queries the active WinHTTP mapping.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <map>
#include <set>
#include <stdexcept>
#include <string>
#include <vector>

namespace
{
using std::string;
using Names = std::set<string>;

string module(string name)
{
    if (name.empty() || name.size() > 120 || name[0] == '.' ||
        name.find_first_not_of("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_.") != string::npos)
        throw std::runtime_error("invalid-module");
    for (auto& c : name)
        if (c >= 'A' && c <= 'Z') c += 'a' - 'A';
    if (name.size() < 5 || name.substr(name.size() - 4) != ".dll") name += ".dll";
    return name;
}

struct Image
{
    std::vector<unsigned char> data;
    std::vector<IMAGE_SECTION_HEADER> sections;

    template<class T> T read(size_t offset) const
    {
        if (offset > data.size() || sizeof(T) > data.size() - offset)
            throw std::runtime_error("truncated");
        T result;
        std::memcpy(&result, &data[offset], sizeof(T));
        return result;
    }

    size_t offset(DWORD rva, size_t count) const
    {
        for (const auto& s : sections)
        {
            if (rva < s.VirtualAddress) continue;
            DWORD delta = rva - s.VirtualAddress;
            if (delta >= s.SizeOfRawData || count > s.SizeOfRawData - delta) continue;
            if (s.PointerToRawData > data.size() || s.SizeOfRawData > data.size() - s.PointerToRawData)
                throw std::runtime_error("bad-section");
            return s.PointerToRawData + delta;
        }
        throw std::runtime_error("bad-rva");
    }

    string text(DWORD rva) const
    {
        size_t pos = offset(rva, 1);
        for (size_t i = pos; i < data.size() && i - pos < 4096; ++i)
        {
            if (!data[i] && i > pos)
            {
                offset(rva, i - pos + 1);
                return string(reinterpret_cast<const char*>(&data[pos]), i - pos);
            }
            if (data[i] < 32 || data[i] > 126) break;
        }
        throw std::runtime_error("bad-export-name");
    }

    void emit(const string& name, Names& pending)
    {
        const auto dos = read<IMAGE_DOS_HEADER>(0);
        if (dos.e_magic != IMAGE_DOS_SIGNATURE || dos.e_lfanew < 0) throw std::runtime_error("bad-dos");
        size_t pos = dos.e_lfanew;
        const auto nt = read<IMAGE_NT_HEADERS>(pos);
        if (nt.Signature != IMAGE_NT_SIGNATURE) throw std::runtime_error("bad-pe");
#ifdef _WIN64
        const WORD machine = IMAGE_FILE_MACHINE_AMD64;
#else
        const WORD machine = IMAGE_FILE_MACHINE_I386;
#endif
        if (nt.FileHeader.Machine != machine || nt.OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR_MAGIC)
            throw std::runtime_error("wrong-machine");
        if (nt.FileHeader.SizeOfOptionalHeader < sizeof(IMAGE_OPTIONAL_HEADER))
            throw std::runtime_error("bad-optional-header");
        pos += offsetof(IMAGE_NT_HEADERS, OptionalHeader) + nt.FileHeader.SizeOfOptionalHeader;
        for (WORD n = 0; n < nt.FileHeader.NumberOfSections; ++n, pos += sizeof(IMAGE_SECTION_HEADER))
            sections.push_back(read<IMAGE_SECTION_HEADER>(pos));

        const auto& directory = nt.OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT];
        const DWORD first = directory.VirtualAddress;
        const auto table = first && nt.OptionalHeader.NumberOfRvaAndSizes
            ? read<IMAGE_EXPORT_DIRECTORY>(offset(first, sizeof(IMAGE_EXPORT_DIRECTORY)))
            : IMAGE_EXPORT_DIRECTORY{};
        if (table.NumberOfFunctions > 65536 || table.NumberOfNames > 1048576 ||
            (table.NumberOfFunctions && table.Base > 65536 - table.NumberOfFunctions))
            throw std::runtime_error("bad-count");
        std::multimap<WORD, string> names;
        if (table.NumberOfNames)
        {
            auto strings = offset(table.AddressOfNames, table.NumberOfNames * sizeof(DWORD));
            auto indices = offset(table.AddressOfNameOrdinals, table.NumberOfNames * sizeof(WORD));
            for (DWORD i = 0; i < table.NumberOfNames; ++i)
            {
                WORD index = read<WORD>(indices + i * sizeof(WORD));
                if (index >= table.NumberOfFunctions) throw std::runtime_error("invalid-index");
                names.emplace(index, text(read<DWORD>(strings + i * sizeof(DWORD))));
            }
        }
        // Buffer a complete module before reporting success. Preserve ordinal
        // holes, aliases and exact case, including forwarded ordinals.
        string rows;
        if (table.NumberOfFunctions)
        {
            auto slots = offset(table.AddressOfFunctions, table.NumberOfFunctions * sizeof(DWORD));
            for (DWORD i = 0; i < table.NumberOfFunctions; ++i)
            {
                DWORD entry = read<DWORD>(slots + i * sizeof(DWORD));
                if (!entry) continue;
                string target;
                if (entry >= first && entry - first < directory.Size)
                {
                    target = text(entry);
                    auto dot = target.find('.');
                    if (dot == string::npos || dot + 1 == target.size()) throw std::runtime_error("invalid-forward");
                    pending.insert(module(target.substr(0, dot)));
                }
                string key = std::to_string(table.Base + i);
                auto range = names.equal_range(static_cast<WORD>(i));
                if (range.first == range.second) rows += key + "\t\t" + target + "\n";
                for (auto it = range.first; it != range.second; ++it)
                    rows += key + "\t" + it->second + "\t" + target + "\n";
            }
        }
        std::printf("module\t%s\tok\t%08lx\t%lu\n", name.c_str(), nt.FileHeader.TimeDateStamp,
            static_cast<DWORD>(data.size()));
        std::fwrite(rows.data(), 1, rows.size(), stdout);
    }
};

void catalog(const std::wstring& directory, const string& name, Names& pending)
{
    std::wstring path = directory + std::wstring(name.begin(), name.end());
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE)
    {
        DWORD error = GetLastError();
        std::printf("module\t%s\t%s\t%lu\t0\n", name.c_str(),
            error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? "absent" : "unverified", error);
        return;
    }
    LARGE_INTEGER size;
    if (!GetFileSizeEx(file, &size) || size.QuadPart <= 0 || size.QuadPart > 256 * 1024 * 1024)
    {
        CloseHandle(file);
        throw std::runtime_error("size");
    }
    Image image;
    image.data.resize(static_cast<size_t>(size.QuadPart));
    DWORD bytes;
    BOOL ok = ReadFile(file, image.data.data(), size.LowPart, &bytes, nullptr);
    CloseHandle(file);
    if (!ok || bytes != size.LowPart) throw std::runtime_error("read");
    image.emit(name, pending);
}
}

int main()
{
    wchar_t directory[MAX_PATH];
    UINT count = GetSystemDirectoryW(directory, MAX_PATH);
    if (!count || count >= MAX_PATH) return 1;
    const std::wstring system = std::wstring(directory) + L"\\";
    Names pending, seen;
#ifdef WINDAOT_AUDIT_WINHTTP
    // XP x64 redirects the absolute WinHTTP path to a side-by-side assembly.
    // Never try a relative load or an arbitrary module from a text file.
    HMODULE http = LoadLibraryW((system + L"winhttp.dll").c_str());
    if (!http) return 7;
    wchar_t physical[MAX_PATH];
    DWORD length = GetModuleFileNameW(http, physical, MAX_PATH);
    FreeLibrary(http);
    if (!length || length >= MAX_PATH) return 8;
    auto slash = std::wcsrchr(physical, L'\\');
    if (!slash || _wcsicmp(slash + 1, L"winhttp.dll")) return 9;
    const std::wstring mapped(physical, slash + 1);
    pending.insert("winhttp.dll");
#else
    FILE* input;
    if (fopen_s(&input, "modules.txt", "rb")) return 2;
    char line[256];
    while (std::fgets(line, sizeof(line), input))
    {
        line[std::strcspn(line, "\r\n")] = 0;
        if (*line) pending.insert(module(line));
    }
    if (std::ferror(input) || pending.empty()) return 3;
    std::fclose(input);
#endif
    static char buffer[65536];
    std::setvbuf(stdout, buffer, _IOFBF, sizeof(buffer));
    std::printf("catalog\t1\tx%d\n", sizeof(void*) == 8 ? 64 : 86);
    while (!pending.empty())
    {
        string name = *pending.begin();
        pending.erase(pending.begin());
        if (!seen.insert(name).second) continue;
        try
        {
#ifdef WINDAOT_AUDIT_WINHTTP
            catalog(name == "winhttp.dll" ? mapped : system, name, pending);
#else
            catalog(system, name, pending);
#endif
        }
        catch (const std::runtime_error& e)
        {
            std::printf("module\t%s\tunverified\t%s\t0\n", name.c_str(), e.what());
        }
    }
    std::printf("end\t%u\n", static_cast<unsigned>(seen.size()));
    return std::fflush(stdout) || std::ferror(stdout) ? 4 : 0;
}
