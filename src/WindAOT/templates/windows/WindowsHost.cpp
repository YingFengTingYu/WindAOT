// Native CoreApplication host. Use the SDK's ABI headers without a CLR,
// XAML bootstrap or C++ projection runtime.
#include <windows.h>
#include <roapi.h>
#include <windows.applicationmodel.core.h>
#include <windows.applicationmodel.h>
#include <windows.ui.core.h>
#include <windows.storage.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <thread>
#include <utility>

using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::ApplicationModel::Core;
using namespace ABI::Windows::ApplicationModel::Activation;
using namespace ABI::Windows::UI::Core;
using namespace ABI::Windows::Storage;

extern "C" int windaot_windows_main(int, wchar_t**);
extern "C" bool windaot_windows_sta();
#if !defined(WIND_MANAGED_VIEW) && !defined(WIND_DIRECT3D)
extern "C" void dn2cpp_windows_enable_foreground_wait(int32_t (*pump)(void*), void* dispatcher);

static int32_t process_pending(void* dispatcher)
{
    return static_cast<ICoreDispatcher*>(dispatcher)->ProcessEvents(CoreProcessEventsOption_ProcessAllIfPresent);
}
#endif
#ifdef WIND_DIRECT3D
HRESULT wind_create_surface(ICoreWindow* window);
#endif

#define WIND_TRY(expr) do { HRESULT status_ = (expr); if (FAILED(status_)) return status_; } while (0)

#ifdef DN2CPP_LEGACY_WINDOWS
// 8.x has no Win32 current-directory or module filename APIs for apps.
// Resolve the installed folder on an initialized apartment, before Main.
static std::wstring packageRoot;
static std::wstring packageImage;
static HRESULT locate_package()
{
    ComPtr<ABI::Windows::ApplicationModel::IPackageStatics> factory;
    ComPtr<ABI::Windows::ApplicationModel::IPackage> package;
    ComPtr<IStorageFolder> folder;
    ComPtr<IStorageItem> item;
    HString path;
    WIND_TRY(RoGetActivationFactory(HStringReference(L"Windows.ApplicationModel.Package").Get(),
                                   IID_PPV_ARGS(&factory)));
    WIND_TRY(factory->get_Current(&package));
    WIND_TRY(package->get_InstalledLocation(&folder));
    WIND_TRY(folder.As(&item));
    WIND_TRY(item->get_Path(path.GetAddressOf()));
    packageRoot = path.GetRawBuffer(nullptr);
    packageImage = packageRoot + L"\\" + WIND_EXECUTABLE;
    return S_OK;
}

extern "C" const wchar_t* windaot_package_path(bool image)
{
    return image ? packageImage.c_str() : packageRoot.c_str();
}
#endif

