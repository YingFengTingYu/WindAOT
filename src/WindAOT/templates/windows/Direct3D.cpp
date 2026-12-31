// The core window belongs to the dispatcher. After SetWindow returns the
// worker is the sole owner of the D3D immediate context and swap chain.
#include <windows.h>
#include <windows.ui.core.h>
#include <wrl/client.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <stdint.h>

using Microsoft::WRL::ComPtr;
using ABI::Windows::UI::Core::ICoreWindow;

namespace {
struct Surface
{
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> swap;
    UINT width, height;
};
Surface surface;
}

#define WIND_TRY(expr) do { HRESULT result_ = (expr); if (FAILED(result_)) return result_; } while (0)

HRESULT wind_create_surface(ICoreWindow* window)
{
    ABI::Windows::Foundation::Rect bounds;
    WIND_TRY(window->get_Bounds(&bounds));
    const D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_9_3 };
    WIND_TRY(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                               levels, 1, D3D11_SDK_VERSION, &surface.device, nullptr, &surface.context));
    ComPtr<IDXGIDevice> device;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIFactory2> factory;
    WIND_TRY(surface.device.As(&device));
    WIND_TRY(device->GetAdapter(&adapter));
    WIND_TRY(adapter->GetParent(IID_PPV_ARGS(&factory)));

    DXGI_SWAP_CHAIN_DESC1 desc = {};
    surface.width = desc.Width = bounds.Width >= 1 ? static_cast<UINT>(bounds.Width) : 1;
    surface.height = desc.Height = bounds.Height >= 1 ? static_cast<UINT>(bounds.Height) : 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.Scaling = DXGI_SCALING_STRETCH;
#ifdef WIND_PHONE80
    desc.BufferCount = 1;
    desc.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;
#else
    desc.BufferCount = 2;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
#endif
    return factory->CreateSwapChainForCoreWindow(surface.device.Get(), window, &desc, nullptr, &surface.swap);
}

extern "C" int32_t __cdecl windaot_windows_size(int32_t* width, int32_t* height)
{
    if (!width || !height || !surface.swap) return E_INVALIDARG;
    *width = static_cast<int32_t>(surface.width);
    *height = static_cast<int32_t>(surface.height);
    return S_OK;
}

extern "C" int32_t __cdecl windaot_windows_present(uint8_t* pixels, int32_t length, int32_t stride)
{
    if (!pixels || !surface.swap || stride < 0 || length < 0 ||
        stride < 4LL * surface.width || length < static_cast<int64_t>(stride) * (surface.height - 1) + 4LL * surface.width)
        return E_INVALIDARG;
    ComPtr<ID3D11Texture2D> buffer;
    WIND_TRY(surface.swap->GetBuffer(0, IID_PPV_ARGS(&buffer)));
    surface.context->UpdateSubresource(buffer.Get(), 0, nullptr, pixels, stride, 0);
    return surface.swap->Present(1, 0);
}
