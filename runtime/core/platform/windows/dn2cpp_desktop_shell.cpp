#include "dn2cpp_desktop_library.h"
#include "dn2cpp_xp.h"

#ifdef DN2CPP_WIN32_XP
#define INITKNOWNFOLDERS
#include <knownfolders.h>
#undef INITKNOWNFOLDERS
#include <shlobj.h>
#include <cstring>

namespace
{
HMODULE shell()
{
    DN2CPP_LOCAL_STATIC(HMODULE, module, dn2cpp_desktop::system_library(L"shell32.dll"));
    return module;
}

HMODULE version()
{
    DN2CPP_LOCAL_STATIC(HMODULE, module, dn2cpp_desktop::system_library(L"version.dll"));
    return module;
}

// Environment.GetFolderPath uses the current user's CSIDL-backed paths.
// Virtual folders such as Computer have no filesystem path.
HRESULT WINAPI folder_path(REFGUID id, DWORD options, HANDLE token, LPWSTR* result)
{
    if (!result) return E_POINTER;
    *result = nullptr;
    if (options & ~(CSIDL_FLAG_CREATE | CSIDL_FLAG_DONT_VERIFY)) return E_INVALIDARG;
    static const struct { const GUID* id; int csidl; } folders[] = {
        { &FOLDERID_AdminTools, CSIDL_ADMINTOOLS },
        { &FOLDERID_CDBurning, CSIDL_CDBURN_AREA },
        { &FOLDERID_CommonAdminTools, CSIDL_COMMON_ADMINTOOLS },
        { &FOLDERID_CommonOEMLinks, CSIDL_COMMON_OEM_LINKS },
        { &FOLDERID_CommonPrograms, CSIDL_COMMON_PROGRAMS },
        { &FOLDERID_CommonStartMenu, CSIDL_COMMON_STARTMENU },
        { &FOLDERID_CommonStartup, CSIDL_COMMON_STARTUP },
        { &FOLDERID_CommonTemplates, CSIDL_COMMON_TEMPLATES },
        { &FOLDERID_Cookies, CSIDL_COOKIES },
        { &FOLDERID_Desktop, CSIDL_DESKTOPDIRECTORY },
        { &FOLDERID_Documents, CSIDL_PERSONAL },
        { &FOLDERID_Favorites, CSIDL_FAVORITES },
        { &FOLDERID_Fonts, CSIDL_FONTS },
        { &FOLDERID_History, CSIDL_HISTORY },
        { &FOLDERID_InternetCache, CSIDL_INTERNET_CACHE },
        { &FOLDERID_LocalAppData, CSIDL_LOCAL_APPDATA },
        { &FOLDERID_LocalizedResourcesDir, CSIDL_RESOURCES_LOCALIZED },
        { &FOLDERID_Music, CSIDL_MYMUSIC },
        { &FOLDERID_NetHood, CSIDL_NETHOOD },
        { &FOLDERID_Pictures, CSIDL_MYPICTURES },
        { &FOLDERID_Profile, CSIDL_PROFILE },
        { &FOLDERID_ProgramData, CSIDL_COMMON_APPDATA },
        { &FOLDERID_ProgramFiles, CSIDL_PROGRAM_FILES },
        { &FOLDERID_ProgramFilesX86, CSIDL_PROGRAM_FILESX86 },
        { &FOLDERID_ProgramFilesCommon, CSIDL_PROGRAM_FILES_COMMON },
        { &FOLDERID_ProgramFilesCommonX86, CSIDL_PROGRAM_FILES_COMMONX86 },
        { &FOLDERID_Programs, CSIDL_PROGRAMS },
        { &FOLDERID_PublicDesktop, CSIDL_COMMON_DESKTOPDIRECTORY },
        { &FOLDERID_PublicDocuments, CSIDL_COMMON_DOCUMENTS },
        { &FOLDERID_PublicMusic, CSIDL_COMMON_MUSIC },
        { &FOLDERID_PublicPictures, CSIDL_COMMON_PICTURES },
        { &FOLDERID_PublicVideos, CSIDL_COMMON_VIDEO },
        { &FOLDERID_Recent, CSIDL_RECENT },
        { &FOLDERID_ResourceDir, CSIDL_RESOURCES },
        { &FOLDERID_RoamingAppData, CSIDL_APPDATA },
        { &FOLDERID_SendTo, CSIDL_SENDTO },
        { &FOLDERID_StartMenu, CSIDL_STARTMENU },
        { &FOLDERID_Startup, CSIDL_STARTUP },
        { &FOLDERID_SystemX86, CSIDL_SYSTEMX86 },
        { &FOLDERID_Templates, CSIDL_TEMPLATES },
        { &FOLDERID_Videos, CSIDL_MYVIDEO },
        { &FOLDERID_Windows, CSIDL_WINDOWS }
    };
    for (const auto& folder : folders)
    {
        if (!IsEqualGUID(id, *folder.id)) continue;
        using Query = HRESULT (WINAPI*)(HWND, int, HANDLE, DWORD, LPWSTR);
        auto query = reinterpret_cast<Query>(::GetProcAddress(shell(), "SHGetFolderPathW"));
        if (!query) return E_NOTIMPL;
        wchar_t path[MAX_PATH];
        HRESULT status = query(nullptr, folder.csidl | options, token, SHGFP_TYPE_CURRENT, path);
        if (status != S_OK) return status;
        size_t bytes = (std::wcslen(path) + 1) * sizeof(wchar_t);
        *result = static_cast<LPWSTR>(::CoTaskMemAlloc(bytes));
        if (!*result) return E_OUTOFMEMORY;
        std::memcpy(*result, path, bytes);
        return S_OK;
    }
    return E_INVALIDARG;
}

// XP has one version resource in the file. FileVersionInfo requests
// FILE_VER_GET_LOCALISED for size and LOCALISED | NEUTRAL for the data.
DWORD WINAPI version_size(DWORD flags, LPCWSTR path, LPDWORD handle)
{
    if (flags != 1) { ::SetLastError(ERROR_NOT_SUPPORTED); return 0; }
    using Size = DWORD (WINAPI*)(LPCWSTR, LPDWORD);
    auto size = reinterpret_cast<Size>(::GetProcAddress(version(), "GetFileVersionInfoSizeW"));
    return size ? size(path, handle) : 0;
}

BOOL WINAPI version_data(DWORD flags, LPCWSTR path, DWORD handle, DWORD length, void* data)
{
    if (flags != 3) { ::SetLastError(ERROR_NOT_SUPPORTED); return FALSE; }
    using Get = BOOL (WINAPI*)(LPCWSTR, DWORD, DWORD, void*);
    auto get = reinterpret_cast<Get>(::GetProcAddress(version(), "GetFileVersionInfoW"));
    return get ? get(path, handle, length, data) : FALSE;
}
}

void* dn2cpp_xp::shell_import(const char* assembly, const char* module, const char* entry)
{
    if (!std::strcmp(module, "shell32.dll") && !std::strcmp(assembly, "System.Private.CoreLib")
        && !std::strcmp(entry, "SHGetKnownFolderPath") && shell())
    {
        auto native = ::GetProcAddress(shell(), entry);
        return native ? reinterpret_cast<void*>(native) : reinterpret_cast<void*>(&folder_path);
    }
    if (!std::strcmp(module, "version.dll") && !std::strcmp(assembly, "System.Diagnostics.FileVersionInfo")
        && version())
    {
        if (auto native = ::GetProcAddress(version(), entry)) return reinterpret_cast<void*>(native);
        if (!std::strcmp(entry, "GetFileVersionInfoSizeExW")) return reinterpret_cast<void*>(&version_size);
        if (!std::strcmp(entry, "GetFileVersionInfoExW")) return reinterpret_cast<void*>(&version_data);
    }
    return nullptr;
}
#endif
