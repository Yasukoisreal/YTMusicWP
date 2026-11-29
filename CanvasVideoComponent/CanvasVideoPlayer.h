#pragma once

#include <wrl.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <atomic>
#include <memory>
#include <mutex>
#include <vector>

namespace CanvasVideoComponent
{
    ref class CanvasVideoPlayer;

    [Windows::Foundation::Metadata::WebHostHidden]
    public delegate void CanvasFirstFrameHandler(CanvasVideoPlayer^ sender);

    [Windows::Foundation::Metadata::WebHostHidden]
    public delegate void CanvasPlaybackFailedHandler(CanvasVideoPlayer^ sender, Platform::String^ error);

    /// <summary>
    /// Video-only looping MP4 player built on Media Foundation IMFSourceReader.
    /// Deselects all audio streams and creates no audio session/renderer, so it plays
    /// concurrently with BackgroundMediaPlayer on Windows Phone 8.1 without preemption.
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
            Windows::UI::Xaml::Controls::Image^ targetImage);

        void Play();
        void Pause();
        void Stop();

        property int VideoWidth { int get(); }
        property int VideoHeight { int get(); }
        property Platform::String^ LastError { Platform::String^ get(); }

        event CanvasFirstFrameHandler^ FirstFrameRendered;
        event CanvasPlaybackFailedHandler^ PlaybackFailed;

    private:
        struct PlayerState;

        static void DecodeLoop(
            CanvasVideoPlayer^ self,
            const std::shared_ptr<PlayerState>& state,
            Microsoft::WRL::ComPtr<IMFSourceReader> reader);
        static bool UpdateMediaFormat(const std::shared_ptr<PlayerState>& state, IMFSourceReader* reader);
        static bool ProcessSample(const std::shared_ptr<PlayerState>& state, IMFSample* sample);
        void DispatchFrameToUI(const std::shared_ptr<PlayerState>& state);
        void NotifyFailureOnUI(const std::shared_ptr<PlayerState>& state, Platform::String^ error);

        Windows::UI::Core::CoreDispatcher^ _dispatcher;
        Windows::UI::Xaml::Controls::Image^ _targetImage;
        Windows::UI::Xaml::Media::Imaging::WriteableBitmap^ _bitmap;
        bool _firstFrameFired;

        std::shared_ptr<PlayerState> _state;
    };
}
