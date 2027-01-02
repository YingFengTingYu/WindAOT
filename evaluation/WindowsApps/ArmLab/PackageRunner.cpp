// Desktop test harness for a disposable Windows 10 ARM32 guest. Invoke only
// on freshly built, signed lab AppX files in the current directory. No changes
// to trust, deployment settings or installed frameworks are made here.
#include <windows.h>
#include <appmodel.h>
#include <shobjidl.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Management.Deployment.h>
#include <algorithm>
#include <cstdio>
#include <cwchar>
#include <string>

using namespace winrt;
using namespace Windows::Management::Deployment;
using Windows::Foundation::AsyncStatus;
using Windows::Foundation::Uri;
using std::wstring;

static wstring family(const wstring& name)
{
    PACKAGE_ID id{};
    id.name = const_cast<PWSTR>(name.c_str());
    id.publisher = const_cast<PWSTR>(L"CN=WindAOT Development");
    wchar_t result[PACKAGE_FAMILY_NAME_MAX_LENGTH + 1]{};
    UINT32 size = ARRAYSIZE(result);
    check_win32(PackageFamilyNameFromId(&id, &size, result));
    return result;
}

static wstring installed(const wstring& familyName)
{
    wchar_t* names[4]{};
    wchar_t storage[2048]{};
    UINT32 count = ARRAYSIZE(names), length = ARRAYSIZE(storage);
    check_win32(GetPackagesByPackageFamily(familyName.c_str(), &count, names, &length, storage));
    if (count > 1) throw_hresult(E_UNEXPECTED);
    return count == 1 ? names[0] : L"";
}

template<class Operation> static void finish(Operation op)
{
    while (op.Status() == AsyncStatus::Started) Sleep(200);
    auto result = op.GetResults();
    wprintf(L"deployment status=%d hr=%08x extended=%08x %ls\n", static_cast<int>(op.Status()),
            static_cast<unsigned>(op.ErrorCode().value), static_cast<unsigned>(result.ExtendedErrorCode().value),
            result.ErrorText().c_str());
    check_hresult(op.ErrorCode());
    check_hresult(result.ExtendedErrorCode());
}

static bool activate(const wstring& familyName, const wstring& fullName, const wchar_t* argument)
{
    com_ptr<IApplicationActivationManager> manager;
    check_hresult(CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_ALL,
                                   IID_PPV_ARGS(manager.put())));
    CoAllowSetForegroundWindow(manager.get(), nullptr);
    DWORD pid = 0;
    check_hresult(manager->ActivateApplication((familyName + L"!App").c_str(), argument, AO_NONE, &pid));
    handle process{ OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid) };
    const auto openError = process ? ERROR_SUCCESS : GetLastError();
    wprintf(L"activated pid=%lu\n", pid);
    if (!process) throw_hresult(HRESULT_FROM_WIN32(openError));
    wchar_t package[PACKAGE_FULL_NAME_MAX_LENGTH + 1]{};
    UINT32 size = ARRAYSIZE(package);
    check_win32(GetPackageFullName(process.get(), &size, package));
    wprintf(L"package %ls\n", package);
    if (fullName != package) throw_hresult(E_UNEXPECTED);
    HANDLE raw = nullptr;
    check_bool(OpenProcessToken(process.get(), TOKEN_QUERY, &raw));
    handle token{ raw };
    DWORD sandbox = 0, length = 0;
    check_bool(GetTokenInformation(token.get(), TokenIsAppContainer, &sandbox, sizeof(sandbox), &length));
    wprintf(L"TokenIsAppContainer=%lu\n", sandbox);
    fflush(stdout);
    DWORD wait = WaitForSingleObject(process.get(), 180000);
    DWORD status = 0;
    check_bool(GetExitCodeProcess(process.get(), &status));
    wprintf(L"wait=%lu exit=%08lx\n", wait, status);
    return sandbox == 1 && wait == WAIT_OBJECT_0 && status == 0;
}

static bool collect(const wstring& stem, const wstring& familyName)
{
    wchar_t folder[MAX_PATH]{};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", folder, ARRAYSIZE(folder));
    if (!n || n >= ARRAYSIZE(folder)) throw_hresult(E_FAIL);
    auto root = wstring(folder) + L"\\Packages\\" + familyName + L"\\LocalState\\windaot-";
    const wstring prefix = L"..\\OUT\\" + stem + L"-";
    for (const auto* file : { L"stdout.txt", L"stderr.txt", L"result.txt" })
    {
        if (!CopyFileW((root + file).c_str(), (prefix + file).c_str(), TRUE))
            wprintf(L"copy %ls failed=%lu\n", file, GetLastError());
    }
    FILE* result = nullptr;
    if (_wfopen_s(&result, (prefix + L"result.txt").c_str(), L"rb")) return false;
    bool passed = fgetc(result) == '0' && fgetc(result) == '\n' && fgetc(result) == EOF;
    fclose(result);
    return passed;
}

int wmain(int argc, wchar_t** argv)
{
    if (argc < 2 || argc > 3) return 2;
    const wstring stem = argv[1];
    if (stem.empty() || stem.size() > 32 ||
        stem.find_first_not_of(L"0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz") != wstring::npos)
        return 2;
    try
    {
        init_apartment();
        auto id = family(L"WindAOT.Bcl." + stem);
        if (!installed(id).empty()) return 3; // Never replace or remove a pre-existing package.
        wchar_t file[MAX_PATH]{};
        DWORD length = GetFullPathNameW((stem + L".appx").c_str(), ARRAYSIZE(file), file, nullptr);
        if (!length || length >= ARRAYSIZE(file)) return 4;
        wstring url = L"file:///" + wstring(file);
        std::replace(url.begin(), url.end(), L'\\', L'/');
        PackageManager pm;
        finish(pm.AddPackageAsync(Uri(url), nullptr, DeploymentOptions::None));
        auto full = installed(id);
        if (full.empty()) return 5;
        wprintf(L"installed %ls\n", full.c_str());
        bool activated = false;
        try { activated = activate(id, full, argc == 3 ? argv[2] : L""); }
        catch (hresult_error const& e)
        {
            wprintf(L"activation failure %08x %ls\n", static_cast<unsigned>(e.code().value), e.message().c_str());
        }
        bool logged = collect(stem, id);
        finish(pm.RemovePackageAsync(full));
        if (!installed(id).empty()) return 6;
        wprintf(L"removed %ls\n", full.c_str());
        if (!activated || !logged) return 7;
        wprintf(L"PASS %ls\n", stem.c_str());
        return 0;
    }
    catch (hresult_error const& e)
    {
        wprintf(L"failure %08x %ls\n", static_cast<unsigned>(e.code().value), e.message().c_str());
        return 1;
    }
}
