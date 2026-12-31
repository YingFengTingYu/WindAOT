// A real SDK IWeakReferenceSource with an independently owned lifetime.
#include <windows.h>
#include <wrl.h>
#include <atomic>

namespace
{
using namespace Microsoft::WRL;
std::atomic<int> destroyed{0};
struct Source final : RuntimeClass<RuntimeClassFlags<WinRt>, IInspectable, FtmBase>
{
    InspectableClass(L"WindAOT.Tests.WeakSource", BaseTrust);
public:
    ~Source() { ++destroyed; }
};
ComPtr<Source> owner;
}

extern "C" __declspec(dllexport) intptr_t __cdecl weak_probe(int operation)
{
    switch (operation)
    {
    case 0:
        if (!owner) owner = Make<Source>();
        return reinterpret_cast<intptr_t>(static_cast<IInspectable*>(owner.Get()));
    case 1: owner.Reset(); return S_OK;
    case 2: return destroyed.load();
    case 3: return CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    case 4: CoUninitialize(); return S_OK;
    default: return E_INVALIDARG;
    }
}
