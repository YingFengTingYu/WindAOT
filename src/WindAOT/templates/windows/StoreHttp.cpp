// DnHttp for Windows Store and Windows Phone 8.0 / 8.1. All four expose StreamSocket.
// One request per socket, no ambient cookies, credentials, cache or redirects.
// Schannel validates the original peer name. Never retry a failed TLS handshake.
#include "dn2cpp_core.h"
#include "dn2cpp_wait_condition.h"
#include <windows.h>
#include <roapi.h>
#include <robuffer.h>
#include <windows.networking.sockets.h>
#include <windows.storage.streams.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <algorithm>
#include <cstdio>
#include <deque>
#include <memory>
#include <thread>
#include <vector>

namespace {
using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Foundation;
using namespace ABI::Windows::Networking;
using namespace ABI::Windows::Networking::Sockets;
using namespace ABI::Windows::Storage::Streams;
using ::Windows::Storage::Streams::IBufferByteAccess;
typedef std::vector<std::pair<std::string, std::string>> Fields;
const UINT32 blockSize = 16384;
const size_t sendLimit = 1024 * 1024;

struct Failure { const char* message; HRESULT hr; };
void check(HRESULT hr, const char* message)
{
    if (FAILED(hr)) throw Failure{message, hr};
}

// WindowsHost holds an MTA reference throughout CoreApplication.Run. Individual
// calls can be entered on an STA or on different, previously uninitialized workers.
struct Apartment
{
    HRESULT hr;
    Apartment() : hr(RoInitialize(RO_INIT_MULTITHREADED))
    {
        if (hr != RPC_E_CHANGED_MODE) check(hr, "Initializing WinRT for HTTP");
    }
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
};

template<class T> ComPtr<T> factory(const wchar_t* name)
{
    ComPtr<T> result;
    check(RoGetActivationFactory(HStringReference(name).Get(), IID_PPV_ARGS(&result)), "Getting WinRT factory");
    return result;
}

BYTE* bytes(const ComPtr<IBuffer>& buffer)
{
    ComPtr<IBufferByteAccess> access;
    BYTE* data = nullptr;
    check(buffer.As(&access), "Getting HTTP buffer access");
    check(access->Buffer(&data), "Getting HTTP buffer bytes");
    if (!data) throw "Empty HTTP transport buffer.";
    return data;
}

bool equal(const std::string& a, const char* b) { return !_stricmp(a.c_str(), b); }
bool token(const std::string& s)
{
    return !s.empty() && s.find_first_not_of(
        "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ!#$%&'*+-.^_\x60|~") == std::string::npos;
}

void validate(const std::string& s, bool allowTab)
{
    for (unsigned char c : s)
        if (c == 127 || (c < 32 && !(allowTab && c == '\t')))
            throw "Invalid control character in HTTP message.";
}

uint64_t number(const std::string& s, unsigned base)
{
    if (s.empty()) throw "Missing HTTP length or port.";
    uint64_t n = 0;
    for (char c : s)
    {
        unsigned d = c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 :
            c >= 'A' && c <= 'F' ? c - 'A' + 10 : 16;
        if (d >= base || n > (UINT64_MAX - d) / base) throw "Invalid HTTP length or port.";
        n = n * base + d;
    }
    return n;
}

std::pair<std::string, std::string> splitField(const std::string& s)
{
    validate(s, true);
    size_t colon = s.find(':');
    std::string key = s.substr(0, colon);
    if (colon == std::string::npos || !token(key)) throw "Invalid HTTP field name.";
    size_t start = s.find_first_not_of(" \t", colon + 1);
    return std::make_pair(key, start == std::string::npos ? std::string() :
        s.substr(start, s.find_last_not_of(" \t") - start + 1));
}

const char* field(const Fields& fields, int32_t index, bool name)
{
    if (index < 0 || static_cast<size_t>(index) >= fields.size()) return nullptr;
    return (name ? fields[index].first : fields[index].second).c_str();
}

struct Request
{
    std::string host, service, prefix;
    std::vector<uint8_t> body;
    bool tls = false, head = false, streaming = false;
    int requested = 11, policy = 0;

