// DnHttp's native call ABI for UWP. WinHTTP owns TLS and enforces the
// AppContainer's network capabilities. No application or GC pointers escape
// an ABI call, including during cancellation.
#include "dn2cpp_core.h"
#include "dn2cpp_wait_condition.h"
#include <windows.h>
#include <winhttp.h>
#include <algorithm>
#include <utility>
#include <vector>

namespace
{
using Headers = std::vector<std::pair<std::string, std::string>>;

constexpr DWORD proxyAccess(int32_t options)
{
    return (options & DN2CPP_HTTP_DISABLE_PROXY) ? WINHTTP_ACCESS_TYPE_NO_PROXY : WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY;
}

std::wstring wide(const char* value)
{
    int n = value ? MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value, -1, nullptr, 0) : 0;
    if (!n) throw "WinHTTP requires valid UTF-8 input.";
    std::wstring result(n, 0);
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, value, -1, &result[0], n))
        throw "Invalid UTF-8 in HTTP request.";
    result.pop_back();
    return result;
}

std::string narrow(const wchar_t* value, int length)
{
    if (!length) return {};
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value, length, nullptr, 0, nullptr, nullptr);
    if (!n) throw "Invalid Unicode in HTTP response.";
    std::string result(n, 0);
    if (!WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, value, length, &result[0], n, nullptr, nullptr))
        throw "Invalid Unicode in HTTP response.";
    return result;
}

bool token(const std::string& text)
{
    return !text.empty() && text.find_first_not_of(
        "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ!#$%&'*+-.^_`|~") == std::string::npos;
}

std::string trim(const std::string& text)
{
    size_t first = text.find_first_not_of(" \t");
    return first == std::string::npos ? "" : text.substr(first, text.find_last_not_of(" \t") - first + 1);
}

uint64_t contentLength(const std::string& value)
{
    uint64_t n = 0;
    if (value.empty()) throw "Missing Content-Length value.";
    for (char digit : value)
    {
        if (digit < '0' || digit > '9' || n > (UINT64_MAX - (digit - '0')) / 10)
            throw "Invalid HTTP Content-Length.";
        n = n * 10 + digit - '0';
    }
    return n;
}

const char* field(const Headers& fields, int32_t index, bool name)
{
    if (index < 0 || static_cast<size_t>(index) >= fields.size()) return nullptr;
    return (name ? fields[index].first : fields[index].second).c_str();
}
}

struct Dn2CppHttp2Call
{
    HINTERNET session = nullptr, connection = nullptr, request = nullptr;
    std::vector<uint8_t> upload;
    uint8_t buffer[16384];
    DWORD next = 0, available = 0;
    int32_t requested = 0, policy = 0, status = 0, version = 0;
    std::atomic<bool> ready{false}, eos{false};
    bool head = false, lengthKnown = false;
    bool declaredTrailers = false, canReadTrailers = false;
    uint64_t remaining = 0;
    std::string reason;
    Headers headers, trailers;

    // One operation in flight. Never hold the callback lock across a
    // WinHTTP call: even an asynchronous call can notify synchronously.
    std::mutex reader, dispatch, state;
    Dn2CppCondition changed;
    bool callbackAttached = false, closed = false;
    DWORD completion = 0, received = 0;
    char error[196] = {};
    const bool allocationFailed;

    explicit Dn2CppHttp2Call(bool exhausted = false) : allocationFailed(exhausted)
    {
        if (exhausted) failLocked("WinHTTP request allocation failed.");
    }

    void failLocked(const char* cause, DWORD code = 0)
    {
        if (error[0]) return;
        if (code) std::snprintf(error, sizeof(error), "%s (WinHTTP error %lu)", cause, code);
        else std::snprintf(error, sizeof(error), "%s", cause);
        changed.notify_all();
    }

    void fail(const char* cause, DWORD code = 0)
    {
        std::lock_guard<std::mutex> lock(state);
        failLocked(cause, code);
    }

