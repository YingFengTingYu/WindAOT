namespace WindAOT;

internal static partial class RuntimeText
{
    internal const string DesktopSockets = """
        struct HttpHandle {
            std::atomic<HINTERNET> handle;
            HttpHandle() : handle(nullptr) {}
            HINTERNET get() const { return handle.load(); }
            void close() { auto h = handle.exchange(nullptr); if (h) WinHttpCloseHandle(h); }
            ~HttpHandle() { close(); }
        };
        struct WinSocket : Resource {
            HttpHandle session, connection, request, socket;
            std::atomic<bool> stopped;
            WinSocket() : stopped(false) {}
            void abort() {
                stopped.store(true);
                socket.close();
                request.close();
            }
            DWORD connect(const UriInfo& url) {
                if (stopped.load()) return ERROR_OPERATION_ABORTED;
                if (url.scheme != L"ws" && url.scheme != L"wss") return ERROR_WINHTTP_UNRECOGNIZED_SCHEME;
                if (session.get()) return ERROR_ALREADY_INITIALIZED;
                bool secure = url.scheme == L"wss";
                session.handle.store(WinHttpOpen(L"WindAOT/1", WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, nullptr, nullptr, 0));
                if (!session.get()) return GetLastError();
                WinHttpSetTimeouts(session.get(), 5000, 10000, 10000, 30000);
                INTERNET_PORT port = INTERNET_PORT(url.port ? url.port : (secure ? 443u : 80u));
                connection.handle.store(WinHttpConnect(session.get(), url.host.c_str(), port, 0));
                if (!connection.get()) return GetLastError();
                request.handle.store(WinHttpOpenRequest(connection.get(), L"GET", url.target.empty() ? L"/" : url.target.c_str(),
                    nullptr, WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, secure ? WINHTTP_FLAG_SECURE : 0));
                if (stopped.load()) { abort(); return ERROR_OPERATION_ABORTED; }
                auto h = request.get();
                if (!h || !WinHttpSetOption(h, WINHTTP_OPTION_UPGRADE_TO_WEB_SOCKET, nullptr, 0)) return GetLastError();
                if (!WinHttpSendRequest(h, nullptr, 0, nullptr, 0, 0, 0) || !WinHttpReceiveResponse(h, nullptr)) return GetLastError();
                DWORD status = 0, size = sizeof(status);
                if (!WinHttpQueryHeaders(h, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER, nullptr, &status, &size, nullptr))
                    return GetLastError();
                if (status != 101) return ERROR_WINHTTP_INVALID_SERVER_RESPONSE;
                socket.handle.store(WinHttpWebSocketCompleteUpgrade(h, 0));
                DWORD result = socket.get() ? 0 : GetLastError();
                request.close();
                if (stopped.load()) { abort(); return ERROR_OPERATION_ABORTED; }
                return result;
            }
        };
        static uint32_t socket_connect(Ref socket, Ref address) {
            auto transport = resource<WinSocket>(socket);
            auto uri = resource<UriInfo>(address);
            if (!uri) return ERROR_INVALID_PARAMETER;
            NativeWait wait;
            return transport->connect(*uri);
        }
        static void socket_abort(Ref socket) {
            auto transport = resource<WinSocket>(socket);
            NativeWait wait;
            transport->abort();
        }
        static uint32_t socket_send(Ref socket, const byte* buffer, uint32_t type, bool final) {
            auto handle = resource<WinSocket>(socket)->socket.get();
            if (!handle) return ERROR_INVALID_HANDLE;
            auto kind = type == 1 ? (final ? WINHTTP_WEB_SOCKET_BINARY_MESSAGE_BUFFER_TYPE : WINHTTP_WEB_SOCKET_BINARY_FRAGMENT_BUFFER_TYPE)
                                  : (final ? WINHTTP_WEB_SOCKET_UTF8_MESSAGE_BUFFER_TYPE : WINHTTP_WEB_SOCKET_UTF8_FRAGMENT_BUFFER_TYPE);
            NativeWait wait;
            return WinHttpWebSocketSend(handle, kind, span_ptr(buffer), span_length(buffer));
        }
        static uint32_t socket_receive(Ref socket, const byte* buffer, byte* size, byte* type, byte* end) {
            auto handle = resource<WinSocket>(socket)->socket.get();
            if (!handle) return ERROR_INVALID_HANDLE;
            WINHTTP_WEB_SOCKET_BUFFER_TYPE kind = WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE;
            DWORD count = 0, status;
            {
                NativeWait wait;
                status = WinHttpWebSocketReceive(handle, span_ptr(buffer), span_length(buffer), &count, &kind);
            }
            store<uint32_t>(size, count);
            store<uint32_t>(type, kind == WINHTTP_WEB_SOCKET_CLOSE_BUFFER_TYPE ? 2u :
                (kind == WINHTTP_WEB_SOCKET_BINARY_MESSAGE_BUFFER_TYPE || kind == WINHTTP_WEB_SOCKET_BINARY_FRAGMENT_BUFFER_TYPE) ? 1u : 0u);
            store<byte>(end, kind != WINHTTP_WEB_SOCKET_BINARY_FRAGMENT_BUFFER_TYPE && kind != WINHTTP_WEB_SOCKET_UTF8_FRAGMENT_BUFFER_TYPE);
            return status;
        }
        """;
}
