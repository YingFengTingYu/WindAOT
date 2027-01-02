// Build for x86 with /MT /EHsc /O1 /link /subsystem:windows,5.01.
// Start once in a dedicated, trusted, writable test share. Runs only the
// staged test images, with no shell or installed .NET dependency.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdio>
#include <string>

using Path = std::wstring;

static bool exists(const Path& path)
{
    return GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES;
}

// Never run file tests on HGFS. The guest's own temp volume determines
// sparse-file support, locking, Unicode paths and memory mapping.
static bool stage(const Path& source, const Path& dest)
{
    WIN32_FIND_DATAW entry;
    HANDLE search = FindFirstFileW((source + L"\\*").c_str(), &entry);
    if (search == INVALID_HANDLE_VALUE) return false;
    bool ok = true;
    do
    {
        Path file(entry.cFileName);
        if (file == L"." || file == L"..") continue;
        Path from = source + L"\\" + file, to = dest + L"\\" + file;
        if (entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) ok = false;
        else if (entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            ok = CreateDirectoryW(to.c_str(), nullptr) && stage(from, to);
        else ok = CopyFileW(from.c_str(), to.c_str(), TRUE) != FALSE;
    } while (ok && FindNextFileW(search, &entry));
    ok = ok && GetLastError() == ERROR_NO_MORE_FILES;
    FindClose(search);
    return ok;
}

static void cleanup(const Path& dir)
{
    WIN32_FIND_DATAW entry;
    HANDLE search = FindFirstFileW((dir + L"\\*").c_str(), &entry);
    if (search == INVALID_HANDLE_VALUE) return;
    do
    {
        Path file(entry.cFileName);
        if (file == L"." || file == L".." || (entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) continue;
        Path path = dir + L"\\" + file;
        if (entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) cleanup(path);
        else DeleteFileW(path.c_str());
    } while (FindNextFileW(search, &entry));
    FindClose(search);
    RemoveDirectoryW(dir.c_str());
}

static void run(const Path& dir, const Path& base, const Path& image, int mode, FILE* report)
{
    // This launcher is reused for both modes. Never run the second child
    // with the first child's setting and label it as a different GC run.
    if (!SetEnvironmentVariableW(L"DN2CPP_GC_INCREMENTAL", mode ? L"1" : L"0"))
    {
        fprintf(report, "gc=%d environment-error=%lu\n", mode, GetLastError());
        return;
    }
    const bool game = image == L"Flipside.exe";
    const bool play = game && exists(base + L".play");
    Path data = dir + (mode ? L"\\save1" : L"\\save0");
    if (game && !CreateDirectoryW(data.c_str(), nullptr))
    {
        fprintf(report, "save-error=%lu\n", GetLastError());
        return;
    }
    Path log = base + (mode ? L".1.log" : L".0.log");
    SECURITY_ATTRIBUTES security = {sizeof(security), nullptr, TRUE};
    HANDLE output = CreateFileW(log.c_str(), GENERIC_WRITE, FILE_SHARE_READ, &security, CREATE_ALWAYS, 0, nullptr);
    if (output == INVALID_HANDLE_VALUE) { fprintf(report, "log-error=%lu\n", GetLastError()); return; }
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdInput = CreateFileW(L"NUL", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              &security, OPEN_EXISTING, 0, nullptr);
    if (si.hStdInput == INVALID_HANDLE_VALUE)
    {
        fprintf(report, "stdin-error=%lu\n", GetLastError());
        CloseHandle(output);
        return;
    }
    si.hStdError = si.hStdOutput = output;
    PROCESS_INFORMATION proc = {};
    Path exe = dir + L"\\" + image;
    Path args = L"\"" + exe + L"\"";
    if (image == L"Flipside.Checks.exe") args += L" replay";
    if (image == L"ScalarFrames.exe")
    {
        args += L" --dispatch-trace";
        fprintf(report, "args=--dispatch-trace\n");
    }
    if (game)
    {
        args += L" --data-root \"" + data + L"\"";
        if (!play) args += L" --frames 240";
        fprintf(report, "game=%s\n", play ? "interactive" : "240-frames");
    }
    DWORD start = GetTickCount();
    fprintf(report, "gc=%d ", mode);
    fflush(report);
    if (!CreateProcessW(exe.c_str(), &args[0], nullptr, nullptr, TRUE, CREATE_NO_WINDOW,
                        nullptr, dir.c_str(), &si, &proc))
        fprintf(report, "launch-error=%lu\n", GetLastError());
    else
    {
        DWORD code;
        DWORD wait = WaitForSingleObject(proc.hProcess, play ? 900000 : 300000);
        if (wait == WAIT_OBJECT_0 && GetExitCodeProcess(proc.hProcess, &code))
            fprintf(report, "exit=%lu ms=%lu\n", code, GetTickCount() - start);
        else
        {
            fprintf(report, "wait-error=%lu ms=%lu\n", wait, GetTickCount() - start);
            TerminateProcess(proc.hProcess, 124);
            WaitForSingleObject(proc.hProcess, 5000);
        }
        CloseHandle(proc.hThread);
        CloseHandle(proc.hProcess);
    }
    CloseHandle(si.hStdInput);
    CloseHandle(output);
    fflush(report);
}

static void test(const Path& base, const Path& temp)
{
    if (exists(base + L".result")) return;
    FILE* report = _wfopen((base + L".progress").c_str(), L"w");
    if (!report) return;
    OSVERSIONINFOEXW os = {};
    os.dwOSVersionInfoSize = sizeof(os);
    SYSTEM_INFO info;
    GetNativeSystemInfo(&info);
    // An unmanifested GetVersionExW reports 6.2.9200 even on Windows 11.
    // Do not turn a run on the build host into evidence for Windows 8.
    using QueryVersion = LONG (WINAPI*)(OSVERSIONINFOW*);
    auto query = reinterpret_cast<QueryVersion>(
        GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion"));
    if (!query || query(reinterpret_cast<OSVERSIONINFOW*>(&os)) != 0)
    {
        fprintf(report, "version-error=RtlGetVersion\n");
        fclose(report);
        MoveFileW((base + L".progress").c_str(), (base + L".result").c_str());
        return;
    }
    fprintf(report, "version=%lu.%lu.%lu sp=%u arch=%u\nversion-api=RtlGetVersion\n",
            os.dwMajorVersion, os.dwMinorVersion, os.dwBuildNumber, os.wServicePackMajor,
            info.wProcessorArchitecture);
    fprintf(report, "ansi-code-page=%u\n", GetACP());
    WIN32_FIND_DATAW entry;
    HANDLE find = FindFirstFileW((base + L"\\*.exe").c_str(), &entry);
    Path dir = temp + L"WindAOT-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount());
    if (find == INVALID_HANDLE_VALUE) fprintf(report, "missing-image=%lu\n", GetLastError());
    else
    {
        Path image(entry.cFileName);
        bool unique = !(entry.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))
            && !FindNextFileW(find, &entry) && GetLastError() == ERROR_NO_MORE_FILES;
        FindClose(find);
        fprintf(report, "image=%ls\n", image.c_str());
        fflush(report);
        if (!unique) fprintf(report, "image-error=expected-one-executable\n");
        else if (!CreateDirectoryW(dir.c_str(), nullptr)) fprintf(report, "mkdir-error=%lu\n", GetLastError());
        else
        {
            DWORD_PTR mask = 0, system = 0;
            HANDLE self = GetCurrentProcess();
            bool single = exists(base + L".single");
            if (single && (!GetProcessAffinityMask(self, &mask, &system) ||
                           !SetProcessAffinityMask(self, mask & (0 - mask))))
                fprintf(report, "affinity-error=%lu\n", GetLastError());
            else if (stage(base, dir))
            {
                if (single) fprintf(report, "affinity=one\n");
                run(dir, base, image, 0, report);
                if (image != L"Flipside.exe" || !exists(base + L".play"))
                    run(dir, base, image, 1, report);
            }
            else fprintf(report, "copy-error=%lu\n", GetLastError());
            if (single && mask && !SetProcessAffinityMask(self, mask)) ExitProcess(4);
            cleanup(dir);
        }
    }
    fclose(report);
    MoveFileW((base + L".progress").c_str(), (base + L".result").c_str());
}

int WINAPI WinMain(HINSTANCE, HINSTANCE, LPSTR, int)
{
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    wchar_t self[MAX_PATH], temp[MAX_PATH];
    DWORD count = GetModuleFileNameW(nullptr, self, MAX_PATH);
    if (!count || count >= MAX_PATH) return 1;
    count = GetTempPathW(MAX_PATH, temp);
    if (!count || count >= MAX_PATH) return 2;
    Path root(self);
    root.resize(root.find_last_of(L'\\') + 1);
    HANDLE lock = CreateFileW((root + L"running").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                              FILE_ATTRIBUTE_NORMAL, nullptr);
    if (lock == INVALID_HANDLE_VALUE) return 3;
    while (!exists(root + L"stop"))
    {
        WIN32_FIND_DATAW entry;
        HANDLE find = FindFirstFileW((root + L"*.ready").c_str(), &entry);
        if (find != INVALID_HANDLE_VALUE)
        {
            do
            {
                Path name(entry.cFileName);
                if (name.size() <= 6 || name[0] == L'.' || name[name.size() - 7] == L'.' ||
                    name.find_first_not_of(L"abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.") != Path::npos)
                    continue;
                Path base = root + name.substr(0, name.size() - 6);
                if (GetFileAttributesW(base.c_str()) & FILE_ATTRIBUTE_REPARSE_POINT) continue;
                test(base, temp);
            } while (!exists(root + L"stop") && FindNextFileW(find, &entry));
            FindClose(find);
        }
        Sleep(2000);
    }
    CloseHandle(lock);
    DeleteFileW((root + L"running").c_str());
    return 0;
}
