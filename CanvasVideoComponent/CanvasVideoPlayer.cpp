#include "CanvasVideoPlayer.h"

#include <mferror.h>
#include <robuffer.h>
#include <ppltasks.h>
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>

using namespace CanvasVideoComponent;
using namespace Microsoft::WRL;
using namespace Platform;
using namespace Windows::Foundation;
using namespace Windows::Storage::Streams;
using namespace Windows::System::Threading;
using namespace Windows::UI::Core;
using namespace Windows::UI::Xaml::Controls;
using namespace Windows::UI::Xaml::Media::Imaging;

namespace
{
    String^ FormatHr(const wchar_t* prefix, HRESULT hr)
    {
        wchar_t buf[160];
        swprintf_s(buf, L"%s (0x%08X)", prefix, static_cast<unsigned int>(hr));
        return ref new String(buf);
    }
}

struct CanvasVideoPlayer::PlayerState
{
    HANDLE wakeEvent;
    HANDLE doneEvent;
    std::atomic<bool> stopped;
    std::atomic<bool> playing;
    std::atomic<bool> uiFramePending;
    bool mfStarted;

    int maxWidth;
    UINT32 frameW;
    UINT32 frameH;
    UINT32 cropX;
    UINT32 cropY;
    UINT32 visW;
    UINT32 visH;
    INT32 defaultStride;

    std::mutex stagingMutex;
    int dstW;
    int dstH;
    std::vector<uint8_t> staging;
    std::vector<UINT32> srcX;
    std::vector<UINT32> srcY;

    std::mutex errorMutex;
    Platform::String^ lastError;

    PlayerState()
        : wakeEvent(nullptr)
        , doneEvent(nullptr)
        , stopped(false)
        , playing(false)
        , uiFramePending(false)
        , mfStarted(false)
        , maxWidth(360)
        , frameW(0)
        , frameH(0)
        , cropX(0)
        , cropY(0)
        , visW(0)
        , visH(0)
        , defaultStride(0)
        , dstW(0)
        , dstH(0)
    {
        HRESULT hr = MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET);
        mfStarted = SUCCEEDED(hr);
        wakeEvent = CreateEventEx(nullptr, nullptr, 0, EVENT_ALL_ACCESS);
        doneEvent = CreateEventEx(nullptr, nullptr, CREATE_EVENT_MANUAL_RESET | CREATE_EVENT_INITIAL_SET, EVENT_ALL_ACCESS);
    }

    ~PlayerState()
    {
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
    std::lock_guard<std::mutex> lock(state->stagingMutex);
    return static_cast<int>(state->visW);
}

int CanvasVideoPlayer::VideoHeight::get()
{
    auto state = _state;
    if (!state) return 0;
    std::lock_guard<std::mutex> lock(state->stagingMutex);
    return static_cast<int>(state->visH);
}

String^ CanvasVideoPlayer::LastError::get()
{
    auto state = _state;
    return state ? state->GetLastError() : nullptr;
}

