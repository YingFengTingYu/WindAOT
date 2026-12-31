// SetWindow creates the surface. Only the thread running Main uses its
// immediate context and swap chain after activation.
#include <windows.h>
#include <windows.ui.core.h>
#include <wrl/client.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <stdint.h>
#include "WindVertex.h"
#include "WindPixel.h"

using Microsoft::WRL::ComPtr;
using ABI::Windows::UI::Core::ICoreWindow;

namespace {
struct Surface
{
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> swap;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11Texture2D> upload;
    ComPtr<ID3D11ShaderResourceView> source;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11Buffer> vertices;
    UINT width, height;
};
Surface surface;
}

#define WIND_TRY(expr) do { HRESULT result_ = (expr); if (FAILED(result_)) return result_; } while (0)

// Keep the CPU upload separate from the presentable buffer. Drawing a
// textured strip works on both discard and flip-model swap chains. The
// shaders are compiled for feature level 9_3 by the selected SDK at build time.
static HRESULT create_blit_pipeline(DXGI_FORMAT format)
{
    D3D11_TEXTURE2D_DESC texture = {};
    texture.Width = surface.width;
    texture.Height = surface.height;
    texture.MipLevels = texture.ArraySize = texture.SampleDesc.Count = 1;
    texture.Format = format;
    texture.Usage = D3D11_USAGE_DEFAULT;
    texture.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    WIND_TRY(surface.device->CreateTexture2D(&texture, nullptr, &surface.upload));
    WIND_TRY(surface.device->CreateShaderResourceView(surface.upload.Get(), nullptr, &surface.source));

    D3D11_SAMPLER_DESC sampler = {};
    sampler.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
    sampler.AddressU = sampler.AddressV = sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampler.MaxAnisotropy = 1;
    sampler.ComparisonFunc = D3D11_COMPARISON_NEVER;
    sampler.MaxLOD = D3D11_FLOAT32_MAX;
    WIND_TRY(surface.device->CreateSamplerState(&sampler, &surface.sampler));
    WIND_TRY(surface.device->CreateVertexShader(wind_vs, sizeof(wind_vs), nullptr, &surface.vs));
    WIND_TRY(surface.device->CreatePixelShader(wind_ps, sizeof(wind_ps), nullptr, &surface.ps));

    const D3D11_INPUT_ELEMENT_DESC fields[] = {
        { "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
        { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 8, D3D11_INPUT_PER_VERTEX_DATA, 0 }
    };
    WIND_TRY(surface.device->CreateInputLayout(fields, 2, wind_vs, sizeof(wind_vs), &surface.layout));
    const float vertices[][4] = {
        { -1,  1, 0, 0 }, {  1,  1, 1, 0 },
        { -1, -1, 0, 1 }, {  1, -1, 1, 1 }
    };
    D3D11_BUFFER_DESC vb = {};
    vb.ByteWidth = sizeof(vertices);
    vb.Usage = D3D11_USAGE_IMMUTABLE;
    vb.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    D3D11_SUBRESOURCE_DATA init = { vertices, 0, 0 };
    WIND_TRY(surface.device->CreateBuffer(&vb, &init, &surface.vertices));

    UINT step = sizeof(vertices[0]), offset = 0;
    surface.context->IASetVertexBuffers(0, 1, surface.vertices.GetAddressOf(), &step, &offset);
    surface.context->IASetInputLayout(surface.layout.Get());
    surface.context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
    surface.context->VSSetShader(surface.vs.Get(), nullptr, 0);
    surface.context->PSSetShader(surface.ps.Get(), nullptr, 0);
    surface.context->PSSetSamplers(0, 1, surface.sampler.GetAddressOf());
    D3D11_VIEWPORT viewport = { 0, 0, static_cast<float>(surface.width), static_cast<float>(surface.height), 0, 1 };
    surface.context->RSSetViewports(1, &viewport);
    return S_OK;
}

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
    WIND_TRY(factory->CreateSwapChainForCoreWindow(surface.device.Get(), window, &desc, nullptr, &surface.swap));
    ComPtr<ID3D11Texture2D> buffer;
    WIND_TRY(surface.swap->GetBuffer(0, IID_PPV_ARGS(&buffer)));
    WIND_TRY(surface.device->CreateRenderTargetView(buffer.Get(), nullptr, &surface.target));
    return create_blit_pipeline(desc.Format);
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
    surface.context->UpdateSubresource(surface.upload.Get(), 0, nullptr, pixels, stride, 0);
    surface.context->PSSetShaderResources(0, 1, surface.source.GetAddressOf());
    // A flip-model Present unbinds the render target.
    surface.context->OMSetRenderTargets(1, surface.target.GetAddressOf(), nullptr);
    surface.context->Draw(4, 0);
    return surface.swap->Present(1, 0);
}
