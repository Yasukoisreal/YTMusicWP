#include "CanvasVideoPlayer.h"
#include "CanvasShaders.h"

#include <d3d11_1.h>
#include <dxgi1_3.h>
#include <windows.ui.xaml.media.dxinterop.h>
#include <mferror.h>
#include <ppltasks.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <mutex>

using namespace CanvasVideoComponent;
using namespace Microsoft::WRL;
using namespace Platform;
using namespace Windows::Foundation;
using namespace Windows::System::Threading;
using namespace Windows::UI::Core;
using namespace Windows::UI::Xaml::Controls;

namespace
{
    String^ FormatHr(const wchar_t* prefix, HRESULT hr)
    {
        wchar_t buf[160];
        swprintf_s(buf, L"%s (0x%08X)", prefix, static_cast<unsigned int>(hr));
        return ref new String(buf);
    }

    struct QuadVertex
    {
        float x;
        float y;
        float u;
        float v;
    };

    struct Float4Constants
    {
        float x;
        float y;
        float z;
        float w;
    };
}

struct CanvasVideoPlayer::PlayerState
{
    HANDLE wakeEvent;
    HANDLE doneEvent;
    std::atomic<bool> stopped;
    std::atomic<bool> playing;
    bool mfStarted;

    int maxWidth;

    std::mutex stateMutex;
    UINT32 frameW;
    UINT32 frameH;
    UINT32 cropX;
    UINT32 cropY;
    UINT32 visW;
    UINT32 visH;
    INT32 defaultStride;
    bool isNv12;
    bool isBt709;
    bool isFullRange;
    int dstW;
    int dstH;

    std::mutex d3dMutex;
    ComPtr<ID3D11Device> d3dDevice;
    ComPtr<ID3D11DeviceContext> d3dContext;
    ComPtr<IDXGISwapChain1> swapChain;
    UINT resetToken;
    ComPtr<IMFDXGIDeviceManager> dxgiManager;

    bool useVideoProcessor;
    ComPtr<ID3D11VideoDevice> videoDevice;
    ComPtr<ID3D11VideoContext> videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> videoEnum;
    ComPtr<ID3D11VideoProcessor> videoProc;
    UINT32 vpInW;
    UINT32 vpInH;
    int vpOutW;
    int vpOutH;

    bool useR8R8;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> psR8R8;
    ComPtr<ID3D11PixelShader> psA8BGRA;
    ComPtr<ID3D11PixelShader> psBGRA;
    ComPtr<ID3D11InputLayout> inputLayout;
    ComPtr<ID3D11Buffer> vertexBuffer;
    ComPtr<ID3D11Buffer> vsConstants;
    ComPtr<ID3D11Buffer> psConstants;
    ComPtr<ID3D11SamplerState> sampLinear;
    ComPtr<ID3D11SamplerState> sampPoint;
    ComPtr<ID3D11RasterizerState> rastNoCull;

    UINT32 texW;
    UINT32 texH;
    bool texIsNv12;
    bool texUseR8R8;
    ComPtr<ID3D11Texture2D> texY;
    ComPtr<ID3D11ShaderResourceView> srvY;
    ComPtr<ID3D11Texture2D> texUV;
    ComPtr<ID3D11ShaderResourceView> srvUV;
    ComPtr<ID3D11Texture2D> texBGRA;
    ComPtr<ID3D11ShaderResourceView> srvBGRA;
    int swapW;
    int swapH;

    std::mutex errorMutex;
    Platform::String^ lastError;

    PlayerState()
        : wakeEvent(nullptr)
        , doneEvent(nullptr)
        , stopped(false)
        , playing(false)
        , mfStarted(false)
        , maxWidth(360)
        , frameW(0)
        , frameH(0)
        , cropX(0)
        , cropY(0)
        , visW(0)
        , visH(0)
        , defaultStride(0)
        , isNv12(true)
        , isBt709(false)
        , isFullRange(false)
        , dstW(0)
        , dstH(0)
        , resetToken(0)
        , useVideoProcessor(false)
        , vpInW(0)
        , vpInH(0)
        , vpOutW(0)
        , vpOutH(0)
        , useR8R8(false)
        , texW(0)
        , texH(0)
        , texIsNv12(true)
        , texUseR8R8(false)
        , swapW(0)
        , swapH(0)
    {
        HRESULT hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
        mfStarted = SUCCEEDED(hr);
        wakeEvent = CreateEventEx(nullptr, nullptr, 0, EVENT_ALL_ACCESS);
        doneEvent = CreateEventEx(nullptr, nullptr, CREATE_EVENT_MANUAL_RESET | CREATE_EVENT_INITIAL_SET, EVENT_ALL_ACCESS);
    }

    ~PlayerState()
    {
        ReleaseD3D();
        if (wakeEvent != nullptr)
        {
            CloseHandle(wakeEvent);
            wakeEvent = nullptr;
        }
        if (doneEvent != nullptr)
        {
            CloseHandle(doneEvent);
            doneEvent = nullptr;
        }
        if (mfStarted)
        {
            MFShutdown();
            mfStarted = false;
        }
    }

    void ReleaseD3D()
    {
        std::lock_guard<std::mutex> lock(d3dMutex);
        if (d3dContext)
        {
            d3dContext->ClearState();
            d3dContext->Flush();
        }
        srvBGRA.Reset();
        texBGRA.Reset();
        srvUV.Reset();
        texUV.Reset();
        srvY.Reset();
        texY.Reset();
        texW = 0;
        texH = 0;

        videoProc.Reset();
        videoEnum.Reset();
        videoContext.Reset();
        videoDevice.Reset();
        useVideoProcessor = false;
        vpInW = 0;
        vpInH = 0;
        vpOutW = 0;
        vpOutH = 0;

        rastNoCull.Reset();
        sampPoint.Reset();
        sampLinear.Reset();
        psConstants.Reset();
        vsConstants.Reset();
        vertexBuffer.Reset();
        inputLayout.Reset();
        psBGRA.Reset();
        psA8BGRA.Reset();
        psR8R8.Reset();
        vs.Reset();

        swapChain.Reset();
        swapW = 0;
        swapH = 0;
        dxgiManager.Reset();

        if (d3dDevice)
        {
            ComPtr<IDXGIDevice3> dxgi3;
            if (SUCCEEDED(d3dDevice.As(&dxgi3)) && dxgi3)
            {
                dxgi3->Trim();
            }
        }
        d3dContext.Reset();
        d3dDevice.Reset();
    }

    void SetLastError(String^ err)
    {
        std::lock_guard<std::mutex> lock(errorMutex);
        lastError = err;
    }

    String^ GetLastError()
    {
        std::lock_guard<std::mutex> lock(errorMutex);
        return lastError;
    }
};

CanvasVideoPlayer::CanvasVideoPlayer()
    : _firstFrameFired(false)
    , _state(std::make_shared<PlayerState>())
{
}

CanvasVideoPlayer::~CanvasVideoPlayer()
{
    Stop();
}

