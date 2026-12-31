#pragma once
#include <windows.h>

// 8.x has no GetFinalPathNameByHandleW in the app partition. Only paths
// associated with directory handles opened by this host may be looked up.
bool wind_track_directory(HANDLE handle, const wchar_t* path);
DWORD wind_directory_path(HANDLE handle, wchar_t* output, DWORD capacity);
bool wind_query_directory(HANDLE handle, bool restart, void* buffer, DWORD length);
bool wind_is_directory(HANDLE handle, const wchar_t* path);