IAsyncOperation<bool>^ CanvasVideoPlayer::OpenAsync(String^ filePath, int maxWidth, Image^ targetImage)
{
    auto state = _state;
    if (filePath == nullptr || filePath->IsEmpty() || targetImage == nullptr)
    {
        if (state) state->SetLastError(L"Invalid arguments");
        return concurrency::create_async([]() { return false; });
    }
    if (!state || !state->mfStarted)
    {
        if (state) state->SetLastError(L"MFStartup failed");
        return concurrency::create_async([]() { return false; });
    }

    _dispatcher = targetImage->Dispatcher;
    _targetImage = targetImage;
    _firstFrameFired = false;

    state->maxWidth = (std::max)(120, (std::min)(480, maxWidth));
    state->stopped.store(false);
    state->playing.store(false);
    state->uiFramePending.store(false);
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

        ComPtr<IMFAttributes> attrs;
        HRESULT hr = MFCreateAttributes(&attrs, 1);
        if (FAILED(hr))
        {
            state->SetLastError(FormatHr(L"MFCreateAttributes failed", hr));
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        hr = attrs->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
        if (FAILED(hr))
        {
            state->SetLastError(FormatHr(L"SetUINT32(VIDEO_PROCESSING) failed", hr));
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        ComPtr<IMFSourceReader> reader;
        hr = MFCreateSourceReaderFromURL(path.c_str(), attrs.Get(), &reader);
        if (FAILED(hr) || !reader)
        {
            state->SetLastError(FormatHr(L"MFCreateSourceReaderFromURL failed", hr));
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        // Explicitly disable all streams (including audio) and select only the first video stream.
        reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE);
        hr = reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), TRUE);
        if (FAILED(hr))
        {
            state->SetLastError(FormatHr(L"SetStreamSelection(VIDEO) failed", hr));
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        ComPtr<IMFMediaType> targetType;
        hr = MFCreateMediaType(&targetType);
        if (SUCCEEDED(hr))
        {
            hr = targetType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
        }
        if (SUCCEEDED(hr))
        {
            hr = targetType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
        }
        if (SUCCEEDED(hr))
        {
            hr = reader->SetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), nullptr, targetType.Get());
        }
        if (FAILED(hr))
        {
            state->SetLastError(FormatHr(L"SetCurrentMediaType(RGB32) failed", hr));
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        if (!UpdateMediaFormat(state, reader.Get()))
        {
            state->SetLastError(L"Failed to query negotiated video media type");
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        // Decode the very first sample eagerly so we verify decodability and have frame 0 ready immediately.
        bool gotFirst = false;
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
                if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
                return false;
            }
            if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED)
            {
                UpdateMediaFormat(state, reader.Get());
            }
            if (flags & MF_SOURCE_READERF_ENDOFSTREAM)
            {
                break;
            }
            if (sample)
            {
                gotFirst = ProcessSample(state, sample.Get());
            }
        }

        if (!gotFirst || state->stopped.load())
        {
            if (!state->stopped.load() && state->GetLastError() == nullptr)
            {
                state->SetLastError(L"No decodable video frames");
            }
            if (state->doneEvent != nullptr) SetEvent(state->doneEvent);
            return false;
        }

        self->DispatchFrameToUI(state);

        ThreadPool::RunAsync(ref new WorkItemHandler([self, state, reader](IAsyncAction^)
        {
            DecodeLoop(self, state, reader);
        }));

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
            WaitForSingleObjectEx(state->doneEvent, 300, FALSE);
        }
    }

    Image^ img = _targetImage;
    CoreDispatcher^ disp = _dispatcher;
    _targetImage = nullptr;
    _bitmap = nullptr;
    if (img != nullptr)
    {
        if (disp != nullptr && !disp->HasThreadAccess)
        {
            disp->RunAsync(CoreDispatcherPriority::Normal, ref new DispatchedHandler([img]()
            {
                try { img->Source = nullptr; } catch (...) { }
            }));
        }
        else
        {
            try { img->Source = nullptr; } catch (...) { }
        }
    }
}

bool CanvasVideoPlayer::UpdateMediaFormat(const std::shared_ptr<PlayerState>& state, IMFSourceReader* reader)
{
    if (!state || reader == nullptr) return false;
    ComPtr<IMFMediaType> outType;
    HRESULT hr = reader->GetCurrentMediaType(static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM), &outType);
    if (FAILED(hr) || !outType) return false;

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
        stride = static_cast<INT32>(fw * 4);
    }

    int dstW = static_cast<int>((std::min)(visW, static_cast<UINT32>(state->maxWidth)));
    int dstH = (std::max)(1, static_cast<int>(std::lround(static_cast<double>(visH) * dstW / static_cast<double>(visW))));

    std::lock_guard<std::mutex> lock(state->stagingMutex);
    state->frameW = fw;
    state->frameH = fh;
    state->cropX = cropX;
    state->cropY = cropY;
    state->visW = visW;
    state->visH = visH;
    state->defaultStride = stride;
    state->dstW = dstW;
    state->dstH = dstH;
    state->staging.resize(static_cast<size_t>(dstW) * static_cast<size_t>(dstH) * 4);
    state->srcX.resize(dstW);
    state->srcY.resize(dstH);
    for (int x = 0; x < dstW; ++x)
    {
        state->srcX[x] = cropX + static_cast<UINT32>((static_cast<uint64_t>(x) * visW) / dstW);
    }
    for (int y = 0; y < dstH; ++y)
    {
        state->srcY[y] = cropY + static_cast<UINT32>((static_cast<uint64_t>(y) * visH) / dstH);
    }
    return true;
}