int CanvasVideoPlayer::VideoWidth::get()
{
    auto state = _state;
    if (!state) return 0;
    std::lock_guard<std::mutex> lock(state->stateMutex);
    return static_cast<int>(state->visW);
}

int CanvasVideoPlayer::VideoHeight::get()
{
    auto state = _state;
    if (!state) return 0;
    std::lock_guard<std::mutex> lock(state->stateMutex);
    return static_cast<int>(state->visH);
}

int CanvasVideoPlayer::SwapWidth::get()
{
    auto state = _state;
    if (!state) return 0;
    std::lock_guard<std::mutex> lock(state->stateMutex);
    return state->dstW;
}

int CanvasVideoPlayer::SwapHeight::get()
{
    auto state = _state;
    if (!state) return 0;
    std::lock_guard<std::mutex> lock(state->stateMutex);
    return state->dstH;
}

String^ CanvasVideoPlayer::LastError::get()
{
    auto state = _state;
    return state ? state->GetLastError() : nullptr;
}

IAsyncOperation<bool>^ CanvasVideoPlayer::OpenAsync(String^ filePath, int maxWidth, SwapChainPanel^ targetPanel)
{
    auto state = _state;
    if (filePath == nullptr || filePath->IsEmpty() || targetPanel == nullptr)
    {
        if (state) state->SetLastError(L"Invalid arguments");
        return concurrency::create_async([]() { return false; });
    }
    if (!state || !state->mfStarted)
    {
        if (state) state->SetLastError(L"MFStartup failed");
        return concurrency::create_async([]() { return false; });
    }

    _dispatcher = targetPanel->Dispatcher;
    _targetPanel = targetPanel;
    _firstFrameFired = false;

    state->maxWidth = (std::max)(120, (std::min)(360, maxWidth));
    state->stopped.store(false);
    state->playing.store(false);
    state->SetLastError(nullptr);

    if (state->doneEvent != nullptr)
    {
        ResetEvent(state->doneEvent);
    }

    std::wstring path(filePath->Data());
    CanvasVideoPlayer^ self = this;

    return concurrency::create_async([self, state, path]() -> bool
    {
        if (state->stopped.load())
        {
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        if (!InitD3DResources(state))
        {
            if (state->GetLastError() == nullptr)
            {
                state->SetLastError(L"D3D11 initialization failed");
            }
            state->ReleaseD3D();
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        auto createConfiguredReader = [&](bool attachDxgi, bool enableVideoProc, const GUID& subtype, ComPtr<IMFSourceReader>& outReader, HRESULT& outHr) -> bool
        {
            outReader.Reset();
            ComPtr<IMFAttributes> attrs;
            outHr = MFCreateAttributes(&attrs, 3);
            if (FAILED(outHr)) return false;

            attrs->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
            if (attachDxgi && state->dxgiManager)
            {
                attrs->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, state->dxgiManager.Get());
            }
            if (enableVideoProc)
            {
                attrs->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
            }

            ComPtr<IMFSourceReader> candidate;
            outHr = MFCreateSourceReaderFromURL(path.c_str(), attrs.Get(), &candidate);
            if (FAILED(outHr) || !candidate) return false;

            candidate->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE);
            outHr = candidate->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), TRUE);
            if (FAILED(outHr)) return false;

            ComPtr<IMFMediaType> targetType;
            outHr = MFCreateMediaType(&targetType);
            if (SUCCEEDED(outHr)) outHr = targetType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            if (SUCCEEDED(outHr)) outHr = targetType->SetGUID(MF_MT_SUBTYPE, subtype);
            if (SUCCEEDED(outHr))
            {
                outHr = candidate->SetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), nullptr, targetType.Get());
            }
            if (FAILED(outHr)) return false;

            outReader = candidate;
            return true;
        };

        ComPtr<IMFSourceReader> reader;
        HRESULT hr = S_OK;
        bool configured = false;

        if (state->useVideoProcessor && state->dxgiManager)
        {
            configured = createConfiguredReader(true, false, MFVideoFormat_NV12, reader, hr);
        }
        if (!configured)
        {
            configured = createConfiguredReader(false, false, MFVideoFormat_NV12, reader, hr);
        }
        if (!configured)
        {
            configured = createConfiguredReader(false, true, MFVideoFormat_RGB32, reader, hr);
        }

        if (!configured || !reader)
        {
            state->SetLastError(FormatHr(L"IMFSourceReader configuration failed", hr));
            state->ReleaseD3D();
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        if (!UpdateMediaFormat(state, reader.Get()) || !EnsureSwapChainAndTextures(state))
        {
            if (state->GetLastError() == nullptr)
            {
                state->SetLastError(L"Failed to negotiate video media type or swap chain");
            }
            reader.Reset();
            state->ReleaseD3D();
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        bool gotFirst = false;
        LONGLONG firstPts = 0;
        for (int attempt = 0; attempt < 8 && !state->stopped.load() && !gotFirst; ++attempt)
        {
            DWORD streamIdx = 0;
            DWORD flags = 0;
            LONGLONG pts = 0;
            ComPtr<IMFSample> sample;
            hr = reader->ReadSample(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), 0, &streamIdx, &flags, &pts, &sample);
            if (FAILED(hr))
            {
                state->SetLastError(FormatHr(L"Initial ReadSample failed", hr));
                reader.Reset();
                state->ReleaseD3D();
                if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
                return false;
            }
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)
            {
                UpdateMediaFormat(state, reader.Get());
                EnsureSwapChainAndTextures(state);
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM)
            {
                break;
            }
            if (sample)
            {
                gotFirst = RenderSample(state, sample.Get());
                sample.Reset();
                if (gotFirst)
                {
                    firstPts = pts;
                    std::lock_guard<std::mutex> lock(state->d3dMutex);
                    if (state->swapChain)
                    {
                        state->swapChain->Present(0, 0);
                    }
                }
            }
        }

        if (!gotFirst || state->stopped.load())
        {
            if (!state->stopped.load() && state->GetLastError() == nullptr)
            {
                state->SetLastError(L"No decodable video frames");
            }
            reader.Reset();
            state->ReleaseD3D();
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        self->AttachSwapChainAndNotifyFirstFrame(state);

        ThreadPool::RunAsync(ref new WorkItemHandler([self, state, reader, firstPts](IAsyncAction^)
        {
            DecodeLoop(self, state, reader);
        }));
        (void)firstPts;

        return true;
    });
}

void CanvasVideoPlayer::Play()
{
    auto state = _state;
    if (!state || state->stopped.load()) return;
    state->playing.store(true);
    if (state->wakeEvent != nullptr)
    {
        SetEvent(state->wakeEvent);
    }
}

void CanvasVideoPlayer::Pause()
{
    auto state = _state;
    if (!state) return;
    state->playing.store(false);
    if (state->wakeEvent != nullptr)
    {
        SetEvent(state->wakeEvent);
    }
}

