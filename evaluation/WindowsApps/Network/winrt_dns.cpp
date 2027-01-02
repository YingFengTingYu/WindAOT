// Standalone SDK probe. No Winsock imports and no application data transfer.
#include <windows.h>
#include <roapi.h>
#include <windows.networking.connectivity.h>
#include <windows.networking.sockets.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <string>

using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Foundation;
using namespace ABI::Windows::Networking;
using namespace ABI::Windows::Networking::Connectivity;
using namespace ABI::Windows::Networking::Sockets;

typedef Collections::IVectorView<EndpointPair*> Pairs;
typedef IAsyncOperation<Pairs*> Lookup;
struct Completion : RuntimeClass<RuntimeClassFlags<ClassicCom>, IAsyncOperationCompletedHandler<Pairs*>, FtmBase>
{
    HANDLE signal;
    Completion() : signal(CreateEventExW(nullptr, nullptr, 0, EVENT_MODIFY_STATE | SYNCHRONIZE)) {}
    ~Completion() { if (signal) CloseHandle(signal); }
    HRESULT STDMETHODCALLTYPE Invoke(Lookup*, AsyncStatus) override
    {
        return SetEvent(signal) ? S_OK : HRESULT_FROM_WIN32(GetLastError());
    }
};

#define CHECK(expr) do { HRESULT result = (expr); if (FAILED(result)) return result; } while (0)

// Report only counts. Local names and network configuration are not logged.
extern "C" __declspec(dllexport) HRESULT lookup_local(UINT32* localCount, UINT32* remoteCount)
{
    RoInitializeWrapper apartment(RO_INIT_MULTITHREADED);
    CHECK(apartment);
    ComPtr<INetworkInformationStatics> info;
    CHECK(RoGetActivationFactory(HStringReference(L"Windows.Networking.Connectivity.NetworkInformation").Get(),
                                 IID_PPV_ARGS(&info)));
    ComPtr<Collections::IVectorView<HostName*>> names;
    CHECK(info->GetHostNames(&names));
    CHECK(names->get_Size(localCount));
    ComPtr<IHostNameFactory> hosts;
    CHECK(RoGetActivationFactory(HStringReference(L"Windows.Networking.HostName").Get(), IID_PPV_ARGS(&hosts)));
    ComPtr<IHostName> localhost;
    CHECK(hosts->CreateHostName(HStringReference(L"localhost").Get(), &localhost));
    ComPtr<IDatagramSocketStatics> sockets;
    CHECK(RoGetActivationFactory(HStringReference(L"Windows.Networking.Sockets.DatagramSocket").Get(),
                                 IID_PPV_ARGS(&sockets)));
    ComPtr<Lookup> operation;
    CHECK(sockets->GetEndpointPairsAsync(localhost.Get(), HStringReference(L"80").Get(), &operation));
    auto completion = Make<Completion>();
    if (!completion || !completion->signal) return E_OUTOFMEMORY;
    CHECK(operation->put_Completed(completion.Get()));
    DWORD wait = WaitForSingleObjectEx(completion->signal, 5000, FALSE);
    if (wait != WAIT_OBJECT_0)
    {
        HRESULT reason = HRESULT_FROM_WIN32(wait == WAIT_TIMEOUT ? ERROR_TIMEOUT : GetLastError());
        ComPtr<IAsyncInfo> pending;
        if (SUCCEEDED(operation.As(&pending))) pending->Cancel();
        return reason;
    }
    ComPtr<Pairs> pairs;
    CHECK(operation->GetResults(&pairs));
    CHECK(pairs->get_Size(remoteCount));
    if (!*remoteCount) return E_FAIL;
    for (UINT32 i = 0; i < *remoteCount; ++i)
    {
        ComPtr<IEndpointPair> pair;
        CHECK(pairs->GetAt(i, &pair));
        ComPtr<IHostName> remote;
        CHECK(pair->get_RemoteHostName(&remote));
        HString name;
        CHECK(remote->get_CanonicalName(name.GetAddressOf()));
        std::wstring text(name.GetRawBuffer(nullptr));
        if (text != L"::1" && text != L"127.0.0.1") return E_UNEXPECTED;
    }
    return S_OK;
}