bool CanvasVideoPlayer::ProcessSample(const std::shared_ptr<PlayerState>& state, IMFSample* sample)
{
    if (!state || sample == nullptr) return false;

    ComPtr<IMFMediaBuffer> buf;
    HRESULT hr = sample->GetBufferByIndex(0, &buf);
    if (FAILED(hr) || !buf)
    {
        hr = sample->ConvertToContiguousBuffer(&buf);
        if (FAILED(hr) || !buf) return false;
    }

    UINT32 frameW = 0, frameH = 0, cropX = 0, visW = 0;
    INT32 defaultStride = 0;
    {
        std::lock_guard<std::mutex> lock(state->stagingMutex);
        frameW = state->frameW;
        frameH = state->frameH;
        cropX = state->cropX;
        visW = state->visW;
        defaultStride = state->defaultStride;
    }

    BYTE* srcScan0 = nullptr;
    LONG srcPitch = 0;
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
        srcPitch = defaultStride != 0 ? defaultStride : static_cast<LONG>(frameW * 4);
        size_t absPitch = static_cast<size_t>(srcPitch >= 0 ? srcPitch : -srcPitch);
        if (frameH == 0 || curLen < absPitch * static_cast<size_t>(frameH))
        {
            buf->Unlock();
            return false;
        }
        srcScan0 = srcPitch >= 0
            ? rawData
            : (rawData + static_cast<size_t>(frameH - 1) * absPitch);
    }

    size_t absPitch = static_cast<size_t>(srcPitch >= 0 ? srcPitch : -srcPitch);
    if (srcScan0 == nullptr || absPitch < static_cast<size_t>(cropX + visW) * 4)
    {
        if (locked2D) buf2D->Unlock2D();
        if (locked1D) buf->Unlock();
        return false;
    }

    {
        std::lock_guard<std::mutex> lock(state->stagingMutex);
        int dstW = state->dstW;
        int dstH = state->dstH;
        if (dstW > 0 && dstH > 0 && state->staging.size() >= static_cast<size_t>(dstW) * static_cast<size_t>(dstH) * 4)
        {
            uint32_t* dstPixels = reinterpret_cast<uint32_t*>(state->staging.data());
            for (int y = 0; y < dstH; ++y)
            {
                const BYTE* row = srcScan0 + static_cast<ptrdiff_t>(state->srcY[y]) * static_cast<ptrdiff_t>(srcPitch);
                uint32_t* dstRow = dstPixels + static_cast<size_t>(y) * static_cast<size_t>(dstW);
                for (int x = 0; x < dstW; ++x)
                {
                    uint32_t px = *reinterpret_cast<const uint32_t*>(row + static_cast<size_t>(state->srcX[x]) * 4);
                    dstRow[x] = px | 0xFF000000u;
                }
            }
        }
    }

    if (locked2D) buf2D->Unlock2D();
    if (locked1D) buf->Unlock();
    return true;
}

void CanvasVideoPlayer::DispatchFrameToUI(const std::shared_ptr<PlayerState>& state)
{
    if (!state || state->stopped.load() || _dispatcher == nullptr) return;
    if (state->uiFramePending.exchange(true)) return;

    CanvasVideoPlayer^ self = this;
    _dispatcher->RunAsync(CoreDispatcherPriority::Normal, ref new DispatchedHandler([self, state]()
    {
        state->uiFramePending.store(false);
        if (state->stopped.load() || self->_targetImage == nullptr) return;

        {
            std::lock_guard<std::mutex> lock(state->stagingMutex);
            int w = state->dstW;
            int h = state->dstH;
            if (w <= 0 || h <= 0 || state->staging.size() < static_cast<size_t>(w) * static_cast<size_t>(h) * 4)
            {
                return;
            }
            if (self->_bitmap == nullptr || self->_bitmap->PixelWidth != w || self->_bitmap->PixelHeight != h)
            {
                self->_bitmap = ref new WriteableBitmap(w, h);
                self->_targetImage->Source = self->_bitmap;
            }

            IBuffer^ pixelBuf = self->_bitmap->PixelBuffer;
            if (pixelBuf != nullptr)
            {
                ComPtr<IBufferByteAccess> byteAccess;
                IUnknown* unk = reinterpret_cast<IUnknown*>(pixelBuf);
                if (SUCCEEDED(unk->QueryInterface(IID_PPV_ARGS(&byteAccess))))
                {
                    byte* dst = nullptr;
                    if (SUCCEEDED(byteAccess->Buffer(&dst)) && dst != nullptr)
                    {
                        std::memcpy(dst, state->staging.data(), static_cast<size_t>(w) * static_cast<size_t>(h) * 4);
                    }
                }
            }
        }

        if (self->_bitmap != nullptr)
        {
            self->_bitmap->Invalidate();
            if (self->_targetImage->Source != self->_bitmap)
            {
                self->_targetImage->Source = self->_bitmap;
            }
        }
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
    int framesSinceSeek = 1; // frame 0 was already decoded in OpenAsync

    while (!state->stopped.load())
    {
        if (!state->playing.load())
        {
            hasTimingBase = false;
            if (state->wakeEvent != nullptr)
            {
                WaitForSingleObjectEx(state->wakeEvent, 500, FALSE);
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

            if (ProcessSample(state, sample.Get()) && self != nullptr)
            {
                self->DispatchFrameToUI(state);
            }
        }
    }

    reader.Reset();
    if (state->doneEvent != nullptr)
    {
        SetEvent(state->doneEvent);
    }
}