void CanvasVideoPlayer::Stop()
{
    auto state = _state;
    if (state)
    {
        bool wasStopped = state->stopped.exchange(true);
        state->playing.store(false);
        if (state->wakeEvent != nullptr)
        {
            SetEvent(state->wakeEvent);
        }
        if (!wasStopped && state->doneEvent != nullptr)
        {
            WaitForSingleObjectEx(state->doneEvent, 500, FALSE);
        }
    }

    SwapChainPanel^ panel = _targetPanel;
    CoreDispatcher^ disp = _dispatcher;
    _targetPanel = nullptr;
    if (panel != nullptr)
    {
        auto detach = [panel]()
        {
            try
            {
                ComPtr<ISwapChainPanelNative> panelNative;
                IUnknown* unk = reinterpret_cast<IUnknown*>(panel);
                if (unk != nullptr && SUCCEEDED(unk->QueryInterface(IID_PPV_ARGS(&panelNative))) && panelNative)
                {
                    panelNative->SetSwapChain(nullptr);
                }
            }
            catch (...) { }
        };

        if (disp != nullptr && !disp->HasThreadAccess)
        {
            disp->RunAsync(CoreDispatcherPriority::Normal, ref new DispatchedHandler(detach));
        }
        else
        {
            detach();
        }
    }

    if (state)
    {
        state->ReleaseD3D();
    }
}

bool CanvasVideoPlayer::InitD3DResources(const std::shared_ptr<PlayerState>& state)
{
    if (!state) return false;
    std::lock_guard<std::mutex> lock(state->d3dMutex);
    if (state->d3dDevice) return true;

    static const D3D_FEATURE_LEVEL levels[] =
    {
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0,
        D3D_FEATURE_LEVEL_10_1,
        D3D_FEATURE_LEVEL_10_0,
        D3D_FEATURE_LEVEL_9_3
    };

    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    D3D_FEATURE_LEVEL actualLevel = D3D_FEATURE_LEVEL_9_3;
    bool hasVideoFlag = true;

    HRESULT hr = D3D11CreateDevice(
        nullptr,
        D3D_DRIVER_TYPE_HARDWARE,
        nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
        levels,
        ARRAYSIZE(levels),
        D3D11_SDK_VERSION,
        &device,
        &actualLevel,
        &context);

    if (FAILED(hr))
    {
        hasVideoFlag = false;
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_HARDWARE,
            nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            levels,
            ARRAYSIZE(levels),
            D3D11_SDK_VERSION,
            &device,
            &actualLevel,
            &context);
    }

    if (FAILED(hr))
    {
        hasVideoFlag = false;
        hr = D3D11CreateDevice(
            nullptr,
            D3D_DRIVER_TYPE_WARP,
            nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            levels,
            ARRAYSIZE(levels),
            D3D11_SDK_VERSION,
            &device,
            &actualLevel,
            &context);
    }

    if (FAILED(hr) || !device || !context)
    {
        state->SetLastError(FormatHr(L"D3D11CreateDevice failed", hr));
        return false;
    }

    ComPtr<ID3D10Multithread> multithread;
    if (SUCCEEDED(device.As(&multithread)) && multithread)
    {
        multithread->SetMultithreadProtected(TRUE);
    }

    hr = device->CreateVertexShader(g_CanvasVSBytes, sizeof(g_CanvasVSBytes), nullptr, &state->vs);
    if (SUCCEEDED(hr))
    {
        hr = device->CreatePixelShader(g_CanvasPS_R8R8Bytes, sizeof(g_CanvasPS_R8R8Bytes), nullptr, &state->psR8R8);
    }
    if (SUCCEEDED(hr))
    {
        hr = device->CreatePixelShader(g_CanvasPS_A8BGRABytes, sizeof(g_CanvasPS_A8BGRABytes), nullptr, &state->psA8BGRA);
    }
    if (SUCCEEDED(hr))
    {
        hr = device->CreatePixelShader(g_CanvasPS_BGRABytes, sizeof(g_CanvasPS_BGRABytes), nullptr, &state->psBGRA);
    }
    if (FAILED(hr))
    {
        state->SetLastError(FormatHr(L"CreateShader failed", hr));
        return false;
    }

    static const D3D11_INPUT_ELEMENT_DESC layoutDesc[] =
    {
        { "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
        { "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 8, D3D11_INPUT_PER_VERTEX_DATA, 0 }
    };
    hr = device->CreateInputLayout(layoutDesc, ARRAYSIZE(layoutDesc), g_CanvasVSBytes, sizeof(g_CanvasVSBytes), &state->inputLayout);
    if (FAILED(hr))
    {
        state->SetLastError(FormatHr(L"CreateInputLayout failed", hr));
        return false;
    }

    static const QuadVertex quad[4] =
    {
        { -1.0f,  1.0f, 0.0f, 0.0f },
        {  1.0f,  1.0f, 1.0f, 0.0f },
        { -1.0f, -1.0f, 0.0f, 1.0f },
        {  1.0f, -1.0f, 1.0f, 1.0f }
    };
    D3D11_BUFFER_DESC vbDesc = {};
    vbDesc.ByteWidth = sizeof(quad);
    vbDesc.Usage = D3D11_USAGE_IMMUTABLE;
    vbDesc.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    D3D11_SUBRESOURCE_DATA vbData = { quad, 0, 0 };
    hr = device->CreateBuffer(&vbDesc, &vbData, &state->vertexBuffer);
    if (FAILED(hr)) return false;

    D3D11_BUFFER_DESC cbDesc = {};
    cbDesc.ByteWidth = sizeof(Float4Constants);
    cbDesc.Usage = D3D11_USAGE_DEFAULT;
    cbDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    hr = device->CreateBuffer(&cbDesc, nullptr, &state->vsConstants);
    if (FAILED(hr)) return false;
    hr = device->CreateBuffer(&cbDesc, nullptr, &state->psConstants);
    if (FAILED(hr)) return false;

    D3D11_SAMPLER_DESC sampDesc = {};
    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    sampDesc.AddressU = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressV = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampDesc.MaxAnisotropy = 1;
    sampDesc.ComparisonFunc = D3D11_COMPARISON_NEVER;
    sampDesc.MaxLOD = D3D11_FLOAT32_MAX;
    hr = device->CreateSamplerState(&sampDesc, &state->sampLinear);
    if (FAILED(hr)) return false;

    sampDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
    hr = device->CreateSamplerState(&sampDesc, &state->sampPoint);
    if (FAILED(hr)) return false;

    D3D11_RASTERIZER_DESC rastDesc = {};
    rastDesc.FillMode = D3D11_FILL_SOLID;
    rastDesc.CullMode = D3D11_CULL_NONE;
    rastDesc.DepthClipEnable = TRUE;
    hr = device->CreateRasterizerState(&rastDesc, &state->rastNoCull);
    if (FAILED(hr)) return false;

    UINT fmtY = 0, fmtUV = 0;
    bool r8Ok = SUCCEEDED(device->CheckFormatSupport(DXGI_FORMAT_R8_UNORM, &fmtY))
        && ((fmtY & (D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_SHADER_SAMPLE)) == (D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_SHADER_SAMPLE));
    bool r8g8Ok = SUCCEEDED(device->CheckFormatSupport(DXGI_FORMAT_R8G8_UNORM, &fmtUV))
        && ((fmtUV & (D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_SHADER_SAMPLE)) == (D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_SHADER_SAMPLE));
    state->useR8R8 = (r8Ok && r8g8Ok);

    state->useVideoProcessor = false;
    if (hasVideoFlag)
    {
        ComPtr<ID3D11VideoDevice> vDev;
        ComPtr<ID3D11VideoContext> vCtx;
        if (SUCCEEDED(device.As(&vDev)) && vDev && SUCCEEDED(context.As(&vCtx)) && vCtx)
        {
            ComPtr<IMFDXGIDeviceManager> mgr;
            UINT token = 0;
            if (SUCCEEDED(MFCreateDXGIDeviceManager(&token, &mgr)) && mgr && SUCCEEDED(mgr->ResetDevice(device.Get(), token)))
            {
                state->videoDevice = vDev;
                state->videoContext = vCtx;
                state->dxgiManager = mgr;
                state->resetToken = token;
                state->useVideoProcessor = true;
            }
        }
    }

    state->d3dDevice = device;
    state->d3dContext = context;
    return true;
}

bool CanvasVideoPlayer::UpdateMediaFormat(const std::shared_ptr<PlayerState>& state, IMFSourceReader* reader)
{
    if (!state || reader == nullptr) return false;
    ComPtr<IMFMediaType> outType;
    HRESULT hr = reader->GetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), &outType);
    if (FAILED(hr) || !outType) return false;

    GUID subtype = GUID_NULL;
    outType->GetGUID(MF_MT_SUBTYPE, &subtype);
    bool isNv12 = (subtype == MFVideoFormat_NV12);

    UINT32 fw = 0, fh = 0;
    hr = MFGetAttributeSize(outType.Get(), MF_MT_FRAME_SIZE, &fw, &fh);
    if (FAILED(hr) || fw == 0 || fh == 0) return false;

    UINT32 cropX = 0, cropY = 0, visW = fw, visH = fh;
    MFVideoArea area = {};
    if (SUCCEEDED(outType->GetBlob(MF_MT_MINIMUM_DISPLAY_APERTURE, reinterpret_cast<UINT8*>(&area), sizeof(area), nullptr)))
    {
        if (area.Area.cx > 0 && area.Area.cy > 0)
        {
            UINT32 ox = area.OffsetX.value >= 0 ? static_cast<UINT32>(area.OffsetX.value) : 0;
            UINT32 oy = area.OffsetY.value >= 0 ? static_cast<UINT32>(area.OffsetY.value) : 0;
            if (ox < fw && oy < fh)
            {
                cropX = ox;
                cropY = oy;
                visW = (std::min)(static_cast<UINT32>(area.Area.cx), fw - ox);
                visH = (std::min)(static_cast<UINT32>(area.Area.cy), fh - oy);
            }
        }
    }

    UINT32 rawStride = 0;
    INT32 stride = 0;
    if (SUCCEEDED(outType->GetUINT32(MF_MT_DEFAULT_STRIDE, &rawStride)))
    {
        stride = static_cast<INT32>(rawStride);
    }
    else
    {
        stride = isNv12 ? static_cast<INT32>(fw) : static_cast<INT32>(fw * 4);
    }

    UINT32 yuvMatrix = 0;
    bool isBt709 = (visH >= 720);
    if (SUCCEEDED(outType->GetUINT32(MF_MT_YUV_MATRIX, &yuvMatrix)))
    {
        if (yuvMatrix == MFVideoTransferMatrix_BT709) isBt709 = true;
        else if (yuvMatrix == MFVideoTransferMatrix_BT601) isBt709 = false;
    }

    UINT32 nomRange = 0;
    bool isFullRange = false;
    if (SUCCEEDED(outType->GetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, &nomRange)))
    {
        isFullRange = (nomRange == MFNominalRange_0_255);
    }

    int dstW = static_cast<int>((std::min)(visW, static_cast<UINT32>(state->maxWidth)));
    int dstH = (std::max)(2, static_cast<int>(std::lround(static_cast<double>(visH) * dstW / static_cast<double>(visW))));
    if ((dstW & 1) != 0 && dstW > 2) dstW &= ~1;
    if ((dstH & 1) != 0 && dstH > 2) dstH &= ~1;

    std::lock_guard<std::mutex> lock(state->stateMutex);
    state->frameW = fw;
    state->frameH = fh;
    state->cropX = cropX;
    state->cropY = cropY;
    state->visW = visW;
    state->visH = visH;
    state->defaultStride = stride;
    state->isNv12 = isNv12;
    state->isBt709 = isBt709;
    state->isFullRange = isFullRange;
    state->dstW = dstW;
    state->dstH = dstH;
    return true;
}

