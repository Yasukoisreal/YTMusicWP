using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace AudioPlayerTask
{
    /// <summary>
    /// Manages continuous, gapless YouTube Live audio playback using WinRT MediaStreamSource (MSS).
    /// Demuxes fragmented MP4 (fMP4) chunks in-memory, wraps AAC frames with ADTS headers,
    /// and streams them directly into BackgroundMediaPlayer without any pipeline teardowns or file swapping.
    /// </summary>
    internal sealed class LiveMediaStreamSource : IDisposable
    {
        public delegate Task<byte[]> DownloadSegmentDelegate(string baseUrl, long seq, CancellationToken ct);
        public delegate Task<string> RefreshBaseUrlDelegate(string vidId, CancellationToken ct);
        public delegate long GetCachedHeadSeqDelegate();
        public delegate Task<long> GetFreshHeadSeqDelegate(CancellationToken ct);
        public delegate bool CheckBaseUrlValidDelegate();

        private static readonly byte[] BOX_TRUN = new byte[] { (byte)'t', (byte)'r', (byte)'u', (byte)'n' };
        private static readonly byte[] BOX_MDAT = new byte[] { (byte)'m', (byte)'d', (byte)'a', (byte)'t' };

        private MediaStreamSource _mss;
        private readonly object _queueLock = new object();
        private struct QueuedFrame
        {
            public byte[] Data;
            public long Ticks;
        }
        private readonly Queue<QueuedFrame> _sampleQueue = new Queue<QueuedFrame>();
        private static readonly TimeSpan FrameDuration = TimeSpan.FromTicks(232199); // 1024 samples at 44100Hz (~23.22ms)
        private struct PendingRequest
        {
            public MediaStreamSourceSampleRequest Request;
            public MediaStreamSourceSampleRequestDeferral Deferral;
        }

        private readonly List<PendingRequest> _pendingRequests = new List<PendingRequest>();

        private long _sampleIndex = 0;
        private long _nextSequence = 0;
        private string _videoId;
        private string _currentBaseUrl;
        private Stopwatch _baseUrlStopwatch = new Stopwatch();

        private CancellationTokenSource _cts = new CancellationTokenSource();
        private Task _downloadLoopTask;
        private bool _isDisposed = false;

        private readonly DownloadSegmentDelegate _downloadFunc;
        private readonly RefreshBaseUrlDelegate _refreshBaseUrlFunc;
        private readonly GetCachedHeadSeqDelegate _getCachedHeadSeqFunc;
        private readonly GetFreshHeadSeqDelegate _getFreshHeadSeqFunc;
        private readonly CheckBaseUrlValidDelegate _checkBaseUrlValidFunc;
        private readonly Action<string> _logFunc;

        public MediaStreamSource StreamSource { get { return _mss; } }
        public bool IsDisposed { get { return _isDisposed; } }

        public double BufferedSeconds
        {
            get
            {
                lock (_queueLock)
                {
                    return _sampleQueue.Count * (1024.0 / 44100.0);
                }
            }
        }

        public LiveMediaStreamSource(
            string videoId,
            string initialBaseUrl,
            long startSeq,
            DownloadSegmentDelegate downloadFunc,
            RefreshBaseUrlDelegate refreshBaseUrlFunc,
            GetCachedHeadSeqDelegate getCachedHeadSeqFunc,
            GetFreshHeadSeqDelegate getFreshHeadSeqFunc,
            CheckBaseUrlValidDelegate checkBaseUrlValidFunc,
            Action<string> logFunc = null)
        {
            _videoId = videoId;
            _currentBaseUrl = initialBaseUrl;
            _nextSequence = startSeq;
            _downloadFunc = downloadFunc;
            _refreshBaseUrlFunc = refreshBaseUrlFunc;
            _getCachedHeadSeqFunc = getCachedHeadSeqFunc;
            _getFreshHeadSeqFunc = getFreshHeadSeqFunc;
            _checkBaseUrlValidFunc = checkBaseUrlValidFunc;
            _logFunc = logFunc;
            _baseUrlStopwatch.Restart();

            // Native WinRT AAC-ADTS stream descriptor at standard 44.1kHz Stereo 128kbps
            var encodingProps = AudioEncodingProperties.CreateAacAdts(44100, 2, 128000);
            var streamDescriptor = new AudioStreamDescriptor(encodingProps);

            _mss = new MediaStreamSource(streamDescriptor);
            _mss.CanSeek = false;
            _mss.BufferTime = TimeSpan.FromSeconds(3);

            _mss.Starting += Mss_Starting;
            _mss.SampleRequested += Mss_SampleRequested;
            _mss.Paused += Mss_Paused;
            _mss.Closed += Mss_Closed;
        }

        private void Log(string msg)
        {
            if (_logFunc != null)
            {
                try { _logFunc("[LiveMSS] " + msg); } catch { }
            }
        }

        private MediaStreamSample DequeueSample()
        {
            var frame = _sampleQueue.Dequeue();
            var sample = MediaStreamSample.CreateFromBuffer(frame.Data.AsBuffer(), TimeSpan.FromTicks(frame.Ticks));
            sample.Duration = FrameDuration;
            sample.KeyFrame = true;
            return sample;
        }

        private void Mss_Starting(MediaStreamSource sender, MediaStreamSourceStartingEventArgs args)
        {
            Log("Mss_Starting -> SetActualStartPosition(Zero)");
            bool shouldDrain = false;
            lock (_queueLock)
            {
                shouldDrain = _pendingRequests.Count > 0 && _sampleQueue.Count > 0;
            }
            args.Request.SetActualStartPosition(TimeSpan.Zero);
            if (shouldDrain) ScheduleDrain();
        }

        private void Mss_Paused(MediaStreamSource sender, object args)
        {
            Log("Mss_Paused");
        }

        private void Mss_SampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            if (_isDisposed)
            {
                try { args.Request.Sample = null; } catch { }
                return;
            }
            try
            {
                var request = args.Request;

                // Raised from inside our own Deferral.Complete(): answering here would nest the next request on the
                // same stack (stack overflow after minutes of live playback). Defer it to a fresh thread-pool stack.
                bool nested = _completingDeferral;
                lock (_queueLock)
                {
                    if (_sampleQueue.Count > 0 && !nested)
                    {
                        request.Sample = DequeueSample();
                        return;
                    }

                    if (_sampleQueue.Count == 0 && (_isDisposed || (_cts != null && _cts.IsCancellationRequested)))
                    {
                        request.Sample = null;
                        return;
                    }

                    // Buffer is temporarily empty: hold deferral until next chunk is parsed.
                    // Do NOT complete with null, as that signals EOS (End-Of-Stream) to WinRT!
                    _pendingRequests.Add(new PendingRequest { Request = request, Deferral = request.GetDeferral() });
                    if (!nested) Log("SampleRequested deferral held (queue empty, pending=" + _pendingRequests.Count + ")");
                }
                if (nested) ScheduleDrain();
            }
            catch (Exception ex)
            {
                Log("Mss_SampleRequested exception: " + ex.Message);
            }
        }

        private void Mss_Closed(MediaStreamSource sender, MediaStreamSourceClosedEventArgs args)
        {
            Log("Mss_Closed -> reason: " + args.Request.Reason);
            Dispose();
        }

        /// <summary>
        /// Preloads the initial 2 chunks (~10s of audio) to ensure instantaneous start without stalling.
        /// </summary>
        public async Task<bool> PreloadInitialChunksAsync(CancellationToken ct)
        {
            try
            {
                var internalCts = _cts;
                if (_isDisposed || internalCts == null) return false;
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(internalCts.Token, ct))
                {
                    var token = linkedCts.Token;

                    // Download initial 2 chunks in parallel
                    long seq0 = _nextSequence;
                    long seq1 = _nextSequence + 1;

                    Log("Preloading initial chunks seq=" + seq0 + ", " + seq1);
                    var t0 = _downloadFunc(_currentBaseUrl, seq0, token);
                    var t1 = _downloadFunc(_currentBaseUrl, seq1, token);

                    var bytesArr = await Task.WhenAll(t0, t1);
                    if (token.IsCancellationRequested) return false;

                    int parsed0 = ParseAndEnqueueChunk(bytesArr[0]);
                    int parsed1 = ParseAndEnqueueChunk(bytesArr[1]);

                    if (parsed0 > 0)
                    {
                        _nextSequence = seq0 + 1;
                        if (parsed1 > 0)
                        {
                            _nextSequence = seq1 + 1;
                        }
                    }
                    else if (parsed1 > 0)
                    {
                        _nextSequence = seq1 + 1;
                    }

                    if (parsed0 > 0 || parsed1 > 0)
                    {
                        Log("Preload done: parsed " + (parsed0 + parsed1) + " samples (~" + BufferedSeconds.ToString("F1") + "s buffered)");
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("Preload failed: " + ex.Message);
            }
            return false;
        }

        /// <summary>
        /// Starts background download loop that keeps ~15-22s buffer ahead of playback.
        /// </summary>
        public void StartStreaming()
        {
            if (_downloadLoopTask != null) return;
            _downloadLoopTask = Task.Run((Func<Task>)DownloadLoopAsync);
        }

        private async Task DownloadLoopAsync()
        {
            Log("Background download loop started at seq=" + _nextSequence);
            var token = _cts.Token;

            int stallCount = 0;
            while (!token.IsCancellationRequested && !_isDisposed)
            {
                try
                {
                    // 1. Flow control: Maintain ~15-18s buffer in RAM (~600 - 750 samples).
                    // When buffer is full (>= 700 samples), wait 1.5s to let playback drain audio naturally.
                    int count = 0;
                    lock (_queueLock) { count = _sampleQueue.Count; }

                    if (count >= 700)
                    {
                        stallCount++;
                        if (stallCount % 5 == 0) // Log every 7.5s if queue is not draining
                        {
                            Log("Flow control active (buffered=" + BufferedSeconds.ToString("F1") + "s, queue=" + count + ")");
                        }
                        await Task.Delay(1500, token);
                        continue;
                    }
                    stallCount = 0;

                    // 2. BaseURL maintenance:
                    // YouTube Live BaseURLs are valid for several hours.
                    // Proactively refresh only after 30 minutes, or immediately if invalidated (on 403).
                    bool needRefresh = string.IsNullOrEmpty(_currentBaseUrl) ||
                                       _baseUrlStopwatch.Elapsed.TotalMinutes >= 30.0;

                    if (needRefresh && _refreshBaseUrlFunc != null)
                    {
                        try
                        {
                            using (var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                            {
                                refreshCts.CancelAfter(8000);
                                string freshUrl = await _refreshBaseUrlFunc(_videoId, refreshCts.Token);
                                if (!string.IsNullOrEmpty(freshUrl))
                                {
                                    _currentBaseUrl = freshUrl;
                                    _baseUrlStopwatch.Restart();
                                    Log("BaseURL refreshed successfully (buffered=" + BufferedSeconds.ToString("F1") + "s)");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("BaseURL refresh exception: " + ex.Message);
                        }
                    }

                    if (string.IsNullOrEmpty(_currentBaseUrl))
                    {
                        await Task.Delay(1500, token);
                        continue;
                    }

                    // 3. Live Edge Collision Guard:
                    // If targetSeq has caught up to the broadcast live edge, query encoder.
                    long targetSeq = _nextSequence;
                    long head = _getCachedHeadSeqFunc != null ? _getCachedHeadSeqFunc() : -1;
                    if (head > 0 && targetSeq > head)
                    {
                        if (_getFreshHeadSeqFunc != null)
                        {
                            try
                            {
                                using (var headCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                                {
                                    headCts.CancelAfter(3500);
                                    long freshHead = await _getFreshHeadSeqFunc(headCts.Token);
                                    if (freshHead > 0)
                                    {
                                        head = freshHead;
                                    }
                                }
                            }
                            catch { }
                        }

                        if (head > 0 && targetSeq > head)
                        {
                            Log("Near live edge (seq=" + targetSeq + ", head=" + head + "). Waiting 1.0s for encoder...");
                            await Task.Delay(1000, token);
                            continue;
                        }
                    }

                    // 4. Download segment with guaranteed 6s overarching timeout
                    byte[] chunkBytes = null;
                    try
                    {
                        using (var segCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            segCts.CancelAfter(6000);
                            chunkBytes = await _downloadFunc(_currentBaseUrl, targetSeq, segCts.Token);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log("DownloadFunc seq=" + targetSeq + " threw: " + ex.Message);
                    }

                    if (chunkBytes != null && chunkBytes.Length > 0)
                    {
                        int parsed = ParseAndEnqueueChunk(chunkBytes);
                        if (parsed > 0)
                        {
                            _nextSequence++;
                            head = _getCachedHeadSeqFunc != null ? _getCachedHeadSeqFunc() : -1;
                            long runway = head > 0 ? (head - targetSeq) : -1;
                            Log("Downloaded seq=" + targetSeq + " (" + parsed + " samples, head=" + head + ", runway=" + (runway >= 0 ? runway.ToString() : "?") + " chunks, buffered=" + BufferedSeconds.ToString("F1") + "s)");

                            if (parsed < 180)
                            {
                                Log("WARNING: Chunk seq=" + targetSeq + " only had " + parsed + " samples (expected ~216). BaseURL itag may be wrong!");
                            }

                            // Periodically trigger GC every 8 chunks (~40s) to reclaim native COM wrappers and prevent OOM
                            if (_nextSequence % 8 == 0)
                            {
                                try { GC.Collect(); } catch { }
                            }

                            lock (_queueLock) { count = _sampleQueue.Count; }
                            if (count >= 400)
                            {
                                await Task.Delay(150, token);
                            }
                        }
                        else
                        {
                            Log("Parse returned 0 samples for seq=" + targetSeq);
                            await Task.Delay(1000, token);
                        }
                    }
                    else
                    {
                        // Download returned null (BaseURL expired with 403, or transient network error)
                        bool isUrlExpired = (_checkBaseUrlValidFunc != null && !_checkBaseUrlValidFunc()) || string.IsNullOrEmpty(_currentBaseUrl);

                        if (isUrlExpired)
                        {
                            Log("Download returned null (403 Expired) for seq=" + targetSeq + ", refreshing BaseURL (buffered=" + BufferedSeconds.ToString("F1") + "s)...");
                            _currentBaseUrl = null;
                            if (_refreshBaseUrlFunc != null)
                            {
                                try
                                {
                                    using (var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                                    {
                                        refreshCts.CancelAfter(8000);
                                        string freshUrl = await _refreshBaseUrlFunc(_videoId, refreshCts.Token);
                                        if (!string.IsNullOrEmpty(freshUrl))
                                        {
                                            _currentBaseUrl = freshUrl;
                                            _baseUrlStopwatch.Restart();
                                            Log("BaseURL refreshed successfully after 403");
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Log("BaseURL refresh after 403 threw: " + ex.Message);
                                }
                            }

                            if (string.IsNullOrEmpty(_currentBaseUrl))
                            {
                                await Task.Delay(1500, token);
                            }
                        }
                        else
                        {
                            // Transient download failure/timeout. Do NOT discard valid BaseURL!
                            Log("Download returned null (transient) for seq=" + targetSeq + ", retrying in 500ms (buffered=" + BufferedSeconds.ToString("F1") + "s)...");
                            await Task.Delay(500, token);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log("DownloadLoop exception: " + ex.Message);
                    try { await Task.Delay(1500, token); } catch { }
                }
            }
            Log("Background download loop ended");
        }

        /// <summary>
        /// Lightweight fMP4 parser: extracts AAC frames from trun box and mdat payload,
        /// prepends standard 7-byte ADTS header, and enqueues MediaStreamSample instances.
        /// </summary>
        private int ParseAndEnqueueChunk(byte[] chunk)
        {
            if (chunk == null || chunk.Length < 64) return 0;

            int trunPos = FindBox(chunk, BOX_TRUN, 0, chunk.Length);
            int mdatPos = FindBox(chunk, BOX_MDAT, 0, chunk.Length);
            if (trunPos < 4 || mdatPos < 4) return 0;

            int trunHeader = trunPos - 4;
            if (trunHeader + 16 > chunk.Length) return 0;

            int trunLen = ReadInt32BE(chunk, trunHeader);
            int flags = (chunk[trunHeader + 9] << 16) | (chunk[trunHeader + 10] << 8) | chunk[trunHeader + 11];
            int sampleCount = ReadInt32BE(chunk, trunHeader + 12);
            if (sampleCount <= 0 || sampleCount > 600) return 0;

            int cur = trunHeader + 16;
            if ((flags & 0x000001) != 0) cur += 4; // data_offset
            if ((flags & 0x000004) != 0) cur += 4; // first_sample_flags

            bool hasDuration = (flags & 0x000100) != 0;
            bool hasSize = (flags & 0x000200) != 0;
            bool hasFlags = (flags & 0x000400) != 0;
            bool hasCompTime = (flags & 0x000800) != 0;

            int entrySize = (hasDuration ? 4 : 0) + (hasSize ? 4 : 0) + (hasFlags ? 4 : 0) + (hasCompTime ? 4 : 0);
            int[] sampleSizes = new int[sampleCount];
            if (entrySize > 0)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    if (cur + entrySize > chunk.Length) break;
                    if (hasDuration) cur += 4;
                    int sz = 0;
                    if (hasSize)
                    {
                        sz = ReadInt32BE(chunk, cur);
                        cur += 4;
                    }
                    if (hasFlags) cur += 4;
                    if (hasCompTime) cur += 4;
                    sampleSizes[i] = sz;
                }
            }

            // In fMP4, mdat payload starts 4 bytes after 'mdat' fourcc
            int rawOffset = mdatPos + 4;
            if (rawOffset >= chunk.Length) return 0;

            int parsedCount = 0;

            lock (_queueLock)
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    int rawLen = sampleSizes[i];
                    if (rawLen <= 0 || rawOffset + rawLen > chunk.Length) break;

                    // Build standard 7-byte ADTS header for AAC-LC Stereo 44.1kHz
                    int flen = 7 + rawLen;
                    byte[] adtsFrame = new byte[flen];
                    adtsFrame[0] = 0xFF;
                    adtsFrame[1] = 0xF1; // MPEG-4, layer 0, no CRC
                    adtsFrame[2] = 0x50; // AAC-LC (1), 44100Hz (4), private 0, chan high 0
                    adtsFrame[3] = (byte)(0x80 | ((flen >> 11) & 0x03)); // stereo (2), frame len high 2 bits
                    adtsFrame[4] = (byte)((flen >> 3) & 0xFF);
                    adtsFrame[5] = (byte)(((flen & 0x07) << 5) | 0x1F);
                    adtsFrame[6] = 0xFC;
                    System.Buffer.BlockCopy(chunk, rawOffset, adtsFrame, 7, rawLen);
                    rawOffset += rawLen;

                    // Monotonic, continuous timestamping based on sample index
                    long ticks = (long)(_sampleIndex * (1024.0 / 44100.0 * 10000000.0));
                    _sampleIndex++;

                    _sampleQueue.Enqueue(new QueuedFrame { Data = adtsFrame, Ticks = ticks });
                    parsedCount++;
                }
            }

            // Answer a starved player from a thread-pool stack (completing its deferral here, under _queueLock on the
            // download thread, let the player re-enter SampleRequested on this stack)
            if (parsedCount > 0) ScheduleDrain();

            return parsedCount;
        }

        [ThreadStatic] private static bool _completingDeferral;
        private int _drainScheduled;

        private void ScheduleDrain()
        {
            if (Interlocked.Exchange(ref _drainScheduled, 1) == 1) return;
            var ignored = Task.Run(() =>
            {
                bool needReschedule = false;
                try
                {
                    DrainPendingRequests();
                }
                finally
                {
                    Interlocked.Exchange(ref _drainScheduled, 0);
                    if (!_isDisposed)
                    {
                        lock (_queueLock)
                        {
                            needReschedule = _pendingRequests.Count > 0 && _sampleQueue.Count > 0;
                        }
                    }
                }
                if (needReschedule) ScheduleDrain();
            });
        }

        private void DrainPendingRequests()
        {
            while (!_isDisposed)
            {
                PendingRequest p;
                lock (_queueLock)
                {
                    if (_pendingRequests.Count == 0 || _sampleQueue.Count == 0) return;
                    p = _pendingRequests[0];
                    _pendingRequests.RemoveAt(0);
                    try
                    {
                        p.Request.Sample = DequeueSample();
                    }
                    catch
                    {
                        try { p.Request.Sample = null; } catch { }
                    }
                }
                _completingDeferral = true;
                try { p.Deferral.Complete(); }
                catch { }
                finally { _completingDeferral = false; }
            }
        }

        private static int FindBox(byte[] data, byte[] boxType, int start, int end)
        {
            if (data == null) return -1;
            int limit = Math.Min(data.Length, end) - boxType.Length;
            for (int i = start; i <= limit; i++)
            {
                if (data[i] == boxType[0] &&
                    data[i + 1] == boxType[1] &&
                    data[i + 2] == boxType[2] &&
                    data[i + 3] == boxType[3])
                {
                    return i;
                }
            }
            return -1;
        }

        private static int ReadInt32BE(byte[] data, int offset)
        {
            return (int)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            try
            {
                if (_cts != null)
                {
                    _cts.Cancel();
                    _cts.Dispose();
                    _cts = null;
                }
            }
            catch { }

            lock (_queueLock)
            {
                foreach (var p in _pendingRequests)
                {
                    try
                    {
                        p.Request.Sample = null;
                        p.Deferral.Complete();
                    }
                    catch { }
                }
                _pendingRequests.Clear();
                _sampleQueue.Clear();
            }

            if (_mss != null)
            {
                try
                {
                    _mss.Starting -= Mss_Starting;
                    _mss.SampleRequested -= Mss_SampleRequested;
                    _mss.Paused -= Mss_Paused;
                    _mss.Closed -= Mss_Closed;
                }
                catch { }
                _mss = null;
            }

            Log("Disposed");
        }
    }
}
