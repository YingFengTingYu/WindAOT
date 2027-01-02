// DnHttp transport for UWP SDKs without the WinHTTP import surface.
// Windows.Web.Http owns TLS validation and enforces AppContainer capabilities.
#include "dn2cpp_core.h"
#include "dn2cpp_wait_condition.h"
#include <windows.h>
#include <robuffer.h>
#include <windows.web.http.filters.h>
#include <windows.web.http.headers.h>
#include <windows.storage.streams.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <algorithm>
#include <memory>
#include <vector>

namespace
{
using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Web::Http;
using namespace ABI::Windows::Web::Http::Filters;
using namespace ABI::Windows::Storage::Streams;
using namespace ABI::Windows::Foundation;
using ::Windows::Storage::Streams::IBufferByteAccess;
using Fields = std::vector<std::pair<std::string, std::string>>;
using Send = IAsyncOperationWithProgress<HttpResponseMessage*, HttpProgress>;

#if !defined(____x_ABI_CWindows_CWeb_CHttp_CFilters_CIHttpBaseProtocolFilter3_INTERFACE_DEFINED__)
// A 10240 SDK build can run on a newer device. This is the optional v2
// contract ABI from windows.web.http.filters.h, queried at runtime only.
enum HttpCookieUsageBehavior : int { HttpCookieUsageBehavior_NoCookies = 1 };
MIDL_INTERFACE("d43f4d4c-bd42-43ae-8717-ad2c8f4b2937")
IHttpBaseProtocolFilter3 : public IInspectable
{
    virtual HRESULT STDMETHODCALLTYPE get_CookieUsageBehavior(HttpCookieUsageBehavior*) = 0;
    virtual HRESULT STDMETHODCALLTYPE put_CookieUsageBehavior(HttpCookieUsageBehavior) = 0;
};
#endif

struct Failure { const char* message; HRESULT hr; };

void check(HRESULT hr, const char* message)
{
    if (FAILED(hr)) throw Failure{message, hr};
}

struct Apartment
{
    HRESULT initialized = RoInitialize(RO_INIT_MULTITHREADED);
    Apartment()
    {
        if (initialized != RPC_E_CHANGED_MODE) check(initialized, "Initializing WinRT");
    }
    ~Apartment() { if (SUCCEEDED(initialized)) RoUninitialize(); }
};

template<class T>
ComPtr<T> factory(const wchar_t* name)
{
    ComPtr<T> value;
    check(RoGetActivationFactory(HStringReference(name).Get(), IID_PPV_ARGS(&value)), "Getting WinRT factory");
    return value;
}

HString text(const std::string& utf8)
{
    HString value;
    if (utf8.empty()) return value;
    int n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, utf8.c_str(), -1, nullptr, 0);
    if (!n) throw "Invalid UTF-8 in HTTP request.";
    std::wstring buffer(n, 0);
    if (!MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, utf8.c_str(), -1, &buffer[0], n))
        throw "Invalid UTF-8 in HTTP request.";
    check(value.Set(buffer.c_str(), n - 1), "Creating HTTP string");
    return value;
}

std::string narrow(const HString& value)
{
    UINT32 len;
    auto raw = value.GetRawBuffer(&len);
    if (!len) return {};
    int n = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, raw, len, nullptr, 0, nullptr, nullptr);
    if (!n || wmemchr(raw, 0, len)) throw "Invalid HTTP response text.";
    std::string result(n, 0);
    if (!WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, raw, len, &result[0], n, nullptr, nullptr))
        throw "Invalid Unicode in HTTP response.";
    return result;
}

bool token(const std::string& name)
{
    return !name.empty() && name.find_first_not_of(
        "0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ!#$%&'*+-.^_`|~") == std::string::npos;
}

// The WinRT map folds repeated headers into a comma-separated value.
// Set-Cookie fields need to remain distinct. A comma inside a quoted
// value or in an Expires date does not introduce a new name=value pair.
void appendCookies(Fields& headers, const std::string& name, const std::string& value)
{
    size_t first = 0;
    bool quoted = false;
    for (size_t i = 0; i < value.size(); ++i)
    {
        if (value[i] == '"') quoted = !quoted;
        if (value[i] != ',' || quoted) continue;
        size_t next = value.find_first_not_of(" \t", i + 1);
        size_t end = value.find_first_of("=;, \t", next);
        if (end == std::string::npos || value[end] != '=' || !token(value.substr(next, end - next))) continue;
        headers.emplace_back(name, value.substr(first, i - first));
        first = next;
        i = end;
    }
    headers.emplace_back(name, value.substr(first));
}

