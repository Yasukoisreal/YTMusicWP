#pragma once

#include <wrl.h>
#include <d3d11_1.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <atomic>
#include <memory>

namespace CanvasVideoComponent
{
    ref class CanvasVideoPlayer;

    [Windows::Foundation::Metadata::WebHostHidden]
    public delegate void CanvasFirstFrameHandler(CanvasVideoPlayer^ sender);

    [Windows::Foundation::Metadata::WebHostHidden]
    public delegate void CanvasPlaybackFailedHandler(CanvasVideoPlayer^ sender, Platform::String^ error);

    /// <summary>
    /// Video-only looping MP4 player built on Media Foundation IMFSourceReader + Direct3D 11 SwapChainPanel.
    /// Deselects all audio streams and creates no audio session/renderer, so it plays
    /// concurrently with BackgroundMediaPlayer on Windows Phone 8.1 without preemption.
    /// Renders directly to DXGI SwapChain on GPU (NV12 -> BGRA), eliminating per-frame WriteableBitmap uploads.
    /// </summary>
    [Windows::Foundation::Metadata::WebHostHidden]
    public ref class CanvasVideoPlayer sealed
    {
    public:
        CanvasVideoPlayer();
        virtual ~CanvasVideoPlayer();

        Windows::Foundation::IAsyncOperation<bool>^ OpenAsync(
            Platform::String^ filePath,
            int maxWidth,
            Windows::UI::Xaml::Controls::SwapChainPanel^ targetPanel);

        void Play();
        void Pause();
        void Stop();

        property int VideoWidth { int get(); }
        property int VideoHeight { int get(); }
        property int SwapWidth { int get(); }
        property int SwapHeight { int get(); }
        property Platform::String^ LastError { Platform::String^ get(); }

        event CanvasFirstFrameHandler^ FirstFrameRendered;
        event CanvasPlaybackFailedHandler^ PlaybackFailed;

    private:
        struct PlayerState;

        static void DecodeLoop(
            CanvasVideoPlayer^ self,
            const std::shared_ptr<PlayerState>& state,
            Microsoft::WRL::ComPtr<IMFSourceReader> reader);
        static bool InitD3DResources(const std::shared_ptr<PlayerState>& state);
        static bool UpdateMediaFormat(const std::shared_ptr<PlayerState>& state, IMFSourceReader* reader);
        static bool EnsureSwapChainAndTextures(const std::shared_ptr<PlayerState>& state);
        static bool EnsureVideoProcessor(const std::shared_ptr<PlayerState>& state);
        static bool RenderSample(const std::shared_ptr<PlayerState>& state, IMFSample* sample);
        static bool RenderViaVideoProcessor(
            const std::shared_ptr<PlayerState>& state,
            ID3D11Texture2D* srcTex,
            UINT subresource,
            ID3D11Texture2D* backBuffer);
        static bool RenderNv12CpuToBackBuffer(
            const std::shared_ptr<PlayerState>& state,
            const BYTE* srcScan0,
            LONG srcPitch,
            size_t bufferLen,
            ID3D11Texture2D* backBuffer);
        static bool RenderBgraCpuToBackBuffer(
            const std::shared_ptr<PlayerState>& state,
            const BYTE* srcScan0,
            LONG srcPitch,
            ID3D11Texture2D* backBuffer);
        void AttachSwapChainAndNotifyFirstFrame(const std::shared_ptr<PlayerState>& state);
        void NotifyFailureOnUI(const std::shared_ptr<PlayerState>& state, Platform::String^ error);

        Windows::UI::Core::CoreDispatcher^ _dispatcher;
        Windows::UI::Xaml::Controls::SwapChainPanel^ _targetPanel;
        bool _firstFrameFired;

        std::shared_ptr<PlayerState> _state;
    };
}
