using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace YTMusicWP
{
    /// <summary>
    /// InnerTube API client — gọi trực tiếp YouTube Music/YouTube API từ phone.
    /// Không cần proxy, API key, hay backend.
    /// </summary>
    public static partial class InnerTubeClient
    {
        private static readonly HttpClient _client = CreateNonCookieHttpClient();
        private static Windows.Web.Http.HttpClient _winrtClient;
        private static Windows.Web.Http.HttpClient _winrtDirectIpClient;
        private static readonly object _winrtClientLock = new object();

        private static HttpClient CreateNonCookieHttpClient()
        {
            try
            {
                return new HttpClient(new System.Net.Http.HttpClientHandler { UseCookies = false })
                {
                    Timeout = TimeSpan.FromSeconds(15)
                };
            }
            catch
            {
                return new HttpClient() { Timeout = TimeSpan.FromSeconds(15) };
            }
        }

        public static Windows.Web.Http.HttpClient GetWinrtClient()
        {
            if (_winrtClient == null)
            {
                lock (_winrtClientLock)
                {
                    if (_winrtClient == null)
                    {
                        _winrtClient = new Windows.Web.Http.HttpClient();
                    }
                }
            }
            return _winrtClient;
        }

        /// <summary>
        /// Direct-IP WinRT client for SecureDnsResolver-rewritten requests where SNI/URI host is an IP literal.
        /// Keeps untrusted/expired certificate rejection active; allows only InvalidName for the IP rewrite.
        /// </summary>
        public static Windows.Web.Http.HttpClient GetWinrtDirectIpClient()
        {
            if (_winrtDirectIpClient == null)
            {
                lock (_winrtClientLock)
                {
                    if (_winrtDirectIpClient == null)
                    {
                        var filter = new Windows.Web.Http.Filters.HttpBaseProtocolFilter();
                        filter.IgnorableServerCertificateErrors.Add(Windows.Security.Cryptography.Certificates.ChainValidationResult.InvalidName);
                        _winrtDirectIpClient = new Windows.Web.Http.HttpClient(filter);
                    }
                }
            }
            return _winrtDirectIpClient;
        }

        private static string _cachedVisitorData = null;
        private static DateTime _vdCacheTime = DateTime.MinValue;

        internal static void InvalidateVisitorDataCache()
        {
            _cachedVisitorData = null;
            _vdCacheTime = DateTime.MinValue;
            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                settings.Remove("CachedVisitorData");
                settings.Remove("CachedVisitorDataExpiry");
            }
            catch { }
        }

        // Region & Language — set from app settings on startup
        public static string CurrentRegion { get; set; } = "US";
        public static string CurrentLanguage { get; set; } = "en";

        public static void SetRegion(string regionCode)
        {
            CurrentRegion = !string.IsNullOrEmpty(regionCode) ? regionCode : "US";
        }

        public static void SetLanguage(string langCode)
        {
            CurrentLanguage = !string.IsNullOrEmpty(langCode) ? langCode : "en";
        }

        public static string DetectLanguageFromRegion(string regionCode)
        {
            if (string.IsNullOrEmpty(regionCode)) return "en";
            switch (regionCode)
            {
                case "VN": return "vi";
                case "KR": return "ko";
                case "JP": return "ja";
                case "TW": return "zh-TW";
                case "HK": return "zh-HK";
                case "CN": return "zh-CN";
                case "TH": return "th";
                case "ID": return "id";
                case "MY": return "ms";
                case "PH": return "fil";
                case "FR":
                case "SN": return "fr";
                case "DE":
                case "AT":
                case "CH": return "de";
                case "ES": return "es";
                case "MX":
                case "AR":
                case "CL":
                case "CO":
                case "PE":
                case "EC":
                case "GT":
                case "CR":
                case "SV":
                case "HN":
                case "BO":
                case "DO":
                case "PR": return "es-419";
                case "BR": return "pt-BR";
                case "PT": return "pt";
                case "RU":
                case "BY":
                case "KZ": return "ru";
                case "UA": return "uk";
                case "IT": return "it";
                case "PL": return "pl";
                case "NL": return "nl";
                case "TR": return "tr";
                case "SA":
                case "AE":
                case "EG":
                case "IQ":
                case "KW":
                case "QA":
                case "BH":
                case "OM":
                case "JO":
                case "LB":
                case "YE":
                case "DZ":
                case "MA":
                case "TN": return "ar";
                case "IL": return "iw";
                case "IN": return "hi";
                case "BD": return "bn";
                case "GR": return "el";
                case "CZ": return "cs";
                case "SK": return "sk";
                case "HU": return "hu";
                case "RO": return "ro";
                case "BG": return "bg";
                case "HR": return "hr";
                case "BA": return "bs";
                case "RS":
                case "ME": return "sr";
                case "SI": return "sl";
                case "MK": return "mk";
                case "SE": return "sv";
                case "NO": return "no";
                case "DK": return "da";
                case "FI": return "fi";
                case "EE": return "et";
                case "LV": return "lv";
                case "LT": return "lt";
                case "AZ": return "az";
                case "GE": return "ka";
                case "GB": return "en-GB";
                default: return "en";
            }
        }

        // ==========================================
        // VISITOR DATA
        // ==========================================
        public static async Task<string> GetVisitorDataAsync()
        {
            // Cache 2 hours (visitorData doesn't change often)
            if (_cachedVisitorData != null && (DateTime.Now - _vdCacheTime).TotalMinutes < 120)
                return _cachedVisitorData;

            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                string rawVd = settings.ContainsKey("CachedVisitorData") ? settings["CachedVisitorData"] as string : null;
                string expiryStr = settings.ContainsKey("CachedVisitorDataExpiry") ? settings["CachedVisitorDataExpiry"]?.ToString() : null;
                string validVd = Services.FormatSelector.GetValidCachedToken(rawVd, expiryStr, DateTime.UtcNow);
                if (!string.IsNullOrEmpty(validVd) && validVd.StartsWith("Cg"))
                {
                    _cachedVisitorData = validVd;
                    _vdCacheTime = DateTime.Now;
                    return validVd;
                }
            }
            catch { }

            try
            {
                // Use lightweight sw.js_data endpoint instead of full homepage (~500KB → ~2KB)
                var resolved = await Services.SecureDnsResolver.RewriteUrlAsync("https://www.youtube.com/sw.js_data").ConfigureAwait(false);
                using (var request = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Get, new Uri(resolved.Url)))
                {
                    if (resolved.WasResolved && !string.IsNullOrEmpty(resolved.OriginalHost))
                    {
                        request.Headers.Host = new Windows.Networking.HostName(resolved.OriginalHost);
                    }
                    request.Headers.TryAppendWithoutValidation("User-Agent", "Mozilla/5.0 (Linux; Andr0id 9; BRAVIA 8K UR2) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/84.0.4147.125 Safari/537.36 OPR/46.0.2207.0 OMI/4.21.0.273.DIA6.149 Model/Sony-BRAVIA-8K-UR2,gzip(gfe)");

                    var client = resolved.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                    using (var resp = await client.SendRequestAsync(request).AsTask().ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync().AsTask().ConfigureAwait(false);
                            string vd = ExtractVisitorData(body);
                            if (!string.IsNullOrEmpty(vd))
                            {
                                _cachedVisitorData = vd;
                                _vdCacheTime = DateTime.Now;
                                try
                                {
                                    var ls = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                                    ls["CachedVisitorData"] = vd;
                                    ls["CachedVisitorDataExpiry"] = DateTime.UtcNow.AddHours(2).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                }
                                catch { }
                                return vd;
                            }
                        }
                    }
                }
            }
            catch { }

            if (string.IsNullOrEmpty(_cachedVisitorData))
            {
                _cachedVisitorData = Services.FormatSelector.DefaultVisitorData;
                _vdCacheTime = DateTime.Now;
            }

            return _cachedVisitorData;
        }

        private static string ExtractVisitorData(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;

            // 1. Tìm visitorData":"CgXXX"
            string[] markers = { "visitorData\":\"", "\"visitorData\":\"" };
            foreach (string marker in markers)
            {
                int pos = text.IndexOf(marker);
                if (pos >= 0)
                {
                    int start = pos + marker.Length;
                    int end = text.IndexOf("\"", start);
                    if (end > start && end - start >= 20 && end - start < 600)
                    {
                        string vd = System.Net.WebUtility.UrlDecode(text.Substring(start, end - start));
                        if (vd.StartsWith("Cg")) return vd;
                    }
                }
            }

            // 2. Tìm "CgXXX" trong array format của sw.js_data
            int searchPos = 0;
            while (searchPos < text.Length)
            {
                int quotePos = text.IndexOf("\"Cg", searchPos);
                if (quotePos < 0) break;

                int start2 = quotePos + 1;
                int end2 = text.IndexOf("\"", start2);
                if (end2 > start2)
                {
                    int len = end2 - start2;
                    if (len >= 20 && len < 600)
                    {
                        string candidate = System.Net.WebUtility.UrlDecode(text.Substring(start2, len));
                        if (candidate.StartsWith("Cg"))
                        {
                            bool valid = true;
                            for (int i = 0; i < candidate.Length && valid; i++)
                            {
                                char c = candidate[i];
                                if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                                      (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '=' || c == '+' || c == '/'))
                                    valid = false;
                            }
                            if (valid) return candidate;
                        }
                    }
                }
                searchPos = quotePos + 3;
            }

            return null;
        }

        // ==========================================
        // CONTEXT BUILDERS
        // ==========================================
        public static JObject BuildMusicContext(string visitorData)
        {
            var client = new JObject
            {
                ["clientName"] = "WEB_REMIX",
                ["clientVersion"] = "1.20260304.03.00",
                ["hl"] = CurrentLanguage,
                ["gl"] = CurrentRegion
            };
            if (!string.IsNullOrEmpty(visitorData))
                client["visitorData"] = visitorData;

            return new JObject { ["client"] = client };
        }

        private static JObject BuildWebContext(string visitorData)
        {
            var client = new JObject
            {
                ["clientName"] = "WEB",
                ["clientVersion"] = "2.20250312.04.00",
                ["hl"] = CurrentLanguage,
                ["gl"] = CurrentRegion
            };
            if (!string.IsNullOrEmpty(visitorData))
                client["visitorData"] = visitorData;

            return new JObject { ["client"] = client };
        }

        public static async Task<JObject> PostWinrtJsonAsync(string url, JObject body, string userAgent = null, IDictionary<string, string> headers = null, bool isMusic = false)
        {
            try
            {
                var resolved = await Services.SecureDnsResolver.RewriteUrlAsync(url).ConfigureAwait(false);
                using (var request = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(resolved.Url)))
                {
                    if (resolved.WasResolved && !string.IsNullOrEmpty(resolved.OriginalHost))
                    {
                        request.Headers.Host = new Windows.Networking.HostName(resolved.OriginalHost);
                    }

                    if (body != null)
                    {
                        request.Content = new Windows.Web.Http.HttpStringContent(
                            body.ToString(Newtonsoft.Json.Formatting.None),
                            Windows.Storage.Streams.UnicodeEncoding.Utf8,
                            "application/json"
                        );
                    }

                    string ua = !string.IsNullOrEmpty(userAgent)
                        ? userAgent
                        : "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0.0.0 Safari/537.36";
                    request.Headers.TryAppendWithoutValidation("User-Agent", ua);

                    if (!string.IsNullOrEmpty(CurrentLanguage))
                    {
                        request.Headers.TryAppendWithoutValidation("Accept-Language", CurrentLanguage);
                    }

                    if (isMusic)
                    {
                        request.Headers.TryAppendWithoutValidation("Origin", "https://music.youtube.com");
                        request.Headers.TryAppendWithoutValidation("Referer", "https://music.youtube.com/");
                    }

                    if (headers != null)
                    {
                        foreach (var kvp in headers)
                        {
                            request.Headers.TryAppendWithoutValidation(kvp.Key, kvp.Value);
                        }
                    }

                    var client = resolved.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                    // ResponseHeadersRead: parse straight from the network instead of first buffering the whole
                    // (often 0.5-2 MB) body, so a big response is not held twice (raw + JObject) on 512MB phones.
                    using (var resp = await client.SendRequestAsync(request, Windows.Web.Http.HttpCompletionOption.ResponseHeadersRead).AsTask().ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                            return null;

                        using (var stream = await resp.Content.ReadAsInputStreamAsync().AsTask().ConfigureAwait(false))
                        using (var netStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream))
                        using (var reader = new System.IO.StreamReader(netStream))
                        using (var jsonReader = new Newtonsoft.Json.JsonTextReader(reader))
                        {
                            return JObject.Load(jsonReader);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InnerTubeClient] PostWinrtJsonAsync error: " + ex.Message);
                return null;
            }
        }

        public static async Task<JObject> PostInnerTubeAsync(string url, JObject body, bool isMusic = true)
        {
            return await PostWinrtJsonAsync(url, body, null, null, isMusic).ConfigureAwait(false);
        }

        // ==========================================
        // SEARCH
        // ==========================================
        /// <summary>
        /// Tìm kiếm bài hát qua InnerTube (YouTube Music).
        /// Trả về danh sách YouTubeTrack.
        /// </summary>

    }

    // ==========================================
    public class PlaylistResult
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string ThumbnailUrl { get; set; } = "";
        public List<YouTubeTrack> Tracks { get; set; } = new List<YouTubeTrack>();
        public string ContinuationToken { get; set; } = null;
    }

    public class ArtistResult
    {
        public string Name { get; set; } = "";
        public string AvatarUrl { get; set; } = "";
        public string CoverUrl { get; set; } = "";
        public string SubscriberCount { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsYouTubeMusicArtist { get; set; } = false;
        public List<YouTubeTrack> Tracks { get; set; } = new List<YouTubeTrack>();
        public List<ArtistAlbum> Albums { get; set; } = new List<ArtistAlbum>();
    }

    public class ArtistAlbum
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string ThumbnailUrl { get; set; } = "";
        public string BrowseId { get; set; } = "";
        public string VideoId { get; set; } = "";
        public string PlaylistId { get; set; } = "";
        public string SectionTitle { get; set; } = "";
        public double CoverWidth { get; set; } = 140;
    }

    public class DiscoverItem
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string ThumbnailUrl { get; set; } = "";
        public string VideoId { get; set; } = "";
        public string PlaylistId { get; set; } = "";
        public string SearchQuery { get; set; } = "";
    }

    public class MoodItem
    {
        public string Title { get; set; } = "";
        public string Color { get; set; } = "#333333";
        public string BrowseId { get; set; } = "";
        public string Params { get; set; } = "";
    }

    public class MoodCategory
    {
        public string Title { get; set; } = "";
        public List<MoodCategoryItem> Items { get; set; } = new List<MoodCategoryItem>();
    }
}
