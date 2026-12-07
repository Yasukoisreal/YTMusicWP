using System;
using System.Collections.Generic;
using System.Globalization;

namespace YTMusicWP.Services
{
    internal enum AudioQualityPreference
    {
        Auto = 0,
        Low = 1,      // 48kbps (itag 139) -> 140 -> 18
        Medium = 2,   // 128kbps (itag 140) -> 18 -> 141 -> 139
        High = 3      // 256kbps (itag 141) -> 140 -> 18 -> 139
    }

    internal sealed class StreamFormatInfo
    {
        public int Itag { get; set; }
        public string Url { get; set; }
        public string MimeType { get; set; }
        public int Bitrate { get; set; }
        public int SampleRate { get; set; }

        public StreamFormatInfo() { }

        public StreamFormatInfo(int itag, string url, string mimeType = null, int bitrate = 0, int sampleRate = 0)
        {
            Itag = itag;
            Url = url;
            MimeType = mimeType;
            Bitrate = bitrate;
            SampleRate = sampleRate;
        }
    }

    /// <summary>
    /// Pure algorithmic selector for YouTube audio stream formats based on user preference,
    /// format priorities, and network stream safety.
    /// </summary>
    internal static class FormatSelector
    {
        private static readonly int[] HighPriorityItags = { 141, 140, 18, 139 };
        private static readonly int[] MediumPriorityItags = { 140, 18, 141, 139 };
        private static readonly int[] LowPriorityItags = { 139, 140, 18, 141 };

        public static int[] GetPreferredItagOrder(AudioQualityPreference preference)
        {
            switch (preference)
            {
                case AudioQualityPreference.High:
                    return HighPriorityItags;
                case AudioQualityPreference.Low:
                    return LowPriorityItags;
                case AudioQualityPreference.Medium:
                case AudioQualityPreference.Auto:
                default:
                    return MediumPriorityItags;
            }
        }

        public static bool IsLiveStreamUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;

            int qIdx = url.IndexOf("live=1", StringComparison.OrdinalIgnoreCase);
            while (qIdx >= 0)
            {
                bool validPrefix = qIdx > 0 && (url[qIdx - 1] == '?' || url[qIdx - 1] == '&');
                int after = qIdx + 6;
                bool validSuffix = after >= url.Length || url[after] == '&';
                if (validPrefix && validSuffix) return true;
                qIdx = url.IndexOf("live=1", qIdx + 1, StringComparison.OrdinalIgnoreCase);
            }