namespace {
std::atomic<int> exitCode{1};
std::atomic<bool> mainReturned{false};

#ifdef WIND_DIAGNOSTICS
// The package owns this directory. Do not use the current directory or
// attempt to write next to the executable in the read-only package.
HRESULT open_logs(std::wstring& path)
{
    ComPtr<IApplicationDataStatics> factory;
    ComPtr<IApplicationData> data;
    ComPtr<IStorageFolder> folder;
    ComPtr<IStorageItem> item;
    HString local;
    WIND_TRY(RoGetActivationFactory(HStringReference(L"Windows.Storage.ApplicationData").Get(),
                                   IID_PPV_ARGS(&factory)));
    WIND_TRY(factory->get_Current(&data));
    WIND_TRY(data->get_LocalFolder(&folder));
    WIND_TRY(folder.As(&item));
    WIND_TRY(item->get_Path(local.GetAddressOf()));
    path = local.GetRawBuffer(nullptr);
    path += L"\\windaot-";
    FILE* file = nullptr;
    if (_wfreopen_s(&file, (path + L"stdout.txt").c_str(), L"wb", stdout) ||
        _wfreopen_s(&file, (path + L"stderr.txt").c_str(), L"wb", stderr))
        return E_FAIL;
    // AppContainer shutdown can end the process before Main returns.
    // Keep completed diagnostic writes even if the CRT never flushes.
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    std::setvbuf(stderr, nullptr, _IONBF, 0);
    return S_OK;
}
#endif

void run_main(std::wstring activation, ICoreDispatcher* dispatcher)
{
    // Only the CoreApplication dispatcher owns an application STA. A worker
    // may initialize the MTA, but cannot initialize a desktop STA in this API family.
#ifndef WIND_MANAGED_VIEW
    bool worker = !windaot_windows_sta();
    if (worker && FAILED(RoInitialize(RO_INIT_MULTITHREADED))) std::_Exit(1);
#endif
#ifdef DN2CPP_LEGACY_WINDOWS
    (void)locate_package();
#endif
    int code = 1;
#ifdef WIND_DIAGNOSTICS
    std::wstring path;
    if (FAILED(open_logs(path))) std::_Exit(1);
#endif
    try {
#if !defined(WIND_MANAGED_VIEW) && !defined(WIND_DIRECT3D)
        // The MTA worker can block. On the STA, View::Run keeps the dispatcher
        // alive while foreground threads finish work that may need the UI.
        dn2cpp_windows_enable_foreground_wait(dispatcher ? process_pending : nullptr, dispatcher);
#else
        (void)dispatcher;
#endif
        // A WinRT launch supplies a single opaque string, not a shell command.
        wchar_t executable[] = WIND_EXECUTABLE;
        wchar_t* argv[] = {executable, activation.empty() ? nullptr : &activation[0], nullptr};
        code = windaot_windows_main(activation.empty() ? 1 : 2, argv);
    } catch (...) {
        std::fputs("Unhandled exception leaving the Windows entry point.\n", stderr);
    }
    std::fflush(nullptr);
#ifdef WIND_DIAGNOSTICS
    FILE* result = nullptr;
    if (_wfopen_s(&result, (path + L"result.txt").c_str(), L"wb") == 0) {
        std::fprintf(result, "%d\n", code);
        std::fclose(result);
    }
#endif
    exitCode.store(code, std::memory_order_release);
    mainReturned.store(true, std::memory_order_release);
#ifndef WIND_MANAGED_VIEW
    ComPtr<ICoreApplicationExit> shutdown;
    if (FAILED(RoGetActivationFactory(HStringReference(L"Windows.ApplicationModel.Core.CoreApplication").Get(),
                                      IID_PPV_ARGS(&shutdown))) || FAILED(shutdown->Exit()))
        std::_Exit(code);
    shutdown.Reset();
    if (worker) RoUninitialize();
#endif
}

class View final : public RuntimeClass<RuntimeClassFlags<WinRt>, IFrameworkView>
{
    InspectableClass(L"WindAOT.App", BaseTrust);
    ComPtr<ICoreApplicationView> view_;
    ComPtr<ICoreWindow> window_;
    EventRegistrationToken activated_;
    bool started_ = false;
    bool closed_ = false;
    bool pendingMain_ = false;
    std::wstring activation_;