    static void CALLBACK notify(HINTERNET, DWORD_PTR context, DWORD event, void* info, DWORD size)
    {
        auto* call = reinterpret_cast<Dn2CppHttp2Call*>(context);
        if (!call) return;
        std::lock_guard<std::mutex> lock(call->state);
        if (event == WINHTTP_CALLBACK_STATUS_HANDLE_CLOSING)
            call->closed = true;
        else if (event == WINHTTP_CALLBACK_STATUS_REQUEST_ERROR)
            call->failLocked("Asynchronous HTTP request failed", static_cast<WINHTTP_ASYNC_RESULT*>(info)->dwError);
        else
        {
            if (event == WINHTTP_CALLBACK_STATUS_DATA_AVAILABLE) call->received = *static_cast<DWORD*>(info);
            if (event == WINHTTP_CALLBACK_STATUS_READ_COMPLETE) call->received = size;
            call->completion = event;
        }
        call->changed.notify_all();
    }

    bool wait(DWORD event, DWORD* bytes = nullptr)
    {
        std::unique_lock<std::mutex> lock(state);
        changed.wait(lock, [&] { return error[0] || completion == event; });
        if (!error[0] && bytes) *bytes = received;
        completion = 0;
        return !error[0];
    }

    void open(const char* method, const char* url, const char* const* lines, int32_t count,
              int32_t mode, const uint8_t* body, int32_t length, int32_t idle, int32_t lifetime,
              int32_t maxConnections, int32_t options)
    {
        if (!method || !token(method) || !url || !*url || count < 0 || (count && !lines))
            throw "Invalid HTTP method, URL or headers.";
        if (mode == 2) throw "UWP WinHTTP requires a known request body length. Streaming uploads are unsupported.";
        if ((mode != 0 && mode != 1) || length < 0 || (mode == 1 && length && !body))
            throw "Invalid HTTP request body.";
        // WinHTTP manages connection reuse. Accept the DnHttp defaults
        // (60 seconds idle, unlimited lifetime) or unspecified values.
        if ((idle && idle != 60) || lifetime || maxConnections || (options & DN2CPP_HTTP_MULTIPLE_H2))
            throw "UWP WinHTTP does not support custom connection pooling settings.";
        if (mode == 1 && length) upload.assign(body, body + length);
        if (requested == 0) requested = 11;
        if ((requested != 10 && requested != 11 && requested != 20) || policy < 0 || policy > 2)
            throw "Unsupported HTTP version or version policy for UWP WinHTTP.";
        head = !strcmp(method, "HEAD");
        std::wstring address = wide(url);
        size_t fragment = address.find(L'#');
        if (fragment != std::wstring::npos) address.resize(fragment);
        if (address.find_first_of(L"\r\n\t ") != std::wstring::npos)
            throw "Expected an escaped absolute HTTP(S) URL.";
        URL_COMPONENTS uri = {};
        uri.dwStructSize = sizeof(uri);
        uri.dwHostNameLength = uri.dwUrlPathLength = uri.dwExtraInfoLength = DWORD(-1);
        if (!WinHttpCrackUrl(address.c_str(), 0, ICU_REJECT_USERPWD, &uri) || !uri.dwHostNameLength ||
            (uri.nScheme != INTERNET_SCHEME_HTTP && uri.nScheme != INTERNET_SCHEME_HTTPS))
            throw "Expected an absolute HTTP(S) URL without credentials.";
        const bool secure = uri.nScheme == INTERNET_SCHEME_HTTPS;
        const bool requireH2 = requested == 20 && policy != 0;
        if (requireH2 && !secure) throw "UWP WinHTTP does not support cleartext HTTP/2.";
        std::wstring host(uri.lpszHostName, uri.dwHostNameLength);
        std::wstring path = uri.dwUrlPathLength ? std::wstring(uri.lpszUrlPath, uri.dwUrlPathLength) : L"/";
        if (uri.dwExtraInfoLength) path.append(uri.lpszExtraInfo, uri.dwExtraInfoLength);

        session = WinHttpOpen(nullptr, proxyAccess(options), nullptr, nullptr, WINHTTP_FLAG_ASYNC);
        if (!session) return fail("WinHttpOpen", GetLastError());
        // On systems with HTTP/2 trailer support, wait for END_STREAM even
        // when a Content-Length was supplied. This has no effect on HTTP/1.
        BOOL requireEnd = TRUE;
        canReadTrailers = WinHttpSetOption(session, WINHTTP_OPTION_REQUIRE_STREAM_END,
                                            &requireEnd, sizeof(requireEnd)) != FALSE;
        connection = WinHttpConnect(session, host.c_str(), uri.nPort, 0);
        if (!connection) return fail("WinHttpConnect", GetLastError());
        std::wstring verb = wide(method);
        request = WinHttpOpenRequest(connection, verb.c_str(), path.c_str(),
            requested == 10 ? L"HTTP/1.0" : L"HTTP/1.1", nullptr, nullptr,
            WINHTTP_FLAG_ESCAPE_DISABLE | (secure ? WINHTTP_FLAG_SECURE : 0));
        if (!request) return fail("WinHttpOpenRequest", GetLastError());
        // Leave Schannel's certificate, host and TLS policy intact. Do not
        // replay requests, forward credentials or follow a new destination.
        DWORD disabled = WINHTTP_DISABLE_REDIRECTS | WINHTTP_DISABLE_COOKIES | WINHTTP_DISABLE_AUTHENTICATION;
        if (!WinHttpSetOption(request, WINHTTP_OPTION_DISABLE_FEATURE, &disabled, sizeof(disabled)))
            return fail("Disabling automatic redirects, cookies and authentication", GetLastError());
        DWORD protocols = secure && (requested == 20 || policy == 2) ? WINHTTP_PROTOCOL_FLAG_HTTP2 : 0;
        if (!WinHttpSetOption(request, WINHTTP_OPTION_ENABLE_HTTP_PROTOCOL, &protocols, sizeof(protocols)))
            return fail("Setting HTTP protocol", GetLastError());
        if (requireH2)
        {
            BOOL required = TRUE;
            if (!WinHttpSetOption(request, WINHTTP_OPTION_HTTP_PROTOCOL_REQUIRED, &required, sizeof(required)))
                return fail("Requiring HTTP/2 before sending", GetLastError());
        }
        bool explicitLength = false;
        for (int32_t i = 0; i < count; ++i)
        {
            std::string line = lines[i] ? lines[i] : "";
            size_t colon = line.find(':');
            std::string name = line.substr(0, colon);
            if (colon == std::string::npos || !token(name) || line.find_first_of("\r\n") != std::string::npos)
                throw "Invalid HTTP header.";
            if (!_stricmp(name.c_str(), "Content-Length"))
            {
                if (explicitLength || contentLength(trim(line.substr(colon + 1))) != upload.size())
                    throw "Duplicate or mismatched request Content-Length.";
                explicitLength = true;
                continue; // WinHttpSendRequest owns the framing.
            }
            if (!_stricmp(name.c_str(), "Transfer-Encoding") || !_stricmp(name.c_str(), "Host"))
                throw "UWP WinHTTP does not allow overriding Host or Transfer-Encoding.";
            if (!_stricmp(name.c_str(), "TE") && (!canReadTrailers || !secure || (requested < 20 && policy != 2)))
                throw "WinHTTP response trailers require HTTP/2 and Windows 11.";
            auto header = wide(line.c_str());
            if (!WinHttpAddRequestHeaders(request, header.c_str(), (DWORD)header.size(), WINHTTP_ADDREQ_FLAG_ADD))
                return fail("WinHttpAddRequestHeaders", GetLastError());
        }
        DWORD_PTR context = reinterpret_cast<DWORD_PTR>(this);
        if (!WinHttpSetOption(request, WINHTTP_OPTION_CONTEXT_VALUE, &context, sizeof(context)))
            return fail("Setting WinHTTP request context", GetLastError());
        DWORD flags = WINHTTP_CALLBACK_FLAG_HANDLES | WINHTTP_CALLBACK_FLAG_REQUEST_ERROR |
            WINHTTP_CALLBACK_FLAG_SENDREQUEST_COMPLETE | WINHTTP_CALLBACK_FLAG_HEADERS_AVAILABLE |
            WINHTTP_CALLBACK_FLAG_DATA_AVAILABLE | WINHTTP_CALLBACK_FLAG_READ_COMPLETE;
        if (WinHttpSetStatusCallback(request, notify, flags, 0) == WINHTTP_INVALID_STATUS_CALLBACK)
            return fail("WinHttpSetStatusCallback", GetLastError());
        callbackAttached = true;
        DWORD bytes = static_cast<DWORD>(upload.size());
        if (!WinHttpSendRequest(request, nullptr, 0, bytes ? upload.data() : nullptr, bytes, bytes, context))
            fail("WinHttpSendRequest", GetLastError());
    }