bool CanvasVideoPlayer::EnsureSwapChainAndTextures(const std::shared_ptr<PlayerState>& state)
{
    if (!state) return false;

    UINT32 fw = 0, fh = 0, cropX = 0, cropY = 0, visW = 0, visH = 0;
    bool isNv12 = true, isBt709 = false, isFullRange = false;
    int dstW = 0, dstH = 0;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        fw = state->frameW;
        fh = state->frameH;
        cropX = state->cropX;
        cropY = state->cropY;
        visW = state->visW;
        visH = state->visH;
        isNv12 = state->isNv12;
        isBt709 = state->isBt709;
        isFullRange = state->isFullRange;
        dstW = state->dstW;
        dstH = state->dstH;
    }

    if (fw == 0 || fh == 0 || dstW <= 0 || dstH <= 0) return false;

    std::lock_guard<std::mutex> lock(state->d3dMutex);
    if (state->stopped.load() || !state->d3dDevice || !state->d3dContext) return false;

    if (!state->swapChain)
    {
        ComPtr<IDXGIDevice> dxgiDevice;
        ComPtr<IDXGIAdapter> adapter;
        ComPtr<IDXGIFactory2> dxgiFactory;
        HRESULT hr = state->d3dDevice.As(&dxgiDevice);
        if (SUCCEEDED(hr) && dxgiDevice) hr = dxgiDevice->GetAdapter(&adapter);
        if (SUCCEEDED(hr) && adapter) hr = adapter->GetParent(IID_PPV_ARGS(&dxgiFactory));
        if (FAILED(hr) || !dxgiFactory)
        {
            state->SetLastError(FormatHr(L"Get IDXGIFactory2 failed", hr));
            return false;
        }

        DXGI_SWAP_CHAIN_DESC1 scDesc = {};
        scDesc.Width = static_cast<UINT>(dstW);
        scDesc.Height = static_cast<UINT>(dstH);
        scDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        scDesc.Stereo = FALSE;
        scDesc.SampleDesc.Count = 1;
        scDesc.SampleDesc.Quality = 0;
        scDesc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        scDesc.BufferCount = 2;
        scDesc.Scaling = DXGI_SCALING_STRETCH;
        scDesc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        scDesc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        scDesc.Flags = 0;

        hr = dxgiFactory->CreateSwapChainForComposition(state->d3dDevice.Get(), &scDesc, nullptr, &state->swapChain);
        if (FAILED(hr) || !state->swapChain)
        {
            state->SetLastError(FormatHr(L"CreateSwapChainForComposition failed", hr));
            return false;
        }
        state->swapW = dstW;
        state->swapH = dstH;
    }
    else if (state->swapW != dstW || state->swapH != dstH)
    {
        state->d3dContext->ClearState();
        state->d3dContext->Flush();
        HRESULT hr = state->swapChain->ResizeBuffers(2, static_cast<UINT>(dstW), static_cast<UINT>(dstH), DXGI_FORMAT_B8G8R8A8_UNORM, 0);
        if (FAILED(hr))
        {
            state->SetLastError(FormatHr(L"ResizeBuffers failed", hr));
            return false;
        }
        state->swapW = dstW;
        state->swapH = dstH;
    }

    if (state->texW != fw || state->texH != fh || state->texIsNv12 != isNv12)
    {
        state->srvY.Reset();
        state->texY.Reset();
        state->srvUV.Reset();
        state->texUV.Reset();
        state->srvBGRA.Reset();
        state->texBGRA.Reset();

        if (isNv12)
        {
            D3D11_TEXTURE2D_DESC yDesc = {};
            yDesc.Width = fw;
            yDesc.Height = fh;
            yDesc.MipLevels = 1;
            yDesc.ArraySize = 1;
            yDesc.Format = state->useR8R8 ? DXGI_FORMAT_R8_UNORM : DXGI_FORMAT_A8_UNORM;
            yDesc.SampleDesc.Count = 1;
            yDesc.Usage = D3D11_USAGE_DYNAMIC;
            yDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            yDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
            HRESULT hr = state->d3dDevice->CreateTexture2D(&yDesc, nullptr, &state->texY);
            if (SUCCEEDED(hr) && state->texY)
            {
                hr = state->d3dDevice->CreateShaderResourceView(state->texY.Get(), nullptr, &state->srvY);
            }
            if (FAILED(hr))
            {
                state->SetLastError(FormatHr(L"CreateTexture2D(Y) failed", hr));
                return false;
            }

            D3D11_TEXTURE2D_DESC uvDesc = {};
            uvDesc.Width = state->useR8R8 ? (std::max)(1u, fw / 2) : (std::max)(1u, (fw + 3) / 4);
            uvDesc.Height = (std::max)(1u, fh / 2);
            uvDesc.MipLevels = 1;
            uvDesc.ArraySize = 1;
            uvDesc.Format = state->useR8R8 ? DXGI_FORMAT_R8G8_UNORM : DXGI_FORMAT_R8G8B8A8_UNORM;
            uvDesc.SampleDesc.Count = 1;
            uvDesc.Usage = D3D11_USAGE_DYNAMIC;
            uvDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            uvDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
            hr = state->d3dDevice->CreateTexture2D(&uvDesc, nullptr, &state->texUV);
            if (SUCCEEDED(hr) && state->texUV)
            {
                hr = state->d3dDevice->CreateShaderResourceView(state->texUV.Get(), nullptr, &state->srvUV);
            }
            if (FAILED(hr))
            {
                state->SetLastError(FormatHr(L"CreateTexture2D(UV) failed", hr));
                return false;
            }
            state->texUseR8R8 = state->useR8R8;
        }
        else
        {
            D3D11_TEXTURE2D_DESC bgraDesc = {};
            bgraDesc.Width = fw;
            bgraDesc.Height = fh;
            bgraDesc.MipLevels = 1;
            bgraDesc.ArraySize = 1;
            bgraDesc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            bgraDesc.SampleDesc.Count = 1;
            bgraDesc.Usage = D3D11_USAGE_DYNAMIC;
            bgraDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            bgraDesc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
            HRESULT hr = state->d3dDevice->CreateTexture2D(&bgraDesc, nullptr, &state->texBGRA);
            if (SUCCEEDED(hr) && state->texBGRA)
            {
                hr = state->d3dDevice->CreateShaderResourceView(state->texBGRA.Get(), nullptr, &state->srvBGRA);
            }
            if (FAILED(hr))
            {
                state->SetLastError(FormatHr(L"CreateTexture2D(BGRA) failed", hr));
                return false;
            }
        }

        state->texW = fw;
        state->texH = fh;
        state->texIsNv12 = isNv12;
    }

    Float4Constants vsConst =
    {
        static_cast<float>(visW) / static_cast<float>(fw),
        static_cast<float>(visH) / static_cast<float>(fh),
        static_cast<float>(cropX) / static_cast<float>(fw),
        static_cast<float>(cropY) / static_cast<float>(fh)
    };
    state->d3dContext->UpdateSubresource(state->vsConstants.Get(), 0, nullptr, &vsConst, 0, 0);

    UINT32 uvTexelW = (fw + 3) / 4;
    Float4Constants psConst =
    {
        static_cast<float>(uvTexelW),
        isBt709 ? 1.0f : 0.0f,
        isFullRange ? 1.0f : 0.0f,
        0.0f
    };
    state->d3dContext->UpdateSubresource(state->psConstants.Get(), 0, nullptr, &psConst, 0, 0);

    return true;
}