    // Use the same authority for the socket, certificate check and Host. The
    // managed URI supplies the escaped target; keep its path and query intact.
    void prepare(const char* method, std::string url, const char* const* lines, int32_t count,
                 int32_t mode, const uint8_t* data, int32_t length)
    {
        if (!method || !token(method) || !_stricmp(method, "CONNECT") || count < 0 || (count && !lines))
            throw "Invalid HTTP method or headers.";
        if (mode < 0 || mode > 2 || length < 0 || (mode == 1 && length && !data))
            throw "Invalid HTTP request body.";
        if ((requested != 10 && requested != 11 && requested != 20) || policy < 0 || policy > 2 ||
            (requested == 20 && policy != 0))
            throw "StreamSocket HTTP supports HTTP/1.0 and HTTP/1.1 only.";
        const bool http10 = requested == 10 && policy != 2;
        head = !strcmp(method, "HEAD");
        streaming = mode == 2;
        if (http10 && streaming) throw "Chunked requests require HTTP/1.1.";
        if (mode == 1 && length) body.assign(data, data + length);
        validate(url, false);
        size_t hash = url.find('#');
        if (hash != std::string::npos) url.resize(hash);
        tls = !_strnicmp(url.c_str(), "https://", 8);
        size_t start = tls ? 8 : !_strnicmp(url.c_str(), "http://", 7) ? 7 : 0;
        if (!start || url.find_first_of(" \\") != std::string::npos)
            throw "Expected an escaped absolute HTTP(S) URL.";
        size_t end = url.find_first_of("/?", start);
        std::string authority = url.substr(start, end - start);
        if (authority.empty() || authority.find_first_of("@%") != std::string::npos)
            throw "Expected an HTTP authority without credentials or zone identifiers.";
        size_t port = authority.find(':');
        if (authority[0] == '[')
        {
            size_t bracket = authority.find(']');
            if (bracket == std::string::npos || port >= bracket) throw "Invalid IPv6 host.";
            host = authority.substr(1, bracket - 1);
            port = bracket + 1 == authority.size() ? std::string::npos : bracket + 1;
            if (host.find_first_not_of("0123456789abcdefABCDEF:.") != std::string::npos ||
                (port != std::string::npos && authority[port] != ':')) throw "Invalid IPv6 authority.";
        }
        else
        {
            host = authority.substr(0, port);
            if (host.empty() || host.find_first_not_of(
                "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ.-_") != std::string::npos)
                throw "Use an ASCII or IDNA-encoded HTTP hostname.";
        }
        service = port == std::string::npos ? (tls ? "443" : "80") : authority.substr(port + 1);
        uint64_t n = number(service, 10);
        if (!n || n > 65535) throw "Invalid HTTP port.";
        std::string target = end == std::string::npos ? "/" : url.substr(end);
        if (target[0] == '?') target.insert(0, "/");
        prefix = std::string(method) + " " + target + (http10 ? " HTTP/1.0\r\n" : " HTTP/1.1\r\n");
        prefix += "Host: " + authority + "\r\nConnection: close\r\n";
        bool declared = false, transfer = false;
        for (int32_t i = 0; i < count; ++i)
        {
            auto kv = splitField(lines[i] ? lines[i] : "");
            const std::string& key = kv.first;
            if (equal(key, "Host") || equal(key, "Upgrade") || equal(key, "Trailer") ||
                equal(key, "Proxy-Authorization") || equal(key, "Proxy-Connection"))
                throw "Unsupported HTTP request header.";
            if (equal(key, "Connection"))
            {
                if (!equal(kv.second, "close")) throw "Only Connection: close is supported.";
            }
            else if (equal(key, "Content-Length"))
            {
                if (streaming || declared || number(kv.second, 10) != body.size())
                    throw "Duplicate or mismatched request Content-Length.";
                declared = true;
            }
            else if (equal(key, "Transfer-Encoding"))
            {
                if (!streaming || transfer || !equal(kv.second, "chunked")) throw "Unsupported transfer coding.";
                transfer = true;
            }
            else prefix += key + ": " + kv.second + "\r\n";
        }
        if (streaming) prefix += "Transfer-Encoding: chunked\r\n";
        else if (mode == 1 || declared || !strcmp(method, "POST") || !strcmp(method, "PUT") || !strcmp(method, "PATCH"))
        {
            char field[48];
            std::snprintf(field, sizeof(field), "Content-Length: %u\r\n", static_cast<unsigned>(body.size()));
            prefix += field;
        }
        prefix += "\r\n";
    }
};

// A WinRT completion can arrive after cancellation and destruction of the
// managed call. It owns just this shared wait state, never a buffer or call.
struct Signal
{
    std::mutex mutex;
    Dn2CppCondition changed;
    char error[224] = {};
    bool completed[2] = {};
    bool stopped = false;
};
template<class Handler, class Op>
struct Completion : RuntimeClass<RuntimeClassFlags<ClassicCom>, Handler, FtmBase>
{
    std::shared_ptr<Signal> signal;
    unsigned lane;
    HRESULT STDMETHODCALLTYPE Invoke(Op*, AsyncStatus) override
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        signal->completed[lane] = true;
        signal->changed.notify_all();
        return S_OK;
    }
};