            int pIdx = url.IndexOf("/live/1", StringComparison.OrdinalIgnoreCase);
            while (pIdx >= 0)
            {
                int after = pIdx + 7;
                bool validSuffix = after >= url.Length || url[after] == '/' || url[after] == '?';
                if (validSuffix) return true;
                pIdx = url.IndexOf("/live/1", pIdx + 1, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        public static bool IsValidStreamUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            if (IsLiveStreamUrl(url)) return false;
            return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsWp81SupportedAudio(StreamFormatInfo fmt)
        {
            if (fmt == null || !IsValidStreamUrl(fmt.Url)) return false;

            // Reject WebM, Opus, AV1, and HEVC formats (not usable as WP8.1 audio tracks)
            if (!string.IsNullOrEmpty(fmt.MimeType))
            {
                if (fmt.MimeType.IndexOf("webm", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fmt.MimeType.IndexOf("opus", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fmt.MimeType.IndexOf("av01", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fmt.MimeType.IndexOf("hev1", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fmt.MimeType.IndexOf("hvc1", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return false;
                }
            }

            // Known audio-containing itags (141=256k AAC, 140=128k AAC, 139=48k AAC, 18=360p MP4 w/AAC, 22=720p MP4 w/AAC)
            if (fmt.Itag == 141 || fmt.Itag == 140 || fmt.Itag == 18 || fmt.Itag == 139 || fmt.Itag == 22)
                return true;

            if (!string.IsNullOrEmpty(fmt.MimeType))
            {
                if (fmt.MimeType.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                if (fmt.MimeType.IndexOf("video/mp4", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Filter out video-only itags without audio track (H.264, AV1, HFR, 4K)
                    int itag = fmt.Itag;
                    if (itag == 133 || itag == 134 || itag == 135 || itag == 136 || itag == 137 || itag == 138 ||
                        itag == 160 || itag == 264 || itag == 266 || itag == 298 || itag == 299 ||
                        (itag >= 394 && itag <= 402) || itag == 571 || (itag >= 694 && itag <= 702))
                        return false;

                    // If codecs parameter is explicitly present for video/mp4 and has only one codec (no audio), reject
                    int codecsIdx = fmt.MimeType.IndexOf("codecs=", StringComparison.OrdinalIgnoreCase);
                    if (codecsIdx >= 0 && fmt.MimeType.IndexOf(',', codecsIdx) < 0)
                        return false;

                    return true;
                }
            }

            return false;
        }

        public static StreamFormatInfo SelectBestFormat(IEnumerable<StreamFormatInfo> formats, AudioQualityPreference preference = AudioQualityPreference.Auto)
        {
            if (formats == null) return null;

            int[] order = GetPreferredItagOrder(preference);

            // Fast indexed lookup for preferred itags
            foreach (int targetItag in order)
            {
                foreach (var fmt in formats)
                {
                    if (fmt != null && fmt.Itag == targetItag && IsWp81SupportedAudio(fmt))
                    {
                        return fmt;
                    }
                }
            }

            // Fallback: Pick any valid audio format compatible with WP8.1
            foreach (var fmt in formats)
            {
                if (IsWp81SupportedAudio(fmt))
                {
                    return fmt;
                }
            }

            return null;
        }

        public static string FormatSampleRateKHz(int sampleRateHz)
        {
            return AudioQualityFormatter.FormatSampleRateKHz(sampleRateHz);
        }

        /// <summary>
        /// SimpMusic-style stream quality caption ("128 kbps · 44.1 kHz", "AAC · 44.1 kHz" for muxed streams, or "LIVE").
        /// Never reports combined video+audio muxed bitrate (itag 18/22) as audio bitrate.
        /// </summary>
        public static string FormatAudioQualityLabel(int itag, string mimeType, int bitrateBps, int sampleRateHz, bool isLive = false)
        {
            return AudioQualityFormatter.Format(itag, mimeType, bitrateBps, sampleRateHz, isLive);
        }

        public const string DefaultVisitorData = "CgtaRHNGQkVnZlZXcyie1_3UBjIKCgJVUxIEGgAgaA%3D%3D";

        public static string GetValidCachedToken(string token, string expiryTicksStr, DateTime utcNow)
        {
            if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(expiryTicksStr)) return null;
            long expiryTicks;
            if (!long.TryParse(expiryTicksStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out expiryTicks))
                return null;
            if (expiryTicks < DateTime.MinValue.Ticks || expiryTicks > DateTime.MaxValue.Ticks)
                return null;
            var expiry = new DateTime(expiryTicks, DateTimeKind.Utc);
            return utcNow < expiry ? token : null;
        }

        public static string GetValidCachedPoToken(string token, string expiryTicksStr, string tokenVisitorData, string requestVisitorData, DateTime utcNow)
        {
            string valid = GetValidCachedToken(token, expiryTicksStr, utcNow);
            if (string.IsNullOrEmpty(valid)) return null;
            if (!string.IsNullOrEmpty(tokenVisitorData) && !string.IsNullOrEmpty(requestVisitorData) &&
                !string.Equals(tokenVisitorData, requestVisitorData, StringComparison.Ordinal))
            {
                return null;
            }
            return valid;
        }

        public static bool IsLiveStreamingData(string serverAbrUrl, string hlsManifestUrl, string dashManifestUrl, bool isLiveDetail, bool isLiveContentDetail)
        {
            return isLiveDetail ||
                   isLiveContentDetail ||
                   IsLiveStreamUrl(serverAbrUrl) ||
                   !string.IsNullOrEmpty(hlsManifestUrl) ||
                   !string.IsNullOrEmpty(dashManifestUrl);
        }
    }
}
