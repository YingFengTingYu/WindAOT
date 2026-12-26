namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopFiles = """
        struct FileInfoData : Resource {
            Text path;
            bool directory;
            FileInfoData(const Text& name, bool dir) : path(name), directory(dir) {}
        };
        static void io_failure(DWORD code) {
            uint32_t type = code == ERROR_FILE_NOT_FOUND ? E_FileNotFoundException :
                            code == ERROR_PATH_NOT_FOUND ? E_DirectoryNotFoundException :
                            code == ERROR_ACCESS_DENIED ? E_UnauthorizedAccessException :
                            code == ERROR_FILENAME_EXCED_RANGE ? E_PathTooLongException : E_IOException;
            Ref ex = native_error(type, code, nullptr);
            if (ex) { ex->length = uint32_t(HRESULT_FROM_WIN32(code)); error = ex; }
        }
        // CreateDirectoryW reserves 12 characters below MAX_PATH on processes without long-path awareness.
        static Text native_file_path(Text full) {
            if (full.size() >= MAX_PATH - 12 && !device_path(full)) {
                if (drive_path(full)) full.insert(0, L"\\\\?\\");
                else full.replace(0, 2, L"\\\\?\\UNC\\");
            }
            return full;
        }
        static Ref native_file_path(Ref path) {
            return path->length < MAX_PATH - 12 ? path : from_wide(native_file_path(wide(path)));
        }
        static bool file_exists(const Text& path, bool directory) {
            if (path.empty() || (!directory && directory_sep(path.back()))) return false;
            DWORD attributes = GetFileAttributesW(native_file_path(path).c_str());
            return attributes != INVALID_FILE_ATTRIBUTES && ((attributes & FILE_ATTRIBUTE_DIRECTORY) != 0) == directory;
        }
        static bool file_exists(Ref path, bool directory) { return file_exists(absolute_path(path, false), directory); }
        static uint32_t file_attributes(Ref path) {
            Text s = native_file_path(absolute_path(path));
            if (error) return 0;
            DWORD attributes = GetFileAttributesW(s.c_str());
            if (attributes == INVALID_FILE_ATTRIBUTES) io_failure(GetLastError());
            return attributes;
        }
        static bool ensure_directory(const Text& dir) {
            DWORD attributes = GetFileAttributesW(dir.c_str());
            if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY)) return true;
            size_t n = dir.size();
            while (n > 0 && directory_sep(dir[n-1])) --n;
            if (!n || n <= path_root(dir)) { raise(E_DirectoryNotFoundException); return false; }
            size_t k = dir.find_last_of(L"\\/", n-1);
            if (k != Text::npos && k >= path_root(dir) && !ensure_directory(dir.substr(0, k))) return false;
            if (CreateDirectoryW(dir.c_str(), nullptr)) return true;
            DWORD code = GetLastError();
            if (code == ERROR_ALREADY_EXISTS) {
                attributes = GetFileAttributesW(dir.c_str());
                if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY)) return true;
            }
            io_failure(code);
            return false;
        }
        static Ref file_info(uint32_t type, Ref path, bool directory, bool make) {
            Text s = absolute_path(path);
            if (error || (make && !ensure_directory(native_file_path(s)))) return nullptr;
            Ref r = allocate(type, 0);
            if (r) set_resource(r, new FileInfoData(s, directory));
            return r;
        }
        static bool file_info_exists(Ref r) {
            auto info = resource<FileInfoData>(r);
            return file_exists(info->path, info->directory);
        }
        static Ref file_info_name(Ref r) {
            auto info = resource<FileInfoData>(r);
            const Text& path = info->path;
            size_t end = path.size(), root = path_root(path);
            if (info->directory) while (end > root && directory_sep(path[end-1])) --end;
            size_t start = end;
            while (start > root && !directory_sep(path[start-1])) --start;
            if (info->directory && end == root) start = 0;
            return from_wide(path.data()+start, end-start);
        }
        static uint64_t file_attribute(Ref r, bool time) {
            WIN32_FILE_ATTRIBUTE_DATA info = {};
            Text path = native_file_path(resource<FileInfoData>(r)->path);
            if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &info)) {
                io_failure(GetLastError());
                return 0;
            }
            if (time) return (load<uint64_t>(&info.ftLastWriteTime) + 504911232000000000ull) | 0x4000000000000000ull;
            return (uint64_t(info.nFileSizeHigh) << 32) | info.nFileSizeLow;
        }
        static void delete_file(const Text& path) {
            Text name = native_file_path(path);
            if (error || DeleteFileW(name.c_str())) return;
            DWORD code = GetLastError();
            if (code != ERROR_FILE_NOT_FOUND) io_failure(code);
        }
        static void delete_directory(const Text& path) {
            Text name = native_file_path(path);
            if (error || RemoveDirectoryW(name.c_str())) return;
            DWORD code = GetLastError();
            io_failure(code == ERROR_FILE_NOT_FOUND ? ERROR_PATH_NOT_FOUND : code);
        }
        static void delete_info(Ref r) {
            auto info = resource<FileInfoData>(r);
            if (info->directory) delete_directory(info->path);
            else delete_file(info->path);
        }
        static void move_file(Ref from, Ref to, bool overwrite) {
            Text source = native_file_path(absolute_path(from));
            if (error) return;
            Text destination = native_file_path(absolute_path(to));
            if (!error && !MoveFileExW(source.c_str(), destination.c_str(), MOVEFILE_COPY_ALLOWED | (overwrite ? MOVEFILE_REPLACE_EXISTING : 0)))
                io_failure(GetLastError());
        }
        static uint32_t file_read_at(Ref file, const byte* destination, uint64_t position) {
            if (signed_bits(position) < 0) { raise(E_ArgumentOutOfRangeException); return 0; }
            if (!span_length(destination)) return 0;
            HANDLE handle = reinterpret_cast<HANDLE>(safe_value(file));
            OVERLAPPED offset = {};
            offset.Offset = DWORD(position);
            offset.OffsetHigh = DWORD(position >> 32);
            DWORD count = 0, code = 0;
            {
                NativeWait pause;
                if (!ReadFile(handle, span_ptr(destination), span_length(destination), &count, &offset)) {
                    code = GetLastError();
                    if (code == ERROR_IO_PENDING)
                        code = GetOverlappedResult(handle, &offset, &count, TRUE) ? 0 : GetLastError();
                }
            }
            if (code && code != ERROR_HANDLE_EOF) io_failure(code);
            return count;
        }
        struct EmbeddedData {
            uint32_t assembly;
            const wchar_t* key;
            const byte* data;
            uint32_t size;
        };
        static Ref resource_bytes(uint32_t assembly, Ref name, const EmbeddedData* table, uint32_t type) {
            Text key = wide(name);
            for (auto item = table; item->key; ++item)
                if (item->assembly == assembly && key == item->key) return raw_bytes(item->data, item->size, type);
            return nullptr;
        }
        static Ref resource_names(uint32_t assembly, const EmbeddedData* table, uint32_t type) {
            uint32_t n = 0;
            for (auto item = table; item->key; ++item) if (item->assembly == assembly) ++n;
            Ref names = new_array(type, n, sizeof(Ref));
            Root roots[] = {{&names, false}};
            Frame frame(roots);
            uint32_t i = 0;
            if (names) for (auto item = table; item->key && !error; ++item)
                if (item->assembly == assembly) store(data(names) + i++ * sizeof(Ref), from_wide(item->key));
            return names;
        }
        """;
}