uint64_t contentLength(const std::string& value)
{
    uint64_t n = 0;
    if (value.empty()) throw "Missing Content-Length value.";
    for (char c : value)
    {
        if (c < '0' || c > '9' || n > (UINT64_MAX - (c - '0')) / 10) throw "Invalid Content-Length.";
        n = n * 10 + c - '0';
    }
    return n;
}

const char* field(const Fields& fields, int32_t i, bool name)
{
    if (i < 0 || static_cast<size_t>(i) >= fields.size()) return nullptr;
    return (name ? fields[i].first : fields[i].second).c_str();
}

ComPtr<IBuffer> makeBuffer(UINT32 capacity)
{
    ComPtr<IBuffer> buffer;
    check(factory<IBufferFactory>(L"Windows.Storage.Streams.Buffer")->Create(capacity, &buffer), "Creating HTTP buffer");
    return buffer;
}

BYTE* bytes(const ComPtr<IBuffer>& buffer)
{
    ComPtr<IBufferByteAccess> access;
    BYTE* p = nullptr;
    check(buffer.As(&access), "Getting HTTP buffer access");
    check(access->Buffer(&p), "Getting HTTP buffer bytes");
    if (!p) throw "Missing HTTP buffer bytes.";
    return p;
}

ComPtr<IHttpFilter> createFilter(HttpVersion maximum, int32_t options)
{
    ComPtr<IInspectable> instance;
    check(RoActivateInstance(HStringReference(L"Windows.Web.Http.Filters.HttpBaseProtocolFilter").Get(),
                             &instance), "Activating HTTP protocol filter");
    ComPtr<IHttpBaseProtocolFilter> settings;
    check(instance.As(&settings), "Getting HTTP settings");
    if (options & DN2CPP_HTTP_DISABLE_PROXY)
        check(settings->put_UseProxy(false), "Disabling the HTTP proxy");
    check(settings->put_AllowAutoRedirect(false), "Disabling automatic redirects");
    check(settings->put_AllowUI(false), "Disabling HTTP prompts");
    check(settings->put_AutomaticDecompression(false), "Disabling HTTP decompression");
    ComPtr<IHttpBaseProtocolFilter2> protocol;
    check(instance.As(&protocol), "Getting HTTP version settings");
    check(protocol->put_MaxVersion(maximum), "Setting maximum HTTP version");
    // Contract v2 added cookie isolation. Do not send ambient app cookies on
    // older hosts. QueryInterface keeps this optional at load time.
    ComPtr<IHttpBaseProtocolFilter3> cookies;
    check(instance.As(&cookies), "Disabling shared HTTP cookies requires Windows 10 10586 or later");
    check(cookies->put_CookieUsageBehavior(HttpCookieUsageBehavior_NoCookies), "Disabling shared HTTP cookies");
    ComPtr<IHttpCacheControl> cache;
    check(settings->get_CacheControl(&cache), "Getting HTTP cache control");
    check(cache->put_WriteBehavior(HttpCacheWriteBehavior_NoCache), "Disabling HTTP cache writes");
    // NoCache for reads is contract v3. Older systems can still revalidate,
    // but a cache-only response cannot stand in for an HTTP exchange.
#if WINDOWS_FOUNDATION_UNIVERSALAPICONTRACT_VERSION >= 0x30000
    HRESULT hr = cache->put_ReadBehavior(HttpCacheReadBehavior_NoCache);
    if (hr != E_INVALIDARG) check(hr, "Disabling HTTP cache reads");
    else
#endif
        check(cache->put_ReadBehavior(HttpCacheReadBehavior_MostRecent), "Requesting fresh HTTP data");
    ComPtr<IHttpFilter> filter;
    check(instance.As(&filter), "Getting HTTP filter");
    return filter;
}

ComPtr<IHttpClient> createClient(HttpVersion maximum, int32_t options)
{
    auto filter = createFilter(maximum, options);
    ComPtr<IHttpClient> client;
    check(factory<IHttpClientFactory>(L"Windows.Web.Http.HttpClient")->Create(filter.Get(), &client),
          "Creating HTTP client");
    return client;
}