    void parseStatus(const std::string& line)
    {
        auto start = line.find(' ');
        std::string protocol = line.substr(0, start);
        version = protocol == "HTTP/1.1" ? 11 : protocol == "HTTP/1.0" ? 10 :
                  protocol == "HTTP/2" || protocol == "HTTP/2.0" ? 20 : 0;
        // WinHTTP can synthesize an HTTP/1.1 status line on an h2 stream.
        DWORD protocols = 0, bytes = sizeof(protocols);
        if (WinHttpQueryOption(request, WINHTTP_OPTION_HTTP_PROTOCOL_USED, &protocols, &bytes) &&
            (protocols & WINHTTP_PROTOCOL_FLAG_HTTP2)) version = 20;
        if (!version || (policy == 0 && version > requested) || (policy == 1 && version != requested) ||
            (policy == 2 && version < requested))
            throw "The negotiated HTTP version does not satisfy the request policy.";
        if (start == std::string::npos || line.size() < start + 4 ||
            (line.size() > start + 4 && line[start + 4] != ' '))
            throw "Invalid HTTP response status.";
        status = static_cast<int32_t>(contentLength(line.substr(start + 1, 3)));
        if (status < 100) throw "Invalid HTTP response code.";
        if (line.size() > start + 4) reason = line.substr(start + 5);
    }