typedef IAsyncOperationWithProgress<IBuffer*, UINT32> Receive;
typedef IAsyncOperationWithProgress<UINT32, UINT32> Transmit;
typedef IAsyncOperationWithProgressCompletedHandler<IBuffer*, UINT32> Received;
typedef IAsyncOperationWithProgressCompletedHandler<UINT32, UINT32> Transmitted;

SocketProtectionLevel protection(IStreamSocket* socket)
{
#if defined(WIND_CRT_VERSION) && WIND_CRT_VERSION == 1700
    // 8.0 exposes only the system's original encrypted socket mode. When
    // running that same binary on 8.1+, request TLS 1.2 just like the 8.1
    // build. IID_IStreamSocket2 and Tls12 are from the 8.1 sockets header.
    const IID newer = {0x29d0e575, 0xf314, 0x4d09, {0xad, 0xf0, 0x0f, 0xbd, 0x96, 0x7f, 0xbd, 0x9f}};
    ComPtr<IUnknown> extended;
    HRESULT hr = socket->QueryInterface(newer, reinterpret_cast<void**>(extended.GetAddressOf()));
    if (hr == E_NOINTERFACE) return SocketProtectionLevel_Ssl;
    check(hr, "Querying TLS socket capabilities");
    return static_cast<SocketProtectionLevel>(8);
#else
    (void)socket;
    return SocketProtectionLevel_Tls12;
#endif
}
}

struct Dn2CppHttp2Call
{
    Request request;
    std::shared_ptr<Signal> signal = std::make_shared<Signal>();
    std::mutex reader;
    ComPtr<IStreamSocket> socket;
    ComPtr<IInputStream> input;
    ComPtr<IOutputStream> output;
    ComPtr<IAsyncInfo> active[2]; // One read and one write at a time.
    std::thread sender;
    std::deque<std::vector<uint8_t>> queue;
    size_t queued = 0;
    bool connected = false, finished = false;

    Fields headers, trailers;
    std::string reason;
    int32_t version = 0, status = 0;
    bool ready = false, chunked = false, sized = false, chunkEnd = false;
    uint64_t remaining = 0;
    uint8_t data[blockSize];
    UINT32 pos = 0, end = 0;

