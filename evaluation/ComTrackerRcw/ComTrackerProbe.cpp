// A native SDK tracker keeps even the CLR's GC-time calls outside managed code.
#include <windows.h>
#include <objbase.h>
#include <windows.ui.xaml.hosting.referencetracker.h>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <mutex>
#include <thread>
#ifdef DN2CPP_WINDOWS_HOST
#include <memory>
#include <windows.applicationmodel.core.h>
#include <windows.ui.core.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#endif

namespace
{
struct Manager final : IReferenceTrackerManager
{
    std::atomic<ULONG> refs{1};
    std::atomic<int> registrations{0};
    IReferenceTrackerHost* registeredHost = nullptr;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        *result = nullptr;
        if (iid != __uuidof(IUnknown) && iid != __uuidof(IReferenceTrackerManager)) return E_NOINTERFACE;
        AddRef();
        *result = this;
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
    HRESULT STDMETHODCALLTYPE ReferenceTrackingStarted() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE FindTrackerTargetsCompleted(boolean) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE ReferenceTrackingCompleted() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE SetReferenceTrackerHost(IReferenceTrackerHost* value) override
    {
        ++registrations;
        return value->QueryInterface(IID_PPV_ARGS(&registeredHost));
    }
} manager;

struct Tracker final : IReferenceTracker
{
    std::atomic<ULONG> refs{1};
    std::atomic<int> sources{0}, disconnects{0};
    int lookups = 0;
    std::mutex lock;
    std::condition_variable ready;

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** result) override
    {
        *result = nullptr;
        if (iid != __uuidof(IUnknown) && iid != __uuidof(IReferenceTracker)) return E_NOINTERFACE;
        AddRef();
        *result = this;
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
    ULONG STDMETHODCALLTYPE Release() override { return --refs; }
    HRESULT STDMETHODCALLTYPE ConnectFromTrackerSource() override { return S_OK; }
    HRESULT STDMETHODCALLTYPE DisconnectFromTrackerSource() override { ++disconnects; return S_OK; }
    HRESULT STDMETHODCALLTYPE FindTrackerTargets(IFindReferenceTargetsCallback*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetReferenceTrackerManager(IReferenceTrackerManager** result) override
    {
        // Hold the first import until the second has also missed its cache.
        std::unique_lock<std::mutex> guard(lock);
        ++lookups;
        ready.notify_all();
        if (!ready.wait_for(guard, std::chrono::seconds(5), [&] { return lookups >= 2; })) return E_FAIL;
        manager.AddRef();
        *result = &manager;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE AddRefFromTrackerSource() override { ++sources; return S_OK; }
    HRESULT STDMETHODCALLTYPE ReleaseFromTrackerSource() override { --sources; return S_OK; }
    HRESULT STDMETHODCALLTYPE PegFromTrackerSource() override { return S_OK; }
} tracker;

HRESULT endOtherContext()
{
    ULONG_PTR origin = 0;
    if (FAILED(CoGetContextToken(&origin))) return E_FAIL;
#ifdef DN2CPP_WINDOWS_HOST
    // Use the package's real application STA. Only desktop hosts can
    // create an independent STA by calling CoInitializeEx on a worker.
    using namespace Microsoft::WRL;
    using namespace ABI::Windows::ApplicationModel::Core;
    using namespace ABI::Windows::UI::Core;
    ComPtr<ICoreImmersiveApplication> factory;
    ComPtr<ICoreApplicationView> view;
    ComPtr<ICoreWindow> window;
    ComPtr<ICoreDispatcher> dispatcher;
    if (FAILED(RoGetActivationFactory(Wrappers::HStringReference(L"Windows.ApplicationModel.Core.CoreApplication").Get(),
                                      IID_PPV_ARGS(&factory))) ||
        FAILED(factory->get_MainView(&view)) || FAILED(view->get_CoreWindow(&window)) ||
        FAILED(window->get_Dispatcher(&dispatcher))) return E_FAIL;
    struct Result
    {
        HRESULT status = E_FAIL;
        std::mutex lock;
        std::condition_variable ready;
        bool done = false;
    };
    auto result = std::make_shared<Result>();
    using AgileHandler = Implements<RuntimeClassFlags<ClassicCom>, IDispatchedHandler, FtmBase>;
    auto callback = Callback<AgileHandler>([result, origin]() -> HRESULT {
        ULONG_PTR token = 0;
        HRESULT status = E_FAIL;
        if (SUCCEEDED(CoGetContextToken(&token)) && token != origin)
            status = manager.registeredHost->NotifyEndOfReferenceTrackingOnThread();
        std::lock_guard<std::mutex> guard(result->lock);
        result->status = status;
        result->done = true;
        result->ready.notify_one();
        return S_OK;
    });
    ComPtr<ABI::Windows::Foundation::IAsyncAction> action;
    if (!callback || FAILED(dispatcher->RunAsync(CoreDispatcherPriority_Normal, callback.Get(), &action))) return E_FAIL;
    std::unique_lock<std::mutex> guard(result->lock);
    if (!result->ready.wait_for(guard, std::chrono::seconds(10), [&] { return result->done; })) return E_FAIL;
    return result->status;
#else
    HRESULT status = E_FAIL;
    std::thread other([&] {
        if (FAILED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) return;
        ULONG_PTR token = 0;
        if (SUCCEEDED(CoGetContextToken(&token)) && token != origin)
            status = manager.registeredHost->NotifyEndOfReferenceTrackingOnThread();
        CoUninitialize();
    });
    other.join();
    return status;
#endif
}
}

extern "C" __declspec(dllexport) intptr_t __cdecl tracker_probe(int operation)
{
    switch (operation)
    {
    case 0: return reinterpret_cast<intptr_t>(&tracker);
    case 1: return manager.refs == 2 && manager.registrations == 1 && manager.registeredHost;
    case 2: return tracker.sources;
    case 3: return tracker.disconnects;
    case 4: return manager.registeredHost->NotifyEndOfReferenceTrackingOnThread();
    case 5: return tracker.refs;
    case 6: return CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    case 7: CoUninitialize(); return S_OK;
    case 8: return endOtherContext();
    default: return E_INVALIDARG;
    }
}