    HRESULT activate(ICoreApplicationView*, IActivatedEventArgs* args)
    {
        WIND_TRY(window_->Activate());
        // The process owns one GC, entry thread and module-initializer set.
        if (started_) return S_OK;
        ComPtr<ILaunchActivatedEventArgs> launch;
        HString text;
        if (SUCCEEDED(args->QueryInterface(IID_PPV_ARGS(&launch))))
            WIND_TRY(launch->get_Arguments(text.GetAddressOf()));
        UINT32 length = 0;
        const wchar_t* value = text.GetRawBuffer(&length);
        try {
            started_ = true;
            if (windaot_windows_sta()) {
                // Let Activated return before entering Main. A game loop must
                // not block activation, and Exit cannot run in this callback.
                activation_.assign(value, length);
                pendingMain_ = true;
            }
            else std::thread(run_main, std::wstring(value, length), nullptr).detach();
        } catch (...) { return E_FAIL; }
        return S_OK;
    }
public:
    IFACEMETHOD(Initialize)(ICoreApplicationView* view) override
    {
        typedef ABI::Windows::Foundation::ITypedEventHandler<CoreApplicationView*, IActivatedEventArgs*> Handler;
        auto callback = Callback<Handler>(this, &View::activate);
        if (!callback) return E_OUTOFMEMORY;
        WIND_TRY(view->add_Activated(callback.Get(), &activated_));
        view_ = view;
        return S_OK;
    }
    IFACEMETHOD(SetWindow)(ICoreWindow* window) override
    {
        window_ = window;
#ifdef WIND_DIRECT3D
        WIND_TRY(wind_create_surface(window));
#endif
        return S_OK;
    }
    IFACEMETHOD(Load)(HSTRING) override { return S_OK; }
    IFACEMETHOD(Run)() override
    {
        ComPtr<ICoreDispatcher> dispatcher;
        WIND_TRY(window_->get_Dispatcher(&dispatcher));
        typedef ABI::Windows::Foundation::ITypedEventHandler<CoreWindow*, CoreWindowEventArgs*> Handler;
        auto closed = Callback<Handler>([this](ICoreWindow*, ICoreWindowEventArgs*) -> HRESULT {
            closed_ = true;
            return S_OK;
        });
        if (!closed) return E_OUTOFMEMORY;
        EventRegistrationToken token = {};
        WIND_TRY(window_->add_Closed(closed.Get(), &token));
        // A dispatch iteration may return while the worker is still in
        // Main (including a blocking Present). Wait for an explicit end.
        HRESULT status = S_OK;
        while (SUCCEEDED(status) && !closed_ && !mainReturned.load(std::memory_order_acquire)) {
            // Activation can arrive before Run or inside ProcessEvents. Keep
            // the entry point on the CoreWindow STA in both cases.
            if (pendingMain_) {
                pendingMain_ = false;
                run_main(std::move(activation_), dispatcher.Get());
                break;
            }
            status = dispatcher->ProcessEvents(CoreProcessEventsOption_ProcessOneAndAllPending);
        }
        window_->remove_Closed(token);
        return status;
    }
    IFACEMETHOD(Uninitialize)() override
    {
        if (view_) view_->remove_Activated(activated_);
        view_.Reset();
        window_.Reset();
        return S_OK;
    }
};

class Source final : public RuntimeClass<RuntimeClassFlags<WinRt>, IFrameworkViewSource, FtmBase>
{
    InspectableClass(L"WindAOT.ViewSource", BaseTrust);
public:
    IFACEMETHOD(CreateView)(IFrameworkView** view) override
    {
        *view = Make<View>().Detach();
        return *view ? S_OK : E_OUTOFMEMORY;
    }
};
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
#ifdef WIND_MANAGED_VIEW
    // A .NET UWP project owns CoreApplication.Run / Application.Start and
    // receives the activation through its own view or XAML application.
    WIND_TRY(RoInitialize(RO_INIT_MULTITHREADED));
    run_main(std::wstring(), nullptr);
    std::_Exit(exitCode.load(std::memory_order_acquire));
#else
    WIND_TRY(RoInitialize(RO_INIT_MULTITHREADED));
    ComPtr<ICoreApplication> app;
    WIND_TRY(RoGetActivationFactory(HStringReference(L"Windows.ApplicationModel.Core.CoreApplication").Get(),
                                   IID_PPV_ARGS(&app)));
    auto source = Make<Source>();
    if (!source) return E_OUTOFMEMORY;
    HRESULT hr = app->Run(source.Get());
    const int result = FAILED(hr) ? static_cast<int>(hr) : exitCode.load(std::memory_order_acquire);
#ifdef WIND_STORE_VIEW
    // VC11/12 app CRTs do not implement _exit as a normal process exit.
    // VC12 explicitly fast-fails there. Let the app CRT finish wWinMain.
    return result;
#else
    // Runtime workers live for the process lifetime. Avoid static teardown
    // racing them, just as on the desktop console path.
    std::_Exit(result);
#endif
#endif
}