    void stop(const char* error, HRESULT hr = S_OK)
    {
        ComPtr<IAsyncInfo> pending[2];
        {
            std::lock_guard<std::mutex> lock(signal->mutex);
            if (signal->stopped) return;
            signal->stopped = true;
            if (error)
            {
                if (FAILED(hr)) std::snprintf(signal->error, sizeof(signal->error), "%s (HRESULT 0x%08lX)", error, hr);
                else std::snprintf(signal->error, sizeof(signal->error), "%s", error);
            }
            pending[0].Swap(active[0]);
            pending[1].Swap(active[1]);
            signal->changed.notify_all();
        }
        // Cancel can dispatch the callback inline.
        for (auto& op : pending) if (op) op->Cancel();
    }

    template<class F> int32_t invoke(F action, int32_t failure)
    {
        try
        {
            Apartment apartment;
            return action();
        }
        catch (Failure f) { stop(f.message, f.hr); }
        catch (const char* message) { stop(message); }
        catch (...) { stop("StreamSocket HTTP transport failure."); }
        return failure;
    }

    template<class Handler, class Op> void wait(const ComPtr<Op>& op, unsigned lane)
    {
        auto callback = Make<Completion<Handler, Op>>();
        if (!callback) throw "Allocating HTTP completion handler failed.";
        callback->signal = signal;
        callback->lane = lane;
        ComPtr<IAsyncInfo> info;
        check(op.As(&info), "Getting HTTP operation");
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            if (signal->stopped)
            {
                lock.unlock();
                info->Cancel();
                throw "HTTP request aborted.";
            }
            active[lane] = info;
            signal->completed[lane] = false;
        }
        check(op->put_Completed(callback.Get()), "Registering HTTP completion");
        std::unique_lock<std::mutex> lock(signal->mutex);
        signal->changed.wait(lock, [&] { return signal->completed[lane] || signal->stopped; });
        if (signal->stopped) throw "HTTP request aborted.";
        active[lane].Reset();
    }

    void writeAll(const void* src, size_t count)
    {
        if (!count) return;
        auto buffers = factory<IBufferFactory>(L"Windows.Storage.Streams.Buffer");
        while (count)
        {
            UINT32 n = static_cast<UINT32>(std::min<size_t>(count, blockSize));
            ComPtr<IBuffer> buffer;
            check(buffers->Create(n, &buffer), "Creating upload buffer");
            memcpy(bytes(buffer), src, n);
            check(buffer->put_Length(n), "Setting HTTP upload length");
            ComPtr<Transmit> op;
            check(output->WriteAsync(buffer.Get(), &op), "Starting HTTP write");
            wait<Transmitted>(op, 1);
            UINT32 sent = 0;
            check(op->GetResults(&sent), "Writing HTTP request");
            if (!sent || sent > n) throw "Invalid HTTP write length.";
            count -= sent;
            src = static_cast<const uint8_t*>(src) + sent;
        }
    }

    void sendRequest()
    {
        ComPtr<IInspectable> instance;
        check(RoActivateInstance(HStringReference(L"Windows.Networking.Sockets.StreamSocket").Get(),
            &instance), "Creating StreamSocket");
        check(instance.As(&socket), "Getting StreamSocket");
        ComPtr<IHostName> remote;
        std::wstring name(request.host.begin(), request.host.end());
        std::wstring port(request.service.begin(), request.service.end());
        check(factory<IHostNameFactory>(L"Windows.Networking.HostName")->CreateHostName(
            HStringReference(name.c_str()).Get(), &remote), "Creating HTTP hostname");
        ComPtr<IAsyncAction> connecting;
        check(socket->ConnectWithProtectionLevelAsync(remote.Get(), HStringReference(port.c_str()).Get(),
            request.tls ? protection(socket.Get()) : SocketProtectionLevel_PlainSocket, &connecting),
            "Starting HTTP connection");
        wait<IAsyncActionCompletedHandler>(connecting, 1);
        check(connecting->GetResults(), request.tls ? "HTTPS connection or TLS validation failed" : "HTTP connection failed");
        check(socket->get_OutputStream(&output), "Getting socket output");
        check(socket->get_InputStream(&input), "Getting socket input");
        writeAll(request.prefix.data(), request.prefix.size());
        if (!request.streaming)
        {
            writeAll(request.body.data(), request.body.size());
            std::vector<uint8_t>().swap(request.body);
            return;
        }
        // The managed producer may wait for a response before ending its
        // upload. Publish the input stream before draining the send queue.
        std::unique_lock<std::mutex> lock(signal->mutex);
        connected = true;
        signal->changed.notify_all();
        for (;;)
        {
            signal->changed.wait(lock, [&] { return signal->stopped || finished || !queue.empty(); });
            if (signal->stopped) return;
            if (queue.empty()) break;
            std::vector<uint8_t> part;
            part.swap(queue.front());
            queue.pop_front();
            lock.unlock();
            char size[16];
            int len = std::snprintf(size, sizeof(size), "%x\r\n", static_cast<unsigned>(part.size()));
            writeAll(size, len);
            writeAll(part.data(), part.size());
            writeAll("\r\n", 2);
            lock.lock();
            queued -= part.size();
            signal->changed.notify_all();
        }
        lock.unlock();
        writeAll("0\r\n\r\n", 5);
    }

    bool fill()
    {
        if (pos < end) return true;
        ComPtr<IBuffer> buffer, result;
        check(factory<IBufferFactory>(L"Windows.Storage.Streams.Buffer")->Create(blockSize, &buffer),
              "Creating HTTP receive buffer");
        ComPtr<Receive> op;
        check(input->ReadAsync(buffer.Get(), blockSize, InputStreamOptions_Partial, &op), "Starting HTTP read");
        wait<Received>(op, 0);
        check(op->GetResults(&result), "Reading HTTP response");
        if (!result) throw "Missing HTTP response buffer.";
        check(result->get_Length(&end), "Getting HTTP response length");
        if (end > blockSize) throw "Invalid HTTP response buffer size.";
        pos = 0;
        if (end) memcpy(data, bytes(result), end);
        return end != 0;
    }

    char take()
    {
        if (!fill()) throw "Truncated HTTP response.";
        return static_cast<char>(data[pos++]);
    }

    std::string line(size_t& budget)
    {
        std::string value;
        while (budget >= 2)
        {
            --budget;
            char c = take();
            if (c == '\r')
            {
                --budget;
                if (take() != '\n') throw "Invalid HTTP line ending.";
                return value;
            }
            if (!c || c == '\n') throw "Invalid HTTP line.";
            value += c;
        }
        throw "HTTP headers or chunk metadata too large.";
    }

    void parseHeaders()
    {
        size_t budget = 65536;
        for (;;)
        {
            std::string first = line(budget);
            validate(first, true);
            if (first.size() < 12 || first.compare(0, 7, "HTTP/1.") || (first[7] != '0' && first[7] != '1') ||
                first[8] != ' ' || (first.size() > 12 && first[12] != ' ')) throw "Invalid HTTP status line.";
            int wire = first[7] == '1' ? 11 : 10;
            int code = static_cast<int>(number(first.substr(9, 3), 10));
            if (code < 100 || code == 101 || code > 599) throw "Unsupported HTTP response status.";
            if (code < 200)
            {
                // Informational responses share the final block's size limit.
                for (;;) {
                    auto interim = line(budget);
                    if (interim.empty()) break;
                    splitField(interim);
                }
                continue;
            }
            if ((request.policy == 0 && wire > request.requested) ||
                (request.policy == 1 && wire != request.requested) ||
                (request.policy == 2 && wire < request.requested))
                throw "HTTP response version does not satisfy the request policy.";
            for (;;)
            {
                auto raw = line(budget);
                if (raw.empty()) break;
                auto kv = splitField(raw);
                if (equal(kv.first, "Content-Length"))
                {
                    if (sized || chunked) throw "Conflicting HTTP response framing.";
                    sized = true;
                    remaining = number(kv.second, 10);
                }
                if (equal(kv.first, "Transfer-Encoding"))
                {
                    if (sized || chunked || wire != 11 || !equal(kv.second, "chunked"))
                        throw "Unsupported or conflicting HTTP transfer coding.";
                    chunked = true;
                }
                headers.push_back(std::move(kv));
            }
            if (first.size() > 12) reason = first.substr(13);
            version = wire;
            status = code;
            ready = true;
            if (request.head || code == 204 || code == 304 || (sized && !remaining)) stop(nullptr);
            return;
        }
    }

    bool nextChunk()
    {
        if (chunkEnd && (take() != '\r' || take() != '\n')) throw "Invalid HTTP chunk ending.";
        size_t budget = 8192;
        auto raw = line(budget);
        validate(raw, true);
        remaining = number(raw.substr(0, raw.find(';')), 16);
        chunkEnd = true;
        if (remaining) return true;
        budget = 65536;
        Fields trailing;
        for (;;)
        {
            raw = line(budget);
            if (raw.empty()) break;
            auto kv = splitField(raw);
            if (equal(kv.first, "Content-Length") || equal(kv.first, "Transfer-Encoding") ||
                equal(kv.first, "Host") || equal(kv.first, "Trailer"))
                throw "Invalid HTTP trailer field.";
            trailing.push_back(std::move(kv));
        }
        trailers.swap(trailing);
        stop(nullptr);
        return false;
    }

    int32_t waitHeaders()
    {
        std::lock_guard<std::mutex> serial(reader);
        if (ready) return 1;
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            if (request.streaming) signal->changed.wait(lock, [&] { return connected || signal->stopped; });
            if (signal->stopped) return 0;
        }
        if (!request.streaming) sendRequest();
        parseHeaders();
        return 1;
    }

    int32_t read(uint8_t* dst, int32_t cap)
    {
        std::lock_guard<std::mutex> serial(reader);
        if (!ready || cap < 0 || (!dst && cap)) throw "Invalid HTTP read.";
        {
            std::lock_guard<std::mutex> lock(signal->mutex);
            if (signal->stopped) return signal->error[0] ? -1 : 0;
        }
        if (chunked && !remaining && !nextChunk()) return 0;
        if (!fill())
        {
            if (sized || chunked) throw "Truncated HTTP response body.";
            stop(nullptr);
            return 0;
        }
        UINT32 n = std::min<UINT32>(cap, end - pos);
        if ((chunked || sized) && remaining < n) n = static_cast<UINT32>(remaining);
        // A zero-length availability probe waits for bytes but consumes none.
        if (n) memcpy(dst, data + pos, n);
        pos += n;
        if (chunked || sized) remaining -= n;
        if (sized && !remaining) stop(nullptr);
        return static_cast<int32_t>(n);
    }
};