bool CanvasVideoPlayer::EnsureVideoProcessor(const std::shared_ptr<PlayerState>& state)
{
    if (!state || !state->useVideoProcessor || !state->videoDevice || !state->videoContext) return false;

    UINT32 fw = 0, fh = 0;
    int dstW = 0, dstH = 0;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        fw = state->frameW;
        fh = state->frameH;
        dstW = state->dstW;
        dstH = state->dstH;
    }

    if (state->videoProc && state->videoEnum && state->vpInW == fw && state->vpInH == fh && state->vpOutW == dstW && state->vpOutH == dstH)
    {
        return true;
    }

    state->videoProc.Reset();
    state->videoEnum.Reset();

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputWidth = fw;
    desc.InputHeight = fh;
    desc.OutputWidth = static_cast<UINT>(dstW);
    desc.OutputHeight = static_cast<UINT>(dstH);
    desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    ComPtr<ID3D11VideoProcessorEnumerator> vpEnum;
    HRESULT hr = state->videoDevice->CreateVideoProcessorEnumerator(&desc, &vpEnum);
    if (FAILED(hr) || !vpEnum) return false;

    UINT inFlags = 0, outFlags = 0;
    if (FAILED(vpEnum->CheckVideoProcessorFormat(DXGI_FORMAT_NV12, &inFlags)) ||
        (inFlags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) == 0)
    {
        return false;
    }
    if (FAILED(vpEnum->CheckVideoProcessorFormat(DXGI_FORMAT_B8G8R8A8_UNORM, &outFlags)) ||
        (outFlags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) == 0)
    {
        return false;
    }

    ComPtr<ID3D11VideoProcessor> vp;
    hr = state->videoDevice->CreateVideoProcessor(vpEnum.Get(), 0, &vp);
    if (FAILED(hr) || !vp) return false;

    state->videoEnum = vpEnum;
    state->videoProc = vp;
    state->vpInW = fw;
    state->vpInH = fh;
    state->vpOutW = dstW;
    state->vpOutH = dstH;
    return true;
}