ComPtr<IHttpRequestMessage> createRequest(const char* method, std::string url, const char* const* lines,
                                          int32_t count, bool hasBody, const uint8_t* body, int32_t length)
{
    auto fragment = url.find('#');
    if (fragment != std::string::npos) url.resize(fragment);
    size_t host = !_strnicmp(url.c_str(), "https://", 8) ? 8 : !_strnicmp(url.c_str(), "http://", 7) ? 7 : 0;
    auto end = url.find_first_of("/?", host);
    if (!host || host == url.size() || end == host || url.find('@', host) < end ||
        url.find_first_of("\r\n\t \\") != std::string::npos)
        throw "Expected an escaped absolute HTTP(S) URL without credentials.";
    ComPtr<IUriRuntimeClass> uri;
    check(factory<IUriRuntimeClassFactory>(L"Windows.Foundation.Uri")->CreateUri(text(url).Get(), &uri),
          "Creating HTTP URI");
    ComPtr<IHttpMethod> verb;
    check(factory<IHttpMethodFactory>(L"Windows.Web.Http.HttpMethod")->Create(text(method).Get(), &verb),
          "Creating HTTP method");
    ComPtr<IHttpRequestMessage> request;
    check(factory<IHttpRequestMessageFactory>(L"Windows.Web.Http.HttpRequestMessage")->Create(
        verb.Get(), uri.Get(), &request), "Creating HTTP request");
    ComPtr<Headers::IHttpRequestHeaderCollection> headers;
    ComPtr<Headers::IHttpContentHeaderCollection> contentHeaders;
    check(request->get_Headers(&headers), "Getting request headers");
    if (hasBody)
    {
        auto buffer = makeBuffer(length ? length : 1);
        if (length) memcpy(bytes(buffer), body, length);
        check(buffer->put_Length(length), "Setting HTTP upload length");
        ComPtr<IHttpContent> content;
        check(factory<IHttpBufferContentFactory>(L"Windows.Web.Http.HttpBufferContent")->CreateFromBuffer(
            buffer.Get(), &content), "Creating HTTP upload");
        check(content->get_Headers(&contentHeaders), "Getting content headers");
        check(request->put_Content(content.Get()), "Setting HTTP request body");
    }
    bool declaredLength = false;
    for (int32_t i = 0; i < count; ++i)
    {
        std::string line = lines[i] ? lines[i] : "";
        auto colon = line.find(':');
        std::string key = line.substr(0, colon);
        if (colon == std::string::npos || !token(key) || line.find_first_of("\r\n") != std::string::npos)
            throw "Invalid HTTP request header.";
        auto start = line.find_first_not_of(" \t", colon + 1);
        std::string value = start == std::string::npos ? "" : line.substr(start, line.find_last_not_of(" \t") - start + 1);
        if (!_stricmp(key.c_str(), "Content-Length"))
        {
            if (declaredLength || contentLength(value) != static_cast<uint64_t>(length))
                throw "Duplicate or mismatched request Content-Length.";
            declaredLength = true;
            continue; // HttpBufferContent controls the framing.
        }
        if (!_stricmp(key.c_str(), "Host") || !_stricmp(key.c_str(), "Transfer-Encoding") ||
            !_stricmp(key.c_str(), "TE") || !_stricmp(key.c_str(), "Trailer"))
            throw "Windows.Web.Http does not support Host overrides, transfer coding or trailers.";
        HString k = text(key), v = text(value);
        boolean ok = false;
        if (contentHeaders && (!_strnicmp(key.c_str(), "Content-", 8) ||
            !_stricmp(key.c_str(), "Expires") || !_stricmp(key.c_str(), "Last-Modified")))
            check(contentHeaders->TryAppendWithoutValidation(k.Get(), v.Get(), &ok), "Setting request content header");
        else
            check(headers->TryAppendWithoutValidation(k.Get(), v.Get(), &ok), "Setting HTTP request header");
        if (!ok) throw "Windows.Web.Http rejected a request header.";
    }
    return request;
}

// Cancel may release the managed caller before WinRT dispatches Completed.
// Keep only this native signal alive in that case, never the call or a caller buffer.
struct Signal
{
    std::mutex mutex;
    Dn2CppCondition changed;
    bool done = false;
    char error[196] = {};
};