Dn2CppHttp2Call* dn2cpp_http2_call_open(const char* method, const char* url, const char* const* headers,
    int32_t count, int32_t mode, const uint8_t* body, int32_t length, int32_t version, int32_t policy,
    int32_t idle, int32_t lifetime, int32_t maxConnections, int32_t options)
{
    Dn2CppHttp2Call* c;
    try { c = new Dn2CppHttp2Call; }
    catch (...) { return nullptr; }
    c->invoke([&] {
        // StreamSocket owns connection policy. Its API has no UseProxy switch.
        if ((idle && idle != 60) || lifetime || maxConnections || (options & DN2CPP_HTTP_MULTIPLE_H2))
            throw "StreamSocket HTTP does not implement custom connection pool settings.";
        c->request.requested = version ? version : 11;
        c->request.policy = policy;
        c->request.prepare(method, url ? url : "", headers, count, mode, body, length);
        // Blocking connect/write for ordinary requests is deferred to the
        // managed wait_headers worker. Only duplex uploads need a sender.
        if (c->request.streaming)
            c->sender = std::thread([c] { c->invoke([&] { c->sendRequest(); return 1; }, 0); });
        return 1;
    }, 0);
    return c;
}

int32_t dn2cpp_http2_call_write(Dn2CppHttp2Call* c, const uint8_t* src, int32_t n)
{
    if (!c || !c->request.streaming || n < 0 || (!src && n)) return 0;
    try
    {
        std::lock_guard<std::mutex> lock(c->signal->mutex);
        if (c->signal->stopped || c->finished) return 0;
        if (n)
        {
            c->queue.push_back(std::vector<uint8_t>(src, src + n));
            c->queued += n;
            c->signal->changed.notify_all();
        }
        return c->queued >= sendLimit ? 2 : 1;
    }
    catch (...) { c->stop("Allocating HTTP send buffer failed."); return 0; }
}