bool CanvasVideoPlayer::RenderViaVideoProcessor(
    const std::shared_ptr<PlayerState>& state,
    ID3D11Texture2D* srcTex,
    UINT subresource,
    ID3D11Texture2D* backBuffer)
{
    if (!state || srcTex == nullptr || backBuffer == nullptr) return false;
    if (!EnsureVideoProcessor(state)) return false;

    UINT32 cropX = 0, cropY = 0, visW = 0, visH = 0;
    int dstW = 0, dstH = 0;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        cropX = state->cropX;
        cropY = state->cropY;
        visW = state->visW;
        visH = state->visH;
        dstW = state->dstW;
        dstH = state->dstH;
    }

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC inDesc = {};
    inDesc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    inDesc.Texture2D.MipSlice = 0;
    inDesc.Texture2D.ArraySlice = subresource;
    ComPtr<ID3D11VideoProcessorInputView> inView;
    HRESULT hr = state->videoDevice->CreateVideoProcessorInputView(srcTex, state->videoEnum.Get(), &inDesc, &inView);
    if (FAILED(hr) || !inView) return false;

    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC outDesc = {};
    outDesc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    outDesc.Texture2D.MipSlice = 0;
    ComPtr<ID3D11VideoProcessorOutputView> outView;
    hr = state->videoDevice->CreateVideoProcessorOutputView(backBuffer, state->videoEnum.Get(), &outDesc, &outView);
    if (FAILED(hr) || !outView) return false;

    RECT srcRect = { static_cast<LONG>(cropX), static_cast<LONG>(cropY), static_cast<LONG>(cropX + visW), static_cast<LONG>(cropY + visH) };
    RECT dstRect = { 0, 0, dstW, dstH };

    state->videoContext->VideoProcessorSetStreamFrameFormat(state->videoProc.Get(), 0, D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
    state->videoContext->VideoProcessorSetStreamSourceRect(state->videoProc.Get(), 0, TRUE, &srcRect);
    state->videoContext->VideoProcessorSetStreamDestRect(state->videoProc.Get(), 0, TRUE, &dstRect);
    state->videoContext->VideoProcessorSetOutputTargetRect(state->videoProc.Get(), TRUE, &dstRect);

    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
    stream.Enable = TRUE;
    stream.pInputSurface = inView.Get();

    hr = state->videoContext->VideoProcessorBlt(state->videoProc.Get(), outView.Get(), 0, 1, &stream);
    return SUCCEEDED(hr);
}

bool CanvasVideoPlayer::RenderNv12CpuToBackBuffer(
    const std::shared_ptr<PlayerState>& state,
    const BYTE* srcScan0,
    LONG srcPitch,
    size_t bufferLen,
    ID3D11Texture2D* backBuffer)
{
    if (!state || srcScan0 == nullptr || backBuffer == nullptr || !state->texY || !state->texUV) return false;

    UINT32 fw = 0, fh = 0;
    int dstW = 0, dstH = 0;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        fw = state->frameW;
        fh = state->frameH;
        dstW = state->dstW;
        dstH = state->dstH;
    }

    size_t absPitch = static_cast<size_t>(srcPitch >= 0 ? srcPitch : -srcPitch);
    if (fw == 0 || fh < 2 || srcPitch <= 0 || absPitch < fw) return false;
    UINT32 uvH = fh / 2;
    if (bufferLen > 0 && bufferLen < absPitch * static_cast<size_t>(fh + uvH)) return false;

    D3D11_MAPPED_SUBRESOURCE mappedY = {};
    if (FAILED(state->d3dContext->Map(state->texY.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mappedY))) return false;
    if (srcPitch > 0 && static_cast<UINT>(srcPitch) == mappedY.RowPitch && mappedY.RowPitch == fw)
    {
        std::memcpy(mappedY.pData, srcScan0, static_cast<size_t>(fw) * static_cast<size_t>(fh));
    }
    else
    {
        size_t copyBytes = (std::min)(static_cast<size_t>(fw), static_cast<size_t>(mappedY.RowPitch));
        BYTE* dstBase = static_cast<BYTE*>(mappedY.pData);
        for (UINT32 y = 0; y < fh; ++y)
        {
            const BYTE* srcRow = srcScan0 + static_cast<ptrdiff_t>(y) * static_cast<ptrdiff_t>(srcPitch);
            std::memcpy(dstBase + static_cast<size_t>(y) * static_cast<size_t>(mappedY.RowPitch), srcRow, copyBytes);
        }
    }
    state->d3dContext->Unmap(state->texY.Get(), 0);

    const BYTE* uvScan0 = srcScan0 + static_cast<ptrdiff_t>(fh) * static_cast<ptrdiff_t>(srcPitch);
    D3D11_MAPPED_SUBRESOURCE mappedUV = {};
    if (FAILED(state->d3dContext->Map(state->texUV.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mappedUV))) return false;
    size_t uvRowValidBytes = (static_cast<size_t>(fw) / 2) * 2;
    if (srcPitch > 0 && static_cast<UINT>(srcPitch) == mappedUV.RowPitch && mappedUV.RowPitch == uvRowValidBytes)
    {
        std::memcpy(mappedUV.pData, uvScan0, uvRowValidBytes * static_cast<size_t>(uvH));
    }
    else
    {
        size_t copyBytes = (std::min)(uvRowValidBytes, static_cast<size_t>(mappedUV.RowPitch));
        BYTE* dstBase = static_cast<BYTE*>(mappedUV.pData);
        for (UINT32 y = 0; y < uvH; ++y)
        {
            const BYTE* srcRow = uvScan0 + static_cast<ptrdiff_t>(y) * static_cast<ptrdiff_t>(srcPitch);
            std::memcpy(dstBase + static_cast<size_t>(y) * static_cast<size_t>(mappedUV.RowPitch), srcRow, copyBytes);
        }
    }
    state->d3dContext->Unmap(state->texUV.Get(), 0);

    ComPtr<ID3D11RenderTargetView> rtv;
    if (FAILED(state->d3dDevice->CreateRenderTargetView(backBuffer, nullptr, &rtv)) || !rtv) return false;

    D3D11_VIEWPORT vp = { 0.0f, 0.0f, static_cast<float>(dstW), static_cast<float>(dstH), 0.0f, 1.0f };
    UINT stride = sizeof(QuadVertex), offset = 0;
    ID3D11Buffer* vb = state->vertexBuffer.Get();
    ID3D11Buffer* vsCb = state->vsConstants.Get();
    ID3D11Buffer* psCb = state->psConstants.Get();
    ID3D11ShaderResourceView* srvs[2] = { state->srvY.Get(), state->srvUV.Get() };
    ID3D11SamplerState* samps[2] = { state->sampLinear.Get(), state->sampPoint.Get() };
    ID3D11RenderTargetView* rtvs[1] = { rtv.Get() };

    state->d3dContext->RSSetViewports(1, &vp);
    state->d3dContext->RSSetState(state->rastNoCull.Get());
    state->d3dContext->OMSetRenderTargets(1, rtvs, nullptr);
    state->d3dContext->IASetInputLayout(state->inputLayout.Get());
    state->d3dContext->IASetVertexBuffers(0, 1, &vb, &stride, &offset);
    state->d3dContext->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
    state->d3dContext->VSSetShader(state->vs.Get(), nullptr, 0);
    state->d3dContext->VSSetConstantBuffers(0, 1, &vsCb);
    state->d3dContext->PSSetShader(state->texUseR8R8 ? state->psR8R8.Get() : state->psA8BGRA.Get(), nullptr, 0);
    state->d3dContext->PSSetConstantBuffers(0, 1, &psCb);
    state->d3dContext->PSSetSamplers(0, 2, samps);
    state->d3dContext->PSSetShaderResources(0, 2, srvs);
    state->d3dContext->Draw(4, 0);

    ID3D11ShaderResourceView* nullSrvs[2] = { nullptr, nullptr };
    ID3D11RenderTargetView* nullRtv[1] = { nullptr };
    state->d3dContext->PSSetShaderResources(0, 2, nullSrvs);
    state->d3dContext->OMSetRenderTargets(1, nullRtv, nullptr);
    return true;
}