    bool query(bool trailing)
    {
        DWORD query = WINHTTP_QUERY_RAW_HEADERS_CRLF;
        if (trailing)
        {
            // The WinHTTP API does not surface HTTP/1.1 chunk trailers.
            if (!canReadTrailers || version < 20)
            {
                if (declaredTrailers) throw "WinHTTP response trailers require HTTP/2 and Windows 11.";
                return true;
            }
            query |= WINHTTP_QUERY_FLAG_TRAILERS;
        }
        DWORD bytes = 0;
        if (!WinHttpQueryHeaders(request, query, nullptr, nullptr, &bytes, nullptr))
        {
            DWORD code = GetLastError();
            if (trailing && code == ERROR_WINHTTP_HEADER_NOT_FOUND) return true;
            if (code != ERROR_INSUFFICIENT_BUFFER)
            {
                fail("WinHttpQueryHeaders", code);
                return false;
            }
        }
        std::vector<wchar_t> data(bytes / sizeof(wchar_t) + 1);
        if (!WinHttpQueryHeaders(request, query, nullptr, data.data(), &bytes, nullptr))
        {
            fail("Reading WinHTTP headers", GetLastError());
            return false;
        }
        std::string raw = narrow(data.data(), static_cast<int>(bytes / sizeof(wchar_t)));
        Headers& fields = trailing ? trailers : headers;
        bool chunked = false;
        for (size_t at = 0; at < raw.size(); )
        {
            size_t end = raw.find("\r\n", at);
            std::string line = raw.substr(at, end - at);
            if (line.empty()) break;
            if (!at && !trailing) parseStatus(line);
            else
            {
                size_t colon = line.find(':');
                std::string name = line.substr(0, colon);
                if (colon == std::string::npos || !token(name)) throw "Invalid HTTP response header.";
                std::string value = trim(line.substr(colon + 1));
                if (!trailing && !_stricmp(name.c_str(), "Content-Length"))
                {
                    remaining = contentLength(value);
                    lengthKnown = !head && status != 204 && status != 304;
                }
                if (!_stricmp(name.c_str(), "Transfer-Encoding")) chunked = true;
                if (!_stricmp(name.c_str(), "Trailer")) declaredTrailers = true;
                fields.emplace_back(std::move(name), std::move(value));
            }
            if (end == std::string::npos) break;
            at = end + 2;
        }
        if (!trailing && !status) throw "Missing HTTP response status.";
        if (chunked) lengthKnown = false;
        return true;
    }

