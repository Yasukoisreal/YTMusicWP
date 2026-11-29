using System;
using System.Globalization;

namespace YTMusicWP.Services
{
    /// <summary>
    /// Internal shared stream quality label formatter so foreground (YTMusicWP), background WinMD component (AudioPlayerTask),
    /// and unit tests (YTMusicWP.Tests) share one exact implementation without exposing public types across WinMD namespaces.
    /// </summary>
    internal static class AudioQualityFormatter
    {
        public static string FormatSampleRateKHz(int sampleRateHz)
        {
            if (sampleRateHz <= 0) return null;
            if (sampleRateHz % 1000 == 0) return (sampleRateHz / 1000).ToString(CultureInfo.InvariantCulture) + " kHz";
            return (sampleRateHz / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + " kHz";
        }

        public static string Format(int itag, string mimeType, int bitrateBps, int sampleRateHz, bool isLive)
        {
            if (isLive && bitrateBps <= 0 && sampleRateHz <= 0) return "LIVE";

            bool isMuxed = itag == 18 || itag == 22 ||
                           (!string.IsNullOrEmpty(mimeType) && mimeType.IndexOf("video/", StringComparison.OrdinalIgnoreCase) >= 0);

            int effectiveBitrate = isMuxed ? 0 : bitrateBps;
            if (effectiveBitrate <= 0 && !isMuxed)
            {
                if (itag == 141) effectiveBitrate = 256000;
                else if (itag == 140) effectiveBitrate = 128000;
                else if (itag == 139) effectiveBitrate = 48000;
            }

            int effectiveRate = sampleRateHz;
            if (effectiveRate <= 0)
            {
                if (itag == 141 || itag == 140 || itag == 18 || itag == 22) effectiveRate = 44100;
                else if (itag == 139) effectiveRate = 22050;
            }

            string kbpsStr = effectiveBitrate > 0
                ? ((effectiveBitrate + 500) / 1000).ToString(CultureInfo.InvariantCulture) + " kbps"
                : (isMuxed ? "AAC" : null);
            string rateStr = FormatSampleRateKHz(effectiveRate);

            if (!string.IsNullOrEmpty(kbpsStr) && !string.IsNullOrEmpty(rateStr))
                return kbpsStr + " \u00B7 " + rateStr;
            if (!string.IsNullOrEmpty(kbpsStr))
                return kbpsStr;
            if (!string.IsNullOrEmpty(rateStr))
                return rateStr;
            return isLive ? "LIVE" : null;
        }
    }
}
