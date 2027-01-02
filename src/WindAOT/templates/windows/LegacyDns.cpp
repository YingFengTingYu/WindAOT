// Store and Phone 8.x expose WinRT endpoint lookup in the app partition.
// GetEndpointPairsAsync supplies remote addresses only. No socket is opened
// and no WinSock import is needed.
#include "dn2cpp_wait_condition.h"
#include <windows.h>
#include <roapi.h>
#include <windows.networking.connectivity.h>
#include <windows.networking.sockets.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <memory>
#include <string>
#include <vector>

namespace {
using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Foundation;
using namespace ABI::Windows::Networking;
using namespace ABI::Windows::Networking::Connectivity;
using namespace ABI::Windows::Networking::Sockets;
typedef Collections::IVectorView<EndpointPair*> Pairs;
typedef IAsyncOperation<Pairs*> Lookup;

void check(HRESULT hr)
{
    if (FAILED(hr)) throw hr;
}

struct Apartment
{
    HRESULT hr;
    Apartment() : hr(RoInitialize(RO_INIT_MULTITHREADED))
    {
        if (hr != RPC_E_CHANGED_MODE) check(hr);
    }
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
};

template<class T> ComPtr<T> factory(const wchar_t* name)
{
    ComPtr<T> result;
    check(RoGetActivationFactory(HStringReference(name).Get(), IID_PPV_ARGS(&result)));
    return result;
}

// The operation may complete after a cancelled request has been released.
// Its callback keeps only the wait state alive.
struct Signal
{
    std::mutex mutex;
    Dn2CppCondition changed;
    bool completed = false;
    bool stopped = false;
};

struct Completion : RuntimeClass<RuntimeClassFlags<ClassicCom>, IAsyncOperationCompletedHandler<Pairs*>, FtmBase>
{
    std::shared_ptr<Signal> signal;
    HRESULT STDMETHODCALLTYPE Invoke(Lookup*, AsyncStatus) override
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        signal->completed = true;
        signal->changed.notify_all();
        return S_OK;
    }
};

struct Request
{
    std::shared_ptr<Signal> signal = std::make_shared<Signal>();
    ComPtr<IAsyncInfo> active;
    std::vector<std::wstring> results;

    void cancel()
    {
        ComPtr<IAsyncInfo> pending;
        {
            std::lock_guard<std::mutex> lock(signal->mutex);
            signal->stopped = true;
            pending.Swap(active);
            signal->changed.notify_all();
        }
        // Cancel may synchronously re-enter the completion handler.
        if (pending) pending->Cancel();
    }

    void append(IHostName* host, bool localName)
    {
        HostNameType type;
        check(host->get_Type(&type));
        if (localName ? type != HostNameType_DomainName :
            (type != HostNameType_Ipv4 && type != HostNameType_Ipv6)) return;
        HString value;
        check(host->get_CanonicalName(value.GetAddressOf()));
        UINT32 length;
        const wchar_t* text = value.GetRawBuffer(&length);
        if (length) results.push_back(std::wstring(text, length));
    }

    void local(bool localName)
    {
        auto info = factory<INetworkInformationStatics>(L"Windows.Networking.Connectivity.NetworkInformation");
        ComPtr<Collections::IVectorView<HostName*>> names;
        check(info->GetHostNames(&names));
        UINT32 count;
        check(names->get_Size(&count));
        for (UINT32 i = 0; i < count; ++i)
        {
            ComPtr<IHostName> host;
            check(names->GetAt(i, &host));
            append(host.Get(), localName);
            if (localName && !results.empty()) break;
        }
    }

    void resolve(const wchar_t* name)
    {
        auto hosts = factory<IHostNameFactory>(L"Windows.Networking.HostName");
        ComPtr<IHostName> host;
        check(hosts->CreateHostName(HStringReference(name).Get(), &host));
        auto sockets = factory<IDatagramSocketStatics>(L"Windows.Networking.Sockets.DatagramSocket");
        ComPtr<Lookup> op;
        check(sockets->GetEndpointPairsAsync(host.Get(), HStringReference(L"80").Get(), &op));
        auto callback = Make<Completion>();
        if (!callback) throw std::bad_alloc();
        callback->signal = signal;
        ComPtr<IAsyncInfo> info;
        check(op.As(&info));
        check(op->put_Completed(callback.Get()));
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            if (signal->stopped)
            {
                lock.unlock();
                info->Cancel();
                throw E_ABORT;
            }
            active = info;
            signal->changed.wait(lock, [&] { return signal->completed || signal->stopped; });
            active.Reset();
            if (signal->stopped) throw E_ABORT;
        }
        ComPtr<Pairs> pairs;
        check(op->GetResults(&pairs));
        UINT32 count;
        check(pairs->get_Size(&count));
        for (UINT32 i = 0; i < count; ++i)
        {
            ComPtr<IEndpointPair> pair;
            check(pairs->GetAt(i, &pair));
            ComPtr<IHostName> remote;
            check(pair->get_RemoteHostName(&remote));
            append(remote.Get(), false);
        }
    }
};

int32_t socketError(HRESULT hr)
{
    // WinRT reports Winsock errors as HRESULT_FROM_WIN32. Preserve any
    // unmapped failure code rather than claiming e.g. a host was not found.
    if (hr == E_ACCESSDENIED) return 10013; // WSAEACCES
    if (hr == E_INVALIDARG) return 10022; // WSAEINVAL
    if (hr == E_OUTOFMEMORY) return 10055; // WSAENOBUFS
    if (hr == E_ABORT || hr == HRESULT_FROM_WIN32(ERROR_CANCELLED)) return ERROR_OPERATION_ABORTED;
    if (hr == HRESULT_FROM_WIN32(ERROR_TIMEOUT)) return 10060; // WSAETIMEDOUT
    if (HRESULT_FACILITY(hr) == FACILITY_WIN32) return HRESULT_CODE(hr);
    return hr;
}
} // namespace

extern "C" void* windaot_dns_create()
{
    try { return new Request(); }
    catch (...) { return nullptr; }
}

extern "C" void windaot_dns_free(void* call)
{
    delete static_cast<Request*>(call);
}

extern "C" void windaot_dns_cancel(void* call)
{
    HRESULT hr = RoInitialize(RO_INIT_MULTITHREADED);
    static_cast<Request*>(call)->cancel();
    if (SUCCEEDED(hr)) RoUninitialize();
}

extern "C" int32_t windaot_dns_lookup(void* call, const wchar_t* host)
{
    Request& request = *static_cast<Request*>(call);
    try
    {
        Apartment apartment;
        {
            std::lock_guard<std::mutex> lock(request.signal->mutex);
            if (request.signal->stopped) return ERROR_OPERATION_ABORTED;
        }
        if (!host || !*host) request.local(!host);
        else request.resolve(host);
        return request.results.empty() ? 11001 : 0; // WSAHOST_NOT_FOUND
    }
    catch (HRESULT hr) { return socketError(hr); }
    catch (const std::bad_alloc&) { return socketError(E_OUTOFMEMORY); }
    catch (...) { return E_FAIL; }
}

extern "C" const wchar_t* windaot_dns_item(void* call, int32_t index)
{
    const auto& values = static_cast<Request*>(call)->results;
    return index >= 0 && static_cast<size_t>(index) < values.size() ? values[index].c_str() : nullptr;
}