bool CanvasVideoPlayer::RenderBgraCpuToBackBuffer(
    const std::shared_ptr<PlayerState>& state,
    const BYTE* srcScan0,
    LONG srcPitch,
    ID3D11Texture2D* backBuffer)
{
    if (!state || srcScan0 == nullptr || backBuffer == nullptr || !state->texBGRA) return false;

    UINT32 fw = 0, fh = 0;
    int dstW = 0, dstH = 0;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        fw = state->frameW;
        fh = state->frameH;
        dstW = state->dstW;
        dstH = state->dstH;
    }

    size_t absPitch = static_cast<size_t>(srcPitch >= 0 ? srcPitch : -srcPitch);
    if (fw == 0 || fh == 0 || absPitch < static_cast<size_t>(fw) * 4) return false;

    D3D11_MAPPED_SUBRESOURCE mapped = {};
    if (FAILED(state->d3dContext->Map(state->texBGRA.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &mapped))) return false;
    size_t rowBytes = static_cast<size_t>(fw) * 4;
    if (srcPitch > 0 && static_cast<UINT>(srcPitch) == mapped.RowPitch && mapped.RowPitch == rowBytes)
    {
        std::memcpy(mapped.pData, srcScan0, rowBytes * static_cast<size_t>(fh));
    }
    else
    {
        size_t copyBytes = (std::min)(rowBytes, static_cast<size_t>(mapped.RowPitch));
        BYTE* dstBase = static_cast<BYTE*>(mapped.pData);
        for (UINT32 y = 0; y < fh; ++y)
        {
            const BYTE* srcRow = srcScan0 + static_cast<ptrdiff_t>(y) * static_cast<ptrdiff_t>(srcPitch);
            std::memcpy(dstBase + static_cast<size_t>(y) * static_cast<size_t>(mapped.RowPitch), srcRow, copyBytes);
        }
    }
    state->d3dContext->Unmap(state->texBGRA.Get(), 0);

    ComPtr<ID3D11RenderTargetView> rtv;
    if (FAILED(state->d3dDevice->CreateRenderTargetView(backBuffer, nullptr, &rtv)) || !rtv) return false;

    D3D11_VIEWPORT vp = { 0.0f, 0.0f, static_cast<float>(dstW), static_cast<float>(dstH), 0.0f, 1.0f };
    UINT stride = sizeof(QuadVertex), offset = 0;
    ID3D11Buffer* vb = state->vertexBuffer.Get();
    ID3D11Buffer* vsCb = state->vsConstants.Get();
    ID3D11ShaderResourceView* srvs[1] = { state->srvBGRA.Get() };
    ID3D11SamplerState* samps[1] = { state->sampLinear.Get() };
    ID3D11RenderTargetView* rtvs[1] = { rtv.Get() };

    state->d3dContext->RSSetViewports(1, &vp);
    state->d3dContext->RSSetState(state->rastNoCull.Get());
    state->d3dContext->OMSetRenderTargets(1, rtvs, nullptr);
    state->d3dContext->IASetInputLayout(state->inputLayout.Get());
    state->d3dContext->IASetVertexBuffers(0, 1, &vb, &stride, &offset);
    state->d3dContext->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
    state->d3dContext->VSSetShader(state->vs.Get(), nullptr, 0);
    state->d3dContext->VSSetConstantBuffers(0, 1, &vsCb);
    state->d3dContext->PSSetShader(state->psBGRA.Get(), nullptr, 0);
    state->d3dContext->PSSetSamplers(0, 1, samps);
    state->d3dContext->PSSetShaderResources(0, 1, srvs);
    state->d3dContext->Draw(4, 0);

    ID3D11ShaderResourceView* nullSrvs[1] = { nullptr };
    ID3D11RenderTargetView* nullRtv[1] = { nullptr };
    state->d3dContext->PSSetShaderResources(0, 1, nullSrvs);
    state->d3dContext->OMSetRenderTargets(1, nullRtv, nullptr);
    return true;
}

bool CanvasVideoPlayer::RenderSample(const std::shared_ptr<PlayerState>& state, IMFSample* sample)
{
    if (!state || sample == nullptr || state->stopped.load()) return false;

    ComPtr<IMFMediaBuffer> buf;
    HRESULT hr = sample->GetBufferByIndex(0, &buf);
    if (FAILED(hr) || !buf)
    {
        hr = sample->ConvertToContiguousBuffer(&buf);
        if (FAILED(hr) || !buf) return false;
    }

    UINT32 fw = 0, fh = 0;
    INT32 defaultStride = 0;
    bool isNv12 = true;
    {
        std::lock_guard<std::mutex> lock(state->stateMutex);
        fw = state->frameW;
        fh = state->frameH;
        defaultStride = state->defaultStride;
        isNv12 = state->isNv12;
    }

    std::lock_guard<std::mutex> lock(state->d3dMutex);
    if (state->stopped.load() || !state->swapChain || !state->d3dDevice || !state->d3dContext) return false;

    ComPtr<ID3D11Texture2D> backBuffer;
    if (FAILED(state->swapChain->GetBuffer(0, IID_PPV_ARGS(&backBuffer))) || !backBuffer) return false;

    if (isNv12 && state->useVideoProcessor)
    {
        ComPtr<IMFDXGIBuffer> dxgiBuf;
        if (SUCCEEDED(buf.As(&dxgiBuf)) && dxgiBuf)
        {
            ComPtr<ID3D11Texture2D> srcTex;
            UINT subres = 0;
            if (SUCCEEDED(dxgiBuf->GetResource(IID_PPV_ARGS(&srcTex))) && srcTex)
            {
                dxgiBuf->GetSubresourceIndex(&subres);
                if (RenderViaVideoProcessor(state, srcTex.Get(), subres, backBuffer.Get()))
                {
                    return true;
                }
            }
        }
    }

    BYTE* srcScan0 = nullptr;
    LONG srcPitch = 0;
    size_t bufferLen = 0;
    bool locked2D = false;
    bool locked1D = false;

    ComPtr<IMF2DBuffer> buf2D;
    if (SUCCEEDED(buf.As(&buf2D)) && buf2D)
    {
        if (SUCCEEDED(buf2D->Lock2D(&srcScan0, &srcPitch)))
        {
            locked2D = true;
        }
    }

    if (!locked2D)
    {
        BYTE* rawData = nullptr;
        DWORD maxLen = 0, curLen = 0;
        if (FAILED(buf->Lock(&rawData, &maxLen, &curLen)) || rawData == nullptr)
        {
            return false;
        }
        locked1D = true;
        bufferLen = static_cast<size_t>(curLen);
        srcPitch = defaultStride != 0 ? defaultStride : (isNv12 ? static_cast<LONG>(fw) : static_cast<LONG>(fw * 4));
        size_t absPitch = static_cast<size_t>(srcPitch >= 0 ? srcPitch : -srcPitch);
        if (fh == 0 || curLen < absPitch * static_cast<size_t>(fh))
        {
            buf->Unlock();
            return false;
        }
        srcScan0 = srcPitch >= 0
            ? rawData
            : (rawData + static_cast<size_t>(fh - 1) * absPitch);
    }

    bool rendered = isNv12
        ? RenderNv12CpuToBackBuffer(state, srcScan0, srcPitch, bufferLen, backBuffer.Get())
        : RenderBgraCpuToBackBuffer(state, srcScan0, srcPitch, backBuffer.Get());

    if (locked2D) buf2D->Unlock2D();
    if (locked1D) buf->Unlock();
    return rendered;
}