    bool waitHeaders()
    {
        std::lock_guard<std::mutex> single(reader);
        if (ready) return true;
        if (!wait(WINHTTP_CALLBACK_STATUS_SENDREQUEST_COMPLETE)) return false;
        {
            std::lock_guard<std::mutex> lock(dispatch);
            if (!request) return false;
            if (!WinHttpReceiveResponse(request, nullptr)) fail("WinHttpReceiveResponse", GetLastError());
        }
        if (!wait(WINHTTP_CALLBACK_STATUS_HEADERS_AVAILABLE)) return false;
        std::lock_guard<std::mutex> lock(dispatch);
        ready = request && query(false);
        return ready;
    }

    int32_t read(uint8_t* out, int32_t capacity)
    {
        std::lock_guard<std::mutex> single(reader);
        if (!ready || capacity < 0 || (!out && capacity)) throw "Invalid WinHTTP read.";
        if (eos) return 0;
        if (next == available)
        {
            {
                std::lock_guard<std::mutex> lock(state);
                if (error[0]) return -1;
            }
            next = available = 0;
            // A large read can otherwise wait for the entire requested
            // length while the server is holding a stream open. Always
            // issue ReadData even on zero availability to confirm EOS.
            DWORD pending = 0;
            {
                std::lock_guard<std::mutex> lock(dispatch);
                if (!request) return -1;
                if (!WinHttpQueryDataAvailable(request, nullptr))
                    fail("WinHttpQueryDataAvailable", GetLastError());
            }
            if (!wait(WINHTTP_CALLBACK_STATUS_DATA_AVAILABLE, &pending)) return -1;
            {
                std::lock_guard<std::mutex> lock(dispatch);
                if (!request) return -1;
                DWORD wanted = pending ? std::min<DWORD>(pending, sizeof(buffer)) : 1;
                if (!WinHttpReadData(request, buffer, wanted, nullptr))
                    fail("WinHttpReadData", GetLastError());
            }
            DWORD bytes = 0;
            if (!wait(WINHTTP_CALLBACK_STATUS_READ_COMPLETE, &bytes)) return -1;
            if (lengthKnown && (bytes > remaining || (!bytes && remaining)))
                throw "Response length differs from Content-Length.";
            available = bytes;
            if (lengthKnown) remaining -= available;
            if (!available)
            {
                std::lock_guard<std::mutex> lock(dispatch);
                if (!request || !query(true)) return -1;
                eos = true;
                return 0;
            }
        }
        // A zero-byte availability probe waits without consuming data.
        DWORD count = std::min<DWORD>(available - next, capacity);
        if (count) memcpy(out, buffer + next, count);
        next += count;
        return static_cast<int32_t>(count);
    }

    void close()
    {
        std::lock_guard<std::mutex> lock(dispatch);
        if (!request) return;
        if (!eos) fail("HTTP request aborted.");
        WinHttpCloseHandle(request);
        request = nullptr;
    }
};

