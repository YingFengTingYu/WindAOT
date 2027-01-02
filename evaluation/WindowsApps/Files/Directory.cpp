// Compile only into the desktop test. Exercise the shipping app-partition
// adapters with real directory handles and an optional name-query failure.
#include "WindowsDirectories.h"
#include <cstdio>
#include <cstdlib>
static DWORD failQuery;
static DWORD WINAPI query(HANDLE handle, LPWSTR path, DWORD size, DWORD flags)
{
    if (!failQuery) return GetFinalPathNameByHandleW(handle, path, size, flags);
    SetLastError(failQuery);
    return 0;
}
#define GetFinalPathNameByHandleW query
#include "WindowsFiles.cpp"
#undef GetFinalPathNameByHandleW
extern "C" int32_t WINAPI windaot_CloseHandle(intptr_t);

static void check(bool ok, const char* operation)
{
    if (ok) return;
    std::fprintf(stderr, "%s failed (%lu)\n", operation, GetLastError());
    std::exit(1);
}

static HANDLE child(HANDLE root, const std::wstring& leaf, NTSTATUS expected = File_SUCCESS)
{
    const auto size = static_cast<uint16_t>(leaf.size() * sizeof(wchar_t));
    UnicodeString name{size, size, leaf.data()};
    ObjectAttributes attrs{sizeof(ObjectAttributes), root, &name, 0x40};
    IoStatusBlock io{};
    HANDLE result = INVALID_HANDLE_VALUE;
    auto status = windaot_NtCreateFile(&result, FILE_LIST_DIRECTORY | SYNCHRONIZE,
        &attrs, &io, nullptr, 0, 7, 1, 0x4021, nullptr, 0);
    check(status == static_cast<uint32_t>(expected) && io.statusOrPointer == status, "open child status");
    check(io.information == (expected == File_SUCCESS) &&
          (result != nullptr) == (expected == File_SUCCESS), "child handle");
    return result;
}

static void closeDirectory(HANDLE handle)
{
    check(windaot_CloseHandle(reinterpret_cast<intptr_t>(handle)) != 0, "close");
    wchar_t path[2];
    check(!wind_directory_path(handle, path, 2) && GetLastError() == ERROR_INVALID_HANDLE, "stale entry");
}

int wmain(int argc, wchar_t** argv)
{
    check(argc == 2, "test directory");
    HANDLE root = reinterpret_cast<HANDLE>(windaot_CreateFileW(argv[1], FILE_LIST_DIRECTORY | SYNCHRONIZE,
        7, nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, 0));
    check(root != INVALID_HANDLE_VALUE, "root");
    for (DWORD error : {ERROR_SUCCESS, ERROR_ACCESS_DENIED})
    {
        failQuery = error;
        HANDLE sub = child(root, L"\u98ce\U0001f33f");
        closeDirectory(child(sub, L"nested"));
        closeDirectory(sub);
        child(root, L"leaf.txt", File_NOT_A_DIRECTORY);
        child(root, L"missing", File_OBJECT_NAME_NOT_FOUND);
        for (const auto* invalid : {L"", L".", L"..", L"sub\\dir", L"sub/dir", L"C:dir"})
            child(root, invalid, File_OBJECT_NAME_INVALID);
        child(root, std::wstring(L"a\0b", 3), File_OBJECT_NAME_INVALID);
    }
    failQuery = ERROR_INVALID_HANDLE;
    child(root, L"\u98ce\U0001f33f", File_INVALID_HANDLE);

    // A different directory now occupies the recorded name. A lookup
    // through the original handle must never follow the replacement.
    const std::wstring path = argv[1];
    check(MoveFileExW(path.c_str(), (path + L"-moved").c_str(), 0) != 0, "rename");
    check(CreateDirectoryW(path.c_str(), nullptr) != 0, "replacement");
    check(CreateDirectoryW((path + L"\\other").c_str(), nullptr) != 0, "replacement child");
    failQuery = ERROR_ACCESS_DENIED;
    child(root, L"other", File_ACCESS_DENIED);
    failQuery = ERROR_SUCCESS;
    closeDirectory(child(root, L"\u98ce\U0001f33f"));
    closeDirectory(root);
    std::puts("PASS live and denied name queries, Unicode, bad leaves, stale directory and handle cleanup");
}