template<class Result, class Progress>
struct Completion : RuntimeClass<RuntimeClassFlags<ClassicCom>,
    IAsyncOperationWithProgressCompletedHandler<Result, Progress>, FtmBase>
{
    std::shared_ptr<Signal> signal;
    HRESULT STDMETHODCALLTYPE Invoke(IAsyncOperationWithProgress<Result, Progress>*, AsyncStatus) override
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        signal->done = true;
        signal->changed.notify_all();
        return S_OK;
    }
};
}

struct Dn2CppHttp2Call
{
    std::shared_ptr<Signal> signal = std::make_shared<Signal>();
    std::mutex reader;
    ComPtr<IAsyncInfo> active;
    ComPtr<IHttpClient> client;
    ComPtr<Send> sending;
    ComPtr<IHttpResponseMessage> response;
    ComPtr<IHttpContent> content;
    ComPtr<IInputStream> stream;
    ComPtr<IBuffer> chunk;
    UINT32 next = 0, available = 0;
    int32_t requested = 11, policy = 0, status = 0, version = 0;
    bool head = false, ready = false, lengthKnown = false, chunked = false;
    std::atomic<bool> eos{false};
    uint64_t remaining = 0;
    std::string reason;
    Fields headers;

    void fail(const char* message, HRESULT hr = S_OK)
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        if (signal->error[0]) return;
        if (FAILED(hr)) std::snprintf(signal->error, sizeof(signal->error), "%s (HRESULT 0x%08lX)", message, hr);
        else std::snprintf(signal->error, sizeof(signal->error), "%s", message);
        signal->changed.notify_all();
    }

    void abort()
    {
        if (eos) return;
        fail("HTTP request aborted.");
        ComPtr<IAsyncInfo> op;
        {
            std::lock_guard<std::mutex> lock(signal->mutex);
            op = active;
        }
        if (op) op->Cancel(); // May invoke Completed inline.
    }

    template<class F>
    int32_t invoke(F action, int32_t failed)
    {
        try
        {
            Apartment apartment;
            std::lock_guard<std::mutex> lock(reader);
            {
                std::lock_guard<std::mutex> state(signal->mutex);
                if (signal->error[0]) return failed;
            }
            return action();
        }
        catch (Failure f) { fail(f.message, f.hr); }
        catch (const char* message) { fail(message); }
        catch (...) { fail("Windows.Web.Http allocation failed."); }
        return failed;
    }

    template<class Result, class Progress, class T>
    void awaitOperation(const ComPtr<IAsyncOperationWithProgress<Result, Progress>>& op, ComPtr<T>& value,
                        const char* message)
    {
        auto callback = Make<Completion<Result, Progress>>();
        if (!callback) throw "Allocating HTTP completion handler failed.";
        callback->signal = signal;
        ComPtr<IAsyncInfo> info;
        check(op.As(&info), "Getting HTTP operation");
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            if (signal->error[0])
            {
                lock.unlock();
                info->Cancel();
                throw "HTTP request aborted.";
            }
            active = info;
            signal->done = false;
        }
        check(op->put_Completed(callback.Get()), "Registering HTTP completion handler");
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            signal->changed.wait(lock, [&] { return signal->done || signal->error[0]; });
            if (signal->error[0]) throw "HTTP request aborted.";
            active.Reset();
        }
        check(op->GetResults(value.ReleaseAndGetAddressOf()), message);
        if (!value) throw "Windows.Web.Http returned no result.";
    }

    void open(const char* method, const char* url, const char* const* lines, int32_t count,
              int32_t mode, const uint8_t* body, int32_t length, int32_t cap, int32_t options)
    {
        if (!method || !token(method) || !url || count < 0 || (count && !lines))
            throw "Invalid HTTP method, URL or headers.";
        if (mode == 2) throw "Windows.Web.Http does not support streaming uploads through DnHttp.";
        if ((mode != 0 && mode != 1) || length < 0 || (mode == 1 && length && !body))
            throw "Invalid HTTP request body.";
        if (cap || (options & DN2CPP_HTTP_MULTIPLE_H2))
            throw "Windows.Web.Http does not support custom DnHttp connection limits.";
        if ((requested != 10 && requested != 11 && requested != 20) || policy < 0 || policy > 2)
            throw "Unsupported Windows.Web.Http version or policy.";
        // The filter has MaxVersion but cannot require HTTP/2 before upload.
        if (requested == 20 && policy != 0) throw "Windows.Web.Http cannot require HTTP/2 before sending.";
        head = !strcmp(method, "HEAD");
        auto request = createRequest(method, url, lines, count, mode == 1, body, mode == 1 ? length : 0);
        client = createClient(requested == 20 || policy == 2 ? HttpVersion_Http20 :
                              requested == 10 ? HttpVersion_Http10 : HttpVersion_Http11, options);
        check(client->SendRequestWithOptionAsync(request.Get(), HttpCompletionOption_ResponseHeadersRead, &sending),
              "Starting HTTP request");
        check(sending.As(&active), "Getting HTTP send operation");
    }

    template<class Collection>
    void collect(const ComPtr<Collection>& collection)
    {
        using Pair = Collections::IKeyValuePair<HSTRING, HSTRING>;
        ComPtr<Collections::IIterable<Pair*>> fields;
        ComPtr<Collections::IIterator<Pair*>> cursor;
        check(collection.As(&fields), "Getting HTTP headers");
        check(fields->First(&cursor), "Enumerating HTTP headers");
        boolean more = false;
        check(cursor->get_HasCurrent(&more), "Getting HTTP header status");
        while (more)
        {
            ComPtr<Pair> pair;
            HString key, textValue;
            check(cursor->get_Current(&pair), "Getting HTTP header");
            check(pair->get_Key(key.GetAddressOf()), "Getting HTTP header name");
            check(pair->get_Value(textValue.GetAddressOf()), "Getting HTTP header value");
            auto name = narrow(key), value = narrow(textValue);
            if (!token(name) || value.find_first_of("\r\n") != std::string::npos)
                throw "Invalid HTTP response header.";
            if (!_stricmp(name.c_str(), "Content-Length"))
            {
                if (lengthKnown) throw "Duplicate HTTP response Content-Length.";
                remaining = contentLength(value);
                lengthKnown = true;
            }
            if (!_stricmp(name.c_str(), "Transfer-Encoding")) chunked = true;
            if (!_stricmp(name.c_str(), "Trailer")) throw "Windows.Web.Http cannot read response trailers.";
            if (!_stricmp(name.c_str(), "Set-Cookie"))
                appendCookies(headers, name, value);
            else
                headers.emplace_back(std::move(name), std::move(value));
            check(cursor->MoveNext(&more), "Advancing HTTP header iterator");
        }
    }

    int32_t waitHeaders()
    {
        if (ready) return 1;
        awaitOperation(sending, response, "HTTP send failed");
        sending.Reset();
        HttpResponseMessageSource source;
        check(response->get_Source(&source), "Checking HTTP response source");
        if (source == HttpResponseMessageSource_Cache) throw "Windows.Web.Http returned a cached response.";
        HttpVersion protocol;
        HttpStatusCode code;
        HString phrase;
        check(response->get_Version(&protocol), "Reading HTTP version");
        version = protocol == HttpVersion_Http10 ? 10 : protocol == HttpVersion_Http11 ? 11 :
                  protocol == HttpVersion_Http20 ? 20 : 0;
        if (!version || (policy == 0 && version > requested) || (policy == 1 && version != requested) ||
            (policy == 2 && version < requested))
            throw "Negotiated HTTP version does not satisfy the request policy.";
        check(response->get_StatusCode(&code), "Reading HTTP status");
        status = static_cast<int32_t>(code);
        check(response->get_ReasonPhrase(phrase.GetAddressOf()), "Reading HTTP reason");
        reason = narrow(phrase);
        ComPtr<Headers::IHttpResponseHeaderCollection> fields;
        check(response->get_Headers(&fields), "Getting response headers");
        collect(fields);
        check(response->get_Content(&content), "Getting response content");
        if (content)
        {
            ComPtr<Headers::IHttpContentHeaderCollection> contentFields;
            check(content->get_Headers(&contentFields), "Getting response content headers");
            collect(contentFields);
        }
        if (chunked && lengthKnown) throw "Conflicting HTTP response framing.";
        if (head || status == 204 || status == 304) eos = true;
        else if (!content && lengthKnown && remaining) throw "Missing HTTP response content.";
        else if (!content) eos = true;
        ready = true;
        return 1;
    }

    int32_t read(uint8_t* out, int32_t capacity)
    {
        if (!ready || capacity < 0 || (!out && capacity)) throw "Invalid Windows.Web.Http read.";
        if (eos) return 0;
        if (!stream)
        {
            ComPtr<IAsyncOperationWithProgress<IInputStream*, UINT64>> op;
            check(content->ReadAsInputStreamAsync(&op), "Opening HTTP response stream");
            awaitOperation(op, stream, "Getting HTTP response stream");
        }
        if (next == available)
        {
            const UINT32 size = 16384;
            auto buffer = makeBuffer(size);
            ComPtr<IAsyncOperationWithProgress<IBuffer*, UINT32>> op;
            check(stream->ReadAsync(buffer.Get(), size, InputStreamOptions_Partial, &op), "Starting HTTP read");
            awaitOperation(op, chunk, "HTTP read failed");
            check(chunk->get_Length(&available), "Getting HTTP read length");
            next = 0;
            if (available > size || (lengthKnown && (available > remaining || (!available && remaining))))
                throw "HTTP response length mismatch.";
            if (lengthKnown) remaining -= available;
            if (!available)
            {
                eos = true;
                return 0;
            }
        }
        // A zero-length probe waits for data without consuming it.
        UINT32 n = std::min<UINT32>(capacity, available - next);
        if (n) memcpy(out, bytes(chunk) + next, n);
        next += n;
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
    c->requested = version ? version : 11;
    c->policy = policy;
    c->invoke([&] {
        if ((idle && idle != 60) || lifetime)
            throw "Windows.Web.Http cannot set custom DnHttp connection lifetimes.";
        c->open(method, url, headers, count, mode, body, length, maxConnections, options);
        return 1;
    }, 0);
    return c;
}

