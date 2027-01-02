#pragma once
#include <windows.h>
#include <string>

DWORD wind_copy_path(const std::wstring& path, wchar_t* output, DWORD capacity);
bool wind_track_directory(HANDLE handle, const wchar_t* path);
DWORD wind_directory_path(HANDLE handle, wchar_t* output, DWORD capacity);
#ifdef DN2CPP_LEGACY_WINDOWS
bool wind_query_directory(HANDLE handle, bool restart, void* buffer, DWORD length);
bool wind_is_directory(HANDLE handle, const wchar_t* path);
#endif
