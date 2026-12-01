using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace YTMusicWP.Services
{
    public sealed class PlaybackTrackingInfo
    {
        public string VideoId { get; set; }
        public string PlaybackUrl { get; set; }
        public string WatchtimeUrl { get; set; }
        public string AtrUrl { get; set; }
        public string Cpn { get; set; }

        public bool IsValid
        {
            get
            {
                return !string.IsNullOrEmpty(PlaybackUrl) &&
                       !string.IsNullOrEmpty(WatchtimeUrl) &&
                       !string.IsNullOrEmpty(Cpn);
            }
        }
    }

    /// <summary>
    /// Pure C# 6.0 helpers for SimpMusic-compatible InnerTube playbackTracking pings
    /// (videostats/playback, watchtime, atr) and playlist item reordering math.
    /// </summary>
    public static class PlaybackTrackingHelper
    {
        private const string CpnAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_";
        private static readonly object _rngLock = new object();
        private static readonly Random _rng = new Random();

        public static string GenerateCpn()
        {
            char[] chars = new char[16];
            lock (_rngLock)
            {
                for (int i = 0; i < 16; i++)
                {
                    chars[i] = CpnAlphabet[_rng.Next(0, CpnAlphabet.Length)];
                }
            }
            return new string(chars);
        }

        public static int ComputeSignatureTimestamp(DateTime utcNow)
        {
            DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return (int)Math.Max(0, (utcNow.Date - epoch).TotalDays);
        }

        public static string ExtractFexp(string serverAbrUrl)
        {
            if (string.IsNullOrEmpty(serverAbrUrl)) return null;
            int qIdx = serverAbrUrl.IndexOf('?');
            if (qIdx < 0 || qIdx + 1 >= serverAbrUrl.Length) return null;
            string query = serverAbrUrl.Substring(qIdx + 1);
            int hashIdx = query.IndexOf('#');
            if (hashIdx >= 0) query = query.Substring(0, hashIdx);

            string[] parts = query.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.StartsWith("fexp=", StringComparison.OrdinalIgnoreCase))
                {
                    string rawVal = part.Substring(5);
                    return string.IsNullOrEmpty(rawVal) ? null : Uri.UnescapeDataString(rawVal);
                }
            }
            return null;
        }

        public static string NormalizeStatsUrl(string baseUrl, string fexp)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) return null;
            string url = baseUrl.Trim();
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (url.StartsWith("https://s.youtube.com", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://music.youtube.com" + url.Substring("https://s.youtube.com".Length);
            }
            else if (url.StartsWith("http://s.youtube.com", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://music.youtube.com" + url.Substring("http://s.youtube.com".Length);
            }

            if (!string.IsNullOrEmpty(fexp) && !HasQueryParam(url, "fexp"))
            {
                url = AppendQueryParam(url, "fexp", fexp);
            }
            return url;
        }

        public static bool IsTrackablePlaylistId(string playlistId)
        {
            if (string.IsNullOrWhiteSpace(playlistId)) return false;
            if (playlistId.StartsWith("LOCAL_", StringComparison.OrdinalIgnoreCase)) return false;
            if (playlistId.StartsWith("CHANNEL:", StringComparison.OrdinalIgnoreCase)) return false;
            if (playlistId.StartsWith("MPREb_", StringComparison.OrdinalIgnoreCase)) return false;
            if (playlistId.StartsWith("VLMPREb_", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(playlistId, "DOWNLOADS", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(playlistId, "HISTORY", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(playlistId, "REPLAY_MIX", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public static string ExtractTrackablePlaylistId(string playlistId)
        {
            if (!IsTrackablePlaylistId(playlistId)) return null;
            return playlistId.StartsWith("VL", StringComparison.Ordinal) && playlistId.Length > 2
                ? playlistId.Substring(2)
                : playlistId;
        }

        public static string BuildStatsUrl(
            string normalizedBaseUrl,
            string cpn,
            IDictionary<string, string> customParams,
            string playlistId,
            bool includeVerAndClient)
        {
            if (string.IsNullOrEmpty(normalizedBaseUrl)) return null;
            string url = normalizedBaseUrl;

            if (includeVerAndClient)
            {
                if (!HasQueryParam(url, "ver")) url = AppendQueryParam(url, "ver", "2");
                if (!HasQueryParam(url, "c")) url = AppendQueryParam(url, "c", "WEB_REMIX");
            }
            if (!string.IsNullOrEmpty(cpn) && !HasQueryParam(url, "cpn"))
            {
                url = AppendQueryParam(url, "cpn", cpn);
            }
            if (customParams != null)
            {
                foreach (var kv in customParams)
                {
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                    {
                        url = AppendQueryParam(url, kv.Key, kv.Value);
                    }
                }
            }
            string cleanListId = ExtractTrackablePlaylistId(playlistId);
            if (!string.IsNullOrEmpty(cleanListId))
            {
                url = AppendQueryParam(url, "list", cleanListId);
                url = AppendQueryParam(url, "referrer", "https://music.youtube.com/playlist?list=" + cleanListId);
            }
            return url;
        }

        public static bool TryBuildWatchtimeStAndEt(IList<double> checkpoints, out string st, out string et)
        {
            st = null;
            et = null;
            if (checkpoints == null || checkpoints.Count < 2) return false;

            int n = checkpoints.Count;
            if (n == 2)
            {
                st = FormatWatchtimeSeconds(checkpoints[0]);
                et = FormatWatchtimeSeconds(checkpoints[1]);
            }
            else
            {
                st = FormatWatchtimeSeconds(checkpoints[n - 3]) + "," + FormatWatchtimeSeconds(checkpoints[n - 2]);
                et = FormatWatchtimeSeconds(checkpoints[n - 2]) + "," + FormatWatchtimeSeconds(checkpoints[n - 1]);
            }
            return true;
        }

        public static string ExtractLenParam(string watchtimeUrl)
        {
            if (string.IsNullOrEmpty(watchtimeUrl)) return "0";
            int qIdx = watchtimeUrl.IndexOf('?');
            if (qIdx < 0 || qIdx + 1 >= watchtimeUrl.Length) return "0";
            string query = watchtimeUrl.Substring(qIdx + 1);
            string[] parts = query.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("len=", StringComparison.OrdinalIgnoreCase))
                {
                    string val = parts[i].Substring(4);
                    return string.IsNullOrEmpty(val) ? "0" : Uri.UnescapeDataString(val);
                }
            }
            return "0";
        }

        public static bool TryComputeMoveBeforeTarget(
            IList<string> setVideoIds,
            int index,
            int delta,
            out string movedSetVideoId,
            out string movedSetVideoIdSuccessor)
        {
            movedSetVideoId = null;
            movedSetVideoIdSuccessor = null;

            if (setVideoIds == null || index < 0 || index >= setVideoIds.Count) return false;
            if (delta != -1 && delta != 1) return false;

            int newIndex = index + delta;
            if (newIndex < 0 || newIndex >= setVideoIds.Count) return false;

            movedSetVideoId = setVideoIds[index];
            if (string.IsNullOrEmpty(movedSetVideoId)) return false;

            if (delta == -1)
            {
                string prevId = setVideoIds[index - 1];
                if (string.IsNullOrEmpty(prevId)) return false;
                movedSetVideoIdSuccessor = prevId;
                return true;
            }
            else
            {
                if (index + 2 < setVideoIds.Count)
                {
                    string afterNextId = setVideoIds[index + 2];
                    if (string.IsNullOrEmpty(afterNextId)) return false;
                    movedSetVideoIdSuccessor = afterNextId;
                }
                else
                {
                    movedSetVideoIdSuccessor = null;
                }
                return true;
            }
        }

        private static string FormatWatchtimeSeconds(double seconds)
        {
            return Math.Max(0, seconds).ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static bool HasQueryParam(string url, string name)
        {
            int qIdx = url.IndexOf('?');
            if (qIdx < 0 || qIdx + 1 >= url.Length) return false;
            string query = url.Substring(qIdx + 1);
            string[] parts = query.Split('&');
            string prefix = name + "=";
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string AppendQueryParam(string url, string key, string value)
        {
            char sep = url.IndexOf('?') >= 0 ? '&' : '?';
            return url + sep + Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(value);
        }
    }
}