// Incremental uploads fail at open, before the request reaches the network.
int32_t dn2cpp_http2_call_write(Dn2CppHttp2Call*, const uint8_t*, int32_t) { return 0; }
int32_t dn2cpp_http2_call_await_send_drain(Dn2CppHttp2Call*) { return 0; }
void dn2cpp_http2_call_finish_send(Dn2CppHttp2Call*) {}
int32_t dn2cpp_http2_call_wait_headers(Dn2CppHttp2Call* c)
{
    return c ? c->invoke([&] { return c->waitHeaders(); }, 0) : 0;
}
int32_t dn2cpp_http2_call_status(Dn2CppHttp2Call* c) { return c ? c->status : 0; }
int32_t dn2cpp_http2_call_http_version(Dn2CppHttp2Call* c) { return c ? c->version : 0; }
const char* dn2cpp_http2_call_reason(Dn2CppHttp2Call* c) { return c ? c->reason.c_str() : ""; }
const char* dn2cpp_http2_call_error(Dn2CppHttp2Call* c)
{
    if (!c) return "Windows.Web.Http allocation failed.";
    std::lock_guard<std::mutex> lock(c->signal->mutex);
    return c->signal->error[0] ? c->signal->error : nullptr;
}
int32_t dn2cpp_http2_call_header_count(Dn2CppHttp2Call* c) { return c ? static_cast<int32_t>(c->headers.size()) : 0; }
const char* dn2cpp_http2_call_header_name(Dn2CppHttp2Call* c, int32_t i) { return c ? field(c->headers, i, true) : nullptr; }
const char* dn2cpp_http2_call_header_value(Dn2CppHttp2Call* c, int32_t i) { return c ? field(c->headers, i, false) : nullptr; }
int32_t dn2cpp_http2_call_read(Dn2CppHttp2Call* c, uint8_t* out, int32_t capacity)
{
    return c ? c->invoke([&] { return c->read(out, capacity); }, -1) : -1;
}
int32_t dn2cpp_http2_call_trailer_count(Dn2CppHttp2Call*) { return 0; }
const char* dn2cpp_http2_call_trailer_name(Dn2CppHttp2Call*, int32_t) { return nullptr; }
const char* dn2cpp_http2_call_trailer_value(Dn2CppHttp2Call*, int32_t) { return nullptr; }
void dn2cpp_http2_call_abort(Dn2CppHttp2Call* c) { if (c) c->abort(); }
void dn2cpp_http2_call_free(Dn2CppHttp2Call* c)
{
    if (!c) return;
    c->abort();
    delete c;
}