void CanvasVideoPlayer::AttachSwapChainAndNotifyFirstFrame(const std::shared_ptr<PlayerState>& state)
{
    if (!state || state->stopped.load() || _dispatcher == nullptr || _targetPanel == nullptr) return;

    ComPtr<IDXGISwapChain1> sc;
    {
        std::lock_guard<std::mutex> lock(state->d3dMutex);
        sc = state->swapChain;
    }
    if (!sc) return;

    CanvasVideoPlayer^ self = this;
    _dispatcher->RunAsync(CoreDispatcherPriority::Normal, ref new DispatchedHandler([self, state, sc]()
    {
        if (state->stopped.load() || self->_targetPanel == nullptr) return;
        try
        {
            ComPtr<ISwapChainPanelNative> panelNative;
            IUnknown* unk = reinterpret_cast<IUnknown*>(self->_targetPanel);
            if (unk != nullptr && SUCCEEDED(unk->QueryInterface(IID_PPV_ARGS(&panelNative))) && panelNative)
            {
                panelNative->SetSwapChain(sc.Get());
            }
        }
        catch (...) { }

        if (!self->_firstFrameFired)
        {
            self->_firstFrameFired = true;
            self->FirstFrameRendered(self);
        }
    }));
}

void CanvasVideoPlayer::NotifyFailureOnUI(const std::shared_ptr<PlayerState>& state, String^ error)
{
    if (!state) return;
    state->SetLastError(error);
    if (state->stopped.load() || _dispatcher == nullptr) return;
    CanvasVideoPlayer^ self = this;
    _dispatcher->RunAsync(CoreDispatcherPriority::Normal, ref new DispatchedHandler([self, state, error]()
    {
        if (!state->stopped.load())
        {
            self->PlaybackFailed(self, error);
        }
    }));
}

void CanvasVideoPlayer::DecodeLoop(
    CanvasVideoPlayer^ self,
    const std::shared_ptr<PlayerState>& state,
    ComPtr<IMFSourceReader> reader)
{
    bool hasTimingBase = false;
    LONGLONG firstPts = 0;
    std::chrono::steady_clock::time_point startWall;
    int framesSinceSeek = 1; // frame 0 was already decoded and presented in OpenAsync

    while (!state->stopped.load())
    {
        if (!state->playing.load())
        {
            hasTimingBase = false;
            if (state->wakeEvent != nullptr)
            {
                WaitForSingleObjectEx(state->wakeEvent, INFINITE, FALSE);
            }
            continue;
        }

        DWORD streamIdx = 0;
        DWORD flags = 0;
        LONGLONG pts = 0;
        ComPtr<IMFSample> sample;
        HRESULT hr = reader->ReadSample(
            static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM),
            0,
            &streamIdx,
            &flags,
            &pts,
            &sample);

        if (FAILED(hr))
        {
            if (self != nullptr) self->NotifyFailureOnUI(state, FormatHr(L"ReadSample failed", hr));
            break;
        }

        if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)
        {
            UpdateMediaFormat(state, reader.Get());
            EnsureSwapChainAndTextures(state);
        }

        if (flags & MF_SOURCE_READERF_ENDOFSTREAM)
        {
            if (framesSinceSeek == 0)
            {
                if (self != nullptr) self->NotifyFailureOnUI(state, L"Stream ended with zero frames");
                break;
            }
            framesSinceSeek = 0;
            hasTimingBase = false;

            PROPVARIANT var;
            PropVariantInit(&var);
            var.vt = VT_I8;
            var.hVal.QuadPart = 0;
            HRESULT seekHr = reader->SetCurrentPosition(GUID_NULL, var);
            PropVariantClear(&var);
            if (FAILED(seekHr))
            {
                if (self != nullptr) self->NotifyFailureOnUI(state, FormatHr(L"Loop seek failed", seekHr));
                break;
            }
            continue;
        }

        if (sample)
        {
            framesSinceSeek++;

            bool rendered = RenderSample(state, sample.Get());
            sample.Reset();

            if (!hasTimingBase)
            {
                hasTimingBase = true;
                firstPts = pts;
                startWall = std::chrono::steady_clock::now();
            }
            else
            {
                long long targetMs = (pts - firstPts) / 10000LL;
                long long elapsedMs = std::chrono::duration_cast<std::chrono::milliseconds>(
                    std::chrono::steady_clock::now() - startWall).count();
                long long waitMs = targetMs - elapsedMs;
                if (waitMs > 1 && state->wakeEvent != nullptr)
                {
                    DWORD sleepMs = static_cast<DWORD>((std::min)(waitMs, 5000LL));
                    WaitForSingleObjectEx(state->wakeEvent, sleepMs, FALSE);
                    if (state->stopped.load()) break;
                    if (!state->playing.load())
                    {
                        hasTimingBase = false;
                        continue;
                    }
                }
            }

            if (rendered && !state->stopped.load())
            {
                HRESULT presentHr = S_OK;
                {
                    std::lock_guard<std::mutex> lock(state->d3dMutex);
                    if (state->swapChain && !state->stopped.load())
                    {
                        presentHr = state->swapChain->Present(0, 0);
                    }
                }
                if (presentHr == DXGI_ERROR_DEVICE_REMOVED || presentHr == DXGI_ERROR_DEVICE_RESET)
                {
                    if (self != nullptr) self->NotifyFailureOnUI(state, FormatHr(L"DXGI device lost", presentHr));
                    break;
                }
            }
        }
    }

    reader.Reset();
    state->ReleaseD3D();
    if (state->doneEvent != nullptr)
    {
        SetEvent(state->doneEvent);
    }
}
