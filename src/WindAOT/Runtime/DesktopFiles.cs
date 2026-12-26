namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopFiles = """
        struct FileInfoData : Resource {
            Text path;
            explicit FileInfoData(const Text& name) : path(name) {}
        };
        static void io_failure(DWORD code) {
            uint32_t type = code == ERROR_FILE_NOT_FOUND ? E_FileNotFoundException :
                            code == ERROR_PATH_NOT_FOUND ? E_DirectoryNotFoundException :
                            code == ERROR_ACCESS_DENIED ? E_UnauthorizedAccessException :
                            code == ERROR_FILENAME_EXCED_RANGE ? E_PathTooLongException : E_IOException;
            Ref ex = native_error(type, code, nullptr);
            if (ex) { ex->length = uint32_t(HRESULT_FROM_WIN32(code)); error = ex; }
        }
        static bool file_exists(Ref path) {
            if (!path || !path->length) return false;
            DWORD attributes = GetFileAttributesW(wptr(path));
            return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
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
        static Ref info_path(uint32_t type, const Text& s) {
            Ref r = allocate(type, 0);
            if (r) set_resource(r, new FileInfoData(s));
            return r;
        }
        static Ref file_info(uint32_t type, Ref path, bool make) {
            Text s = absolute_path(path);
            if (error || (make && !ensure_directory(s))) return nullptr;
            return info_path(type, s);
        }
        static uint64_t file_attribute(Ref r, bool time) {
            WIN32_FILE_ATTRIBUTE_DATA info = {};
            if (!GetFileAttributesExW(resource<FileInfoData>(r)->path.c_str(), GetFileExInfoStandard, &info)) {
                io_failure(GetLastError());
                return 0;
            }
            if (time) return (load<uint64_t>(&info.ftLastWriteTime) + 504911232000000000ull) | 0x4000000000000000ull;
            return (uint64_t(info.nFileSizeHigh) << 32) | info.nFileSizeLow;
        }
        static void delete_file(const Text& path) {
            if (DeleteFileW(path.c_str())) return;
            DWORD code = GetLastError();
            if (code != ERROR_FILE_NOT_FOUND) io_failure(code);
        }
        static void move_file(Ref from, Ref to, bool overwrite) {
            if (!MoveFileExW(wptr(from), wptr(to), MOVEFILE_COPY_ALLOWED | (overwrite ? MOVEFILE_REPLACE_EXISTING : 0)))
                io_failure(GetLastError());
        }
        static Ref enumerate_files(Ref r, Ref pattern, uint32_t array_type, uint32_t item_type) {
            const Text& directory = resource<FileInfoData>(r)->path;
            WIN32_FIND_DATAW info = {};
            HANDLE h = FindFirstFileW(combine_text(directory, wide(pattern)).c_str(), &info);
            std::vector<Text> paths;
            if (h == INVALID_HANDLE_VALUE) {
                DWORD code = GetLastError();
                if (code != ERROR_FILE_NOT_FOUND) { io_failure(code); return nullptr; }
            } else {
                do {
                    if (!(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
                        paths.push_back(combine_text(directory, info.cFileName));
                } while (FindNextFileW(h, &info));
                DWORD code = GetLastError();
                FindClose(h);
                if (code != ERROR_NO_MORE_FILES) { io_failure(code); return nullptr; }
            }
            Ref values = new_array(array_type, paths.size(), sizeof(Ref));
            Root roots[] = {{&values, false}};
            Frame frame(roots);
            if (values) for (size_t i = 0; i < paths.size() && !error; ++i)
                store(data(values)+i*sizeof(Ref), info_path(item_type, paths[i]));
            return values;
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