Dn2CppHttp2Call* dn2cpp_http2_call_open(const char* method, const char* url, const char* const* headers,
    int32_t count, int32_t mode, const uint8_t* body, int32_t length, int32_t version, int32_t policy,
    int32_t idle, int32_t lifetime, int32_t maxConnections, int32_t options)
{
    Dn2CppHttp2Call* c;
    try { c = new Dn2CppHttp2Call; }
    catch (...)
    {
        // The ABI requires a non-null handle even on a failed open.
        static Dn2CppHttp2Call exhausted(true);
        return &exhausted;
    }
    c->requested = version;
    c->policy = policy;
    try { c->open(method, url, headers, count, mode, body, length, idle, lifetime, maxConnections, options); }
    catch (const char* message) { c->fail(message); }
    catch (...) { c->fail("WinHTTP request allocation failed."); }
    return c;
}

// An incremental upload is rejected at open, before any network access.
int32_t dn2cpp_http2_call_write(Dn2CppHttp2Call*, const uint8_t*, int32_t) { return 0; }
int32_t dn2cpp_http2_call_await_send_drain(Dn2CppHttp2Call*) { return 0; }
void dn2cpp_http2_call_finish_send(Dn2CppHttp2Call*) {}

int32_t dn2cpp_http2_call_wait_headers(Dn2CppHttp2Call* c)
{
    if (!c) return 0;
    try { return c->waitHeaders(); }
    catch (const char* message) { c->fail(message); }
    catch (...) { c->fail("WinHTTP response header allocation failed."); }
    return 0;
}

int32_t dn2cpp_http2_call_status(Dn2CppHttp2Call* c) { return c && c->ready ? c->status : 0; }
int32_t dn2cpp_http2_call_http_version(Dn2CppHttp2Call* c) { return c && c->ready ? c->version : 0; }
const char* dn2cpp_http2_call_reason(Dn2CppHttp2Call* c) { return c && c->ready ? c->reason.c_str() : ""; }
const char* dn2cpp_http2_call_error(Dn2CppHttp2Call* c)
{
    if (!c) return "WinHTTP request allocation failed.";
    std::lock_guard<std::mutex> lock(c->state);
    return c->error[0] ? c->error : nullptr;
}

int32_t dn2cpp_http2_call_header_count(Dn2CppHttp2Call* c) { return c && c->ready ? (int32_t)c->headers.size() : 0; }
const char* dn2cpp_http2_call_header_name(Dn2CppHttp2Call* c, int32_t i) { return c && c->ready ? field(c->headers, i, true) : nullptr; }
const char* dn2cpp_http2_call_header_value(Dn2CppHttp2Call* c, int32_t i) { return c && c->ready ? field(c->headers, i, false) : nullptr; }

int32_t dn2cpp_http2_call_read(Dn2CppHttp2Call* c, uint8_t* out, int32_t capacity)
{
    if (!c) return -1;
    try { return c->read(out, capacity); }
    catch (const char* message) { c->fail(message); }
    catch (...) { c->fail("WinHTTP response allocation failed."); }
    return -1;
}

int32_t dn2cpp_http2_call_trailer_count(Dn2CppHttp2Call* c) { return c && c->eos ? (int32_t)c->trailers.size() : 0; }
const char* dn2cpp_http2_call_trailer_name(Dn2CppHttp2Call* c, int32_t i) { return c && c->eos ? field(c->trailers, i, true) : nullptr; }
const char* dn2cpp_http2_call_trailer_value(Dn2CppHttp2Call* c, int32_t i) { return c && c->eos ? field(c->trailers, i, false) : nullptr; }

void dn2cpp_http2_call_abort(Dn2CppHttp2Call* c) { if (c) c->close(); }

void dn2cpp_http2_call_free(Dn2CppHttp2Call* c)
{
    if (!c || c->allocationFailed) return;
    c->close();
    if (c->callbackAttached)
    {
        // WinHTTP may still own both the upload and the read buffer after
        // CloseHandle returns. HANDLE_CLOSING is the last notification.
        std::unique_lock<std::mutex> lock(c->state);
        c->changed.wait(lock, [&] { return c->closed; });
    }
    if (c->connection) WinHttpCloseHandle(c->connection);
    if (c->session) WinHttpCloseHandle(c->session);
    delete c;
}