int32_t dn2cpp_http2_call_await_send_drain(Dn2CppHttp2Call* c)
{
    if (!c || !c->request.streaming) return 0;
    std::unique_lock<std::mutex> lock(c->signal->mutex);
    c->signal->changed.wait(lock, [&] { return c->signal->stopped || c->finished || c->queued < sendLimit; });
    return c->signal->stopped || c->finished ? 0 : 1;
}

void dn2cpp_http2_call_finish_send(Dn2CppHttp2Call* c)
{
    if (!c || !c->request.streaming) return;
    std::lock_guard<std::mutex> lock(c->signal->mutex);
    c->finished = true;
    c->signal->changed.notify_all();
}

int32_t dn2cpp_http2_call_wait_headers(Dn2CppHttp2Call* c)
{
    return c ? c->invoke([&] { return c->waitHeaders(); }, 0) : 0;
}
int32_t dn2cpp_http2_call_status(Dn2CppHttp2Call* c) { return c && c->ready ? c->status : 0; }
int32_t dn2cpp_http2_call_http_version(Dn2CppHttp2Call* c) { return c && c->ready ? c->version : 0; }
const char* dn2cpp_http2_call_reason(Dn2CppHttp2Call* c) { return c && c->ready ? c->reason.c_str() : ""; }
const char* dn2cpp_http2_call_error(Dn2CppHttp2Call* c)
{
    if (!c) return "Allocating HTTP call failed.";
    std::lock_guard<std::mutex> lock(c->signal->mutex);
    return c->signal->error[0] ? c->signal->error : nullptr;
}
int32_t dn2cpp_http2_call_header_count(Dn2CppHttp2Call* c) { return c && c->ready ? static_cast<int32_t>(c->headers.size()) : 0; }
const char* dn2cpp_http2_call_header_name(Dn2CppHttp2Call* c, int32_t i) { return c && c->ready ? field(c->headers, i, true) : nullptr; }
const char* dn2cpp_http2_call_header_value(Dn2CppHttp2Call* c, int32_t i) { return c && c->ready ? field(c->headers, i, false) : nullptr; }
int32_t dn2cpp_http2_call_read(Dn2CppHttp2Call* c, uint8_t* out, int32_t capacity)
{
    return c ? c->invoke([&] { return c->read(out, capacity); }, -1) : -1;
}
int32_t dn2cpp_http2_call_trailer_count(Dn2CppHttp2Call* c) { return c ? static_cast<int32_t>(c->trailers.size()) : 0; }
const char* dn2cpp_http2_call_trailer_name(Dn2CppHttp2Call* c, int32_t i) { return c ? field(c->trailers, i, true) : nullptr; }
const char* dn2cpp_http2_call_trailer_value(Dn2CppHttp2Call* c, int32_t i) { return c ? field(c->trailers, i, false) : nullptr; }
void dn2cpp_http2_call_abort(Dn2CppHttp2Call* c)
{
    if (!c) return;
    HRESULT hr = RoInitialize(RO_INIT_MULTITHREADED);
    c->stop("HTTP request aborted.");
    if (SUCCEEDED(hr)) RoUninitialize();
}
void dn2cpp_http2_call_free(Dn2CppHttp2Call* c)
{
    if (!c) return;
    HRESULT hr = RoInitialize(RO_INIT_MULTITHREADED);
    c->stop(nullptr);
    if (c->sender.joinable()) dn2cpp_gc_wait([&] { c->sender.join(); });
    delete c;
    if (SUCCEEDED(hr)) RoUninitialize();
}
