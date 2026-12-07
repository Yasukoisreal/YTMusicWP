using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YTMusicWP
{
    public static partial class InnerTubeClient
    {
        public class RemotePoTokenResult
        {
            public string PoToken { get; set; }
            public string VisitorData { get; set; }
        }

        private static string ExtractJsonField(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || !json.Contains("\"" + key + "\"")) return null;
            int idx = json.IndexOf("\"" + key + "\"");
            if (idx < 0) return null;
            int colon = json.IndexOf(':', idx + key.Length + 2);
            if (colon < 0) return null;
            int startQuote = json.IndexOf('"', colon);
            if (startQuote < 0) return null;
            int endQuote = json.IndexOf('"', startQuote + 1);
            if (endQuote > startQuote)
            {
                return json.Substring(startQuote + 1, endQuote - startQuote - 1);
            }
            return null;
        }

        private static RemotePoTokenResult _cachedPoTokenResult = null;
        private static DateTime _poTokenExpiry = DateTime.MinValue;

        /// <summary>YouTube refused the cached poToken (the audio task saw SPS code 3): the next resolve fetches a new one.</summary>
        public static void InvalidatePoToken()
        {
            _cachedPoTokenResult = null;
            _poTokenExpiry = DateTime.MinValue;
        }

        public static string LastResolvedQualityVideoId { get; private set; }
        public static string LastResolvedQualityLabel { get; private set; }

        private static int ParseSampleRateToken(JToken tok)
        {
            if (tok == null) return 0;
            int val;
            return int.TryParse(tok.ToString(), out val) && val > 0 ? val : 0;
        }

        private static async Task<RemotePoTokenResult> FetchRemotePoTokenAsync(string videoId, string clientName)
        {
            if (_cachedPoTokenResult != null && DateTime.UtcNow < _poTokenExpiry)
            {
                return _cachedPoTokenResult;
            }

            // Check LocalSettings in case AudioTask already fetched it
            try
            {
                var ls = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (ls.ContainsKey("CachedPoToken") && ls.ContainsKey("CachedPoTokenExpiry"))
                {
                    long expiryTicks;
                    if (long.TryParse(ls["CachedPoTokenExpiry"]?.ToString(), out expiryTicks))
                    {
                        var expiry = new DateTime(expiryTicks, DateTimeKind.Utc);
                        if (DateTime.UtcNow < expiry)
                        {
                            string token = ls["CachedPoToken"]?.ToString();
                            string tokenVd = ls.ContainsKey("CachedPoTokenVd") ? ls["CachedPoTokenVd"]?.ToString() : null;
                            if (!string.IsNullOrEmpty(token))
                            {
                                _cachedPoTokenResult = new RemotePoTokenResult { PoToken = token, VisitorData = tokenVd };
                                _poTokenExpiry = expiry;
                                return _cachedPoTokenResult;
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                // Let Cloudflare Worker generate its matching poToken
                string serverUrl = "https://potoken-api.nguyentruongan06052007.workers.dev/";
                string body = "{}";
                
                var httpClient = GetWinrtClient();
                using (var content = new Windows.Web.Http.HttpStringContent(body, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json"))
                using (var resp = await httpClient.PostAsync(new Uri(serverUrl), content))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string json = await resp.Content.ReadAsStringAsync();
                        
                        var result = new RemotePoTokenResult();
                        try
                        {
                            var data = JObject.Parse(json);
                            result.PoToken = data["po_token"]?.ToString() ?? data["poToken"]?.ToString();
                            result.VisitorData = data["visitor_data"]?.ToString() ?? data["visitorData"]?.ToString() ?? data["visit_identifier"]?.ToString() ?? data["contentBinding"]?.ToString() ?? data["content_binding"]?.ToString();
                        }
                        catch
                        {
                            result.PoToken = ExtractJsonField(json, "po_token") ?? ExtractJsonField(json, "poToken");
                            result.VisitorData = ExtractJsonField(json, "visitor_data") ?? ExtractJsonField(json, "visitorData") ?? ExtractJsonField(json, "visit_identifier") ?? ExtractJsonField(json, "contentBinding") ?? ExtractJsonField(json, "content_binding");
                        }

                        if (!string.IsNullOrEmpty(result.PoToken))
                        {
                            _cachedPoTokenResult = result;
                            _poTokenExpiry = DateTime.UtcNow.AddMinutes(50);
                            try
                            {
                                var ls = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                                ls["CachedPoToken"] = result.PoToken;
                                ls["CachedPoTokenExpiry"] = _poTokenExpiry.Ticks.ToString();
                                if (!string.IsNullOrEmpty(result.VisitorData))
                                    ls["CachedPoTokenVd"] = result.VisitorData;
                            }
                            catch { }
                            return result;
                        }
                        return null;
                    }
            }
            catch { return null; }
        }

        public static string LastResolveDebug = "";

        // [OPT] Cache captions from player response — avoids duplicate InnerTube call in GetCaptionTracksAsync
        private static readonly object _captionsCacheLock = new object();
        private static string _cachedCaptionsVideoId;
        private static JToken _cachedCaptionsData;

        // PlaybackTracking (videostatsPlaybackUrl / videostatsWatchtimeUrl / atrUrl) cache
        private static readonly object _playbackTrackingLock = new object();
        private static Services.PlaybackTrackingInfo _cachedPlaybackTracking;

        public class PlayerClientConfig
        {
            public string ClientName { get; set; }
            public string ClientVersion { get; set; }
            public string UserAgent { get; set; }
            public string ExtraClientParams { get; set; } = "";
            public string ApiKey { get; set; } = "AIzaSyB-63vPrdThhKuerbB2N_l7Kwwcxj6yUAc";
            public bool RequireCookie { get; set; } = false;
            public string RequestClientNameHeader { get; set; } = null;
            public bool SupportsPoToken { get; set; } = false;
        }

        private static readonly PlayerClientConfig[] _playerClients = new PlayerClientConfig[]
        {
            // 0. ANDROID v20.49.37 - Ưu tiên số 1: Không bị bóp băng thông (throttling), lấy itag 18 trực tiếp
            new PlayerClientConfig {
                ClientName = "ANDROID",
                ClientVersion = "20.49.37",
                UserAgent = "com.google.android.youtube/20.49.37 (Linux; U; Android 11) gzip",
                ExtraClientParams = ",\"deviceMake\":\"Nokia\",\"deviceModel\":\"LumiaWP\",\"osName\":\"Android\",\"osVersion\":\"11\",\"platform\":\"MOBILE\",\"androidSdkVersion\":30,\"clientFormFactor\":0",
                ApiKey = "AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI",
                RequireCookie = false,
                RequestClientNameHeader = "3"
            },
            // 1. ANDROID v21.02.35 (Pixel 7) - Dự phòng Android version mới của yt-dlp
            new PlayerClientConfig {
                ClientName = "ANDROID",
                ClientVersion = "21.02.35",
                UserAgent = "com.google.android.youtube/21.02.35 (Linux; U; Android 11) gzip",
                ExtraClientParams = ",\"deviceMake\":\"Google\",\"deviceModel\":\"Pixel 7\",\"osName\":\"Android\",\"osVersion\":\"11\",\"platform\":\"MOBILE\",\"androidSdkVersion\":30,\"clientFormFactor\":0",
                ApiKey = "AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI",
                RequireCookie = false,
                RequestClientNameHeader = "3"
            },
            // 2. WEB_REMIX (YouTube Music) - Best for premium/cookie users
            new PlayerClientConfig {
                ClientName = "WEB_REMIX",
                ClientVersion = "1.20260304.03.00",
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36",
                ExtraClientParams = "",
                ApiKey = "AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30",
                RequireCookie = true,
                RequestClientNameHeader = "67",
                SupportsPoToken = true
            },
            // 3. VISIONOS - Fallback Apple Vision (lấy itag 140 trực tiếp không mã hóa)
            new PlayerClientConfig {
                ClientName = "VISIONOS",
                ClientVersion = "1.02",
                UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15",
                ExtraClientParams = ",\"deviceMake\":\"Apple\",\"deviceModel\":\"RealityDevice14,1\",\"osName\":\"visionOS\",\"osVersion\":\"1.0.2.21O209\",\"timeZone\":\"UTC\",\"utcOffsetMinutes\":0",
                ApiKey = "AIzaSyB-63vPrdThhKuerbB2N_l7Kwwcxj6yUAc",
                RequireCookie = false,
                RequestClientNameHeader = "101"
            },
            // 4. ANDROID_VR (Meta Oculus Quest) - Fallback VR lấy itag 18 và itag 140 trực tiếp
            new PlayerClientConfig {
                ClientName = "ANDROID_VR",
                ClientVersion = "1.65.10",
                UserAgent = "com.google.android.apps.youtube.vr.oculus/1.65.10 (Linux; U; Android 12) gzip",
                ExtraClientParams = ",\"deviceMake\":\"Oculus\",\"deviceModel\":\"Quest 3\",\"osName\":\"Android\",\"osVersion\":\"12\",\"platform\":\"MOBILE\",\"clientFormFactor\":0",
                ApiKey = "AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI",
                RequireCookie = false,
                RequestClientNameHeader = "28"
            },
            // 4.5. WEB_REMIX với poToken từ Cloudflare Worker (hỗ trợ SABR không cần cookie)
            new PlayerClientConfig {
                ClientName = "WEB_REMIX",
                ClientVersion = "1.20260304.03.00",
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36",
                ExtraClientParams = "",
                ApiKey = "AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30",
                RequireCookie = false,
                RequestClientNameHeader = "67",
                SupportsPoToken = true
            },
            // 5. VISIONOS với poToken - Fallback cuối cùng vượt qua BotGuard
            new PlayerClientConfig {
                ClientName = "VISIONOS",
                ClientVersion = "1.02",
                UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_7_3) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15",
                ExtraClientParams = ",\"deviceMake\":\"Apple\",\"deviceModel\":\"RealityDevice14,1\",\"osName\":\"visionOS\",\"osVersion\":\"1.0.2.21O209\",\"timeZone\":\"UTC\",\"utcOffsetMinutes\":0",
                ApiKey = "AIzaSyB-63vPrdThhKuerbB2N_l7Kwwcxj6yUAc",
                RequireCookie = false,
                RequestClientNameHeader = "101",
                SupportsPoToken = true
            }
        };

        /// <summary>
        /// Resolves a playable stream URL. With <paramref name="muxedVideo"/> it returns the progressive
        /// 360p MP4 (itag 18, video + AAC audio) for MediaElement playback instead of an audio stream,
        /// and skips SABR/DASH fallbacks since those are audio-only here.
        /// Pass <paramref name="allowSabr"/> as false when a direct HTTP URL is required (e.g. offline downloads).
        /// </summary>
        public static async Task<string> ResolveStreamUrlAsync(string videoId, bool isLive = false, bool muxedVideo = false, bool allowSabr = true)
        {
            LastResolveDebug = "";
            if (string.IsNullOrEmpty(videoId) || videoId.StartsWith("LOCAL:") || videoId.StartsWith("CHANNEL:") || videoId.StartsWith("PLAYLIST:"))
                return null;

            // Lấy visitorData giống MetroTube (sw.js_data hoặc homepage)
            string defaultVd = await GetVisitorDataAsync();
            LastResolveDebug = "vd:" + (defaultVd != null ? "OK" : "NULL");

            IEnumerable<PlayerClientConfig> clientsToTry = _playerClients;
            if (isLive)
            {
                // Đối với livestream, YouTube không cung cấp direct progressive format (itag 18/140),
                // và cấm client ANDROID/ANDROID_VR dùng SABR (do SPS code 3 DroidGuard).
                // Do đó, sắp xếp các client hỗ trợ SABR + poToken lên đầu để phát ngay lập tức.
                var liveClients = new List<PlayerClientConfig>();
                // Ưu tiên 1: VISIONOS với poToken (client 101)
                foreach (var c in _playerClients)
                {
                    if (c.ClientName == "VISIONOS" && c.SupportsPoToken) liveClients.Add(c);
                }
                // Ưu tiên 2: WEB_REMIX với poToken (client 67)
                foreach (var c in _playerClients)
                {
                    if (c.ClientName == "WEB_REMIX" && c.SupportsPoToken && !c.RequireCookie) liveClients.Add(c);
                }
                // Ưu tiên 3: VISIONOS không poToken
                foreach (var c in _playerClients)
                {
                    if (c.ClientName == "VISIONOS" && !c.SupportsPoToken) liveClients.Add(c);
                }
                // Ưu tiên 4: Các client khác (loại trừ ANDROID và ANDROID_VR)
                foreach (var c in _playerClients)
                {
                    if (c.ClientName != "ANDROID" && c.ClientName != "ANDROID_VR" && !liveClients.Contains(c))
                        liveClients.Add(c);
                }
                clientsToTry = liveClients;
            }

            bool retriedDefaultVd = false;

            foreach (var client in clientsToTry)
            {
                if (isLive && (client.ClientName == "ANDROID" || client.ClientName == "ANDROID_VR"))
                    continue;

                if (client.RequireCookie && !HasCookieAuth)
                    continue; // Bỏ qua nếu client yêu cầu cookie mà chưa đăng nhập

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string vd = attempt == 1 ? Services.FormatSelector.DefaultVisitorData : defaultVd;
                    string currentPoToken = null;

                    try
                    {
                        do
                        {
                            LastResolveDebug += " [" + client.ClientName + (client.SupportsPoToken ? "+po" : "") + "]";

                    if (client.SupportsPoToken)
                    {
                        var tokenInfo = await FetchRemotePoTokenAsync(videoId, client.ClientName);
                        if (tokenInfo != null && !string.IsNullOrEmpty(tokenInfo.PoToken))
                        {
                            currentPoToken = tokenInfo.PoToken;
                            if (!string.IsNullOrEmpty(tokenInfo.VisitorData))
                            {
                                vd = tokenInfo.VisitorData;
                            }
                        }
                    }

                    var clientObj = new JObject
                    {
                        ["clientName"] = client.ClientName,
                        ["clientVersion"] = client.ClientVersion,
                        ["userAgent"] = client.UserAgent,
                        ["hl"] = "en",
                        ["gl"] = "US"
                    };
                    if (!string.IsNullOrEmpty(vd))
                    {
                        clientObj["visitorData"] = vd;
                    }
                    if (!string.IsNullOrEmpty(client.ExtraClientParams))
                    {
                        var extraObj = JObject.Parse("{" + client.ExtraClientParams.TrimStart(',') + "}");
                        foreach (var prop in extraObj.Properties())
                        {
                            clientObj[prop.Name] = prop.Value;
                        }
                    }

                    string requestCpn = Services.PlaybackTrackingHelper.GenerateCpn();
                    var bodyObj = new JObject
                    {
                        ["contentCheckOk"] = true,
                        ["racyCheckOk"] = true,
                        ["context"] = new JObject { ["client"] = clientObj },
                        ["videoId"] = videoId,
                        ["cpn"] = requestCpn
                    };
                    if (client.ClientName == "WEB_REMIX")
                    {
                        bodyObj["playbackContext"] = new JObject
                        {
                            ["contentPlaybackContext"] = new JObject
                            {
                                ["signatureTimestamp"] = Services.PlaybackTrackingHelper.ComputeSignatureTimestamp(DateTime.UtcNow)
                            }
                        };
                    }
                    if (!string.IsNullOrEmpty(currentPoToken))
                    {
                        bodyObj["serviceIntegrityDimensions"] = new JObject
                        {
                            ["poToken"] = currentPoToken
                        };
                    }
                    string requestBody = bodyObj.ToString(Formatting.None);

                    string playerHost = client.ClientName == "WEB_REMIX" ? "https://music.youtube.com" : "https://www.youtube.com";
                    string playerUrl = playerHost + "/youtubei/v1/player?key=" + client.ApiKey + "&prettyPrint=false&fields=playabilityStatus,streamingData,playerConfig,captions,playbackTracking,videoDetails";

                    JObject data = null;
                    string cookie = _cookieString;
                    string sapisid = _sapisid;
                    if (client.RequireCookie && !string.IsNullOrEmpty(cookie) && !string.IsNullOrEmpty(sapisid))
                    {
                        using (var req = new HttpRequestMessage(HttpMethod.Post, playerUrl))
                        {
                            req.Content = new StringContent(requestBody, System.Text.Encoding.UTF8, "application/json");
                            req.Headers.TryAddWithoutValidation("X-Goog-Api-Format-Version", "1");
                            req.Headers.TryAddWithoutValidation("User-Agent", client.UserAgent);
                            if (!string.IsNullOrEmpty(client.RequestClientNameHeader))
                                req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", client.RequestClientNameHeader);
                            req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", client.ClientVersion);
                            req.Headers.TryAddWithoutValidation("Cookie", cookie);
                            req.Headers.TryAddWithoutValidation("Authorization", GenerateSAPISIDHash(sapisid, playerHost));
                            AddIdentityHeaders(req);
                            req.Headers.TryAddWithoutValidation("Origin", playerHost);
                            req.Headers.TryAddWithoutValidation("Referer", playerHost + "/");

                            using (var resp = await _authClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    LastResolveDebug += " H" + (int)resp.StatusCode;
                                    break;
                                }
                                using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var sr = new StreamReader(netStream))
                                using (var jr = new JsonTextReader(sr))
                                {
                                    data = JObject.Load(jr);
                                }
                            }
                        }
                    }
                    else
                    {
                        var resolved = await Services.SecureDnsResolver.RewriteUrlAsync(playerUrl).ConfigureAwait(false);
                        using (var req = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(resolved.Url)))
                        {
                            if (resolved.WasResolved && !string.IsNullOrEmpty(resolved.OriginalHost))
                            {
                                req.Headers.Host = new Windows.Networking.HostName(resolved.OriginalHost);
                            }
                            req.Content = new Windows.Web.Http.HttpStringContent(requestBody, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                            req.Headers.TryAppendWithoutValidation("User-Agent", client.UserAgent);

                            if (!string.IsNullOrEmpty(client.RequestClientNameHeader))
                                req.Headers.TryAppendWithoutValidation("X-YouTube-Client-Name", client.RequestClientNameHeader);

                            req.Headers.TryAppendWithoutValidation("X-YouTube-Client-Version", client.ClientVersion);

                            var httpClient = resolved.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                            using (var resp = await httpClient.SendRequestAsync(req, Windows.Web.Http.HttpCompletionOption.ResponseHeadersRead).AsTask().ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode)
                                {
                                    LastResolveDebug += " H" + (int)resp.StatusCode;
                                    break;
                                }
                                using (var iStream = await resp.Content.ReadAsInputStreamAsync().AsTask().ConfigureAwait(false))
                                using (var netStream = iStream.AsStreamForRead())
                                using (var sr = new StreamReader(netStream))
                                using (var jr = new JsonTextReader(sr))
                                {
                                    data = JObject.Load(jr);
                                }
                            }
                        }
                    }

                    string status = data["playabilityStatus"]?["status"]?.ToString() ?? "?";
                    string reason = data["playabilityStatus"]?["reason"]?.ToString() ?? "";
                    LastResolveDebug += " s:" + status;
                    
                    if (status != "OK")
                    {
                        if (!string.IsNullOrEmpty(reason))
                            LastResolveDebug += " r:" + reason.Substring(0, Math.Min(20, reason.Length));
                        break;
                    }

                    // DeepClone detaches captions from the full /player JObject so streamingData/playerConfig can be collected.
                    JToken rawCaps = data["captions"];
                    lock (_captionsCacheLock)
                    {
                        if (string.IsNullOrEmpty(_cachedCaptionsVideoId) || _cachedCaptionsVideoId != videoId)
                        {
                            _cachedCaptionsVideoId = videoId;
                            _cachedCaptionsData = rawCaps != null ? rawCaps.DeepClone() : null;
                        }
                    }

                    string serverAbrUrl = data["streamingData"]?["serverAbrStreamingUrl"]?.ToString();
                    if (client.RequireCookie && HasCookieAuth)
                    {
                        CachePlaybackTrackingFromPlayerResponse(videoId, requestCpn, data, serverAbrUrl);
                    }

                    var candidateFormats = new List<Services.StreamFormatInfo>();

                    var fmts2 = data["streamingData"]?["formats"];
                    if (fmts2 != null)
                    {
                        foreach (var fmt in fmts2)
                        {
                            int itag = fmt["itag"]?.Value<int>() ?? 0;
                            string url = fmt["url"]?.ToString();
                            string mime = fmt["mimeType"]?.ToString();
                            int bitrate = fmt["bitrate"]?.Value<int>() ?? 0;
                            int sampleRate = ParseSampleRateToken(fmt["audioSampleRate"]);
                            if (itag > 0 && !string.IsNullOrEmpty(url))
                            {
                                candidateFormats.Add(new Services.StreamFormatInfo(itag, url, mime, bitrate, sampleRate));
                            }
                        }
                    }

                    var formats = data["streamingData"]?["adaptiveFormats"];
                    if (formats != null)
                    {
                        foreach (var fmt in formats)
                        {
                            int itag = fmt["itag"]?.Value<int>() ?? 0;
                            string url = fmt["url"]?.ToString();
                            string mime = fmt["mimeType"]?.ToString();
                            int bitrate = fmt["bitrate"]?.Value<int>() ?? 0;
                            int sampleRate = ParseSampleRateToken(fmt["audioSampleRate"]);
                            if (itag > 0 && !string.IsNullOrEmpty(url))
                            {
                                candidateFormats.Add(new Services.StreamFormatInfo(itag, url, mime, bitrate, sampleRate));
                            }
                        }
                    }

                    if (muxedVideo)
                    {
                        var muxed = candidateFormats.FirstOrDefault(f => f.Itag == 18);
                        if (muxed != null)
                        {
                            LastResolvedQualityVideoId = videoId;
                            LastResolvedQualityLabel = Services.FormatSelector.FormatAudioQualityLabel(muxed.Itag, muxed.MimeType, muxed.Bitrate, muxed.SampleRate, false);
                            LastResolveDebug += " i18:OK";
                            return PrepareStreamUrl(muxed.Url);
                        }
                        break; // no progressive video from this client, try the next one
                    }

                    var qualityPref = Services.AudioQualityPreference.Auto;
                    try
                    {
                        var ls = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                        if (ls.ContainsKey("AudioQualityPreference"))
                        {
                            qualityPref = (Services.AudioQualityPreference)Convert.ToInt32(ls["AudioQualityPreference"]);
                        }
                    }
                    catch { }

                    var bestFormat = Services.FormatSelector.SelectBestFormat(candidateFormats, qualityPref);
                    if (bestFormat != null)
                    {
                        LastResolvedQualityVideoId = videoId;
                        LastResolvedQualityLabel = Services.FormatSelector.FormatAudioQualityLabel(bestFormat.Itag, bestFormat.MimeType, bestFormat.Bitrate, bestFormat.SampleRate, false);
                        LastResolveDebug += " i" + bestFormat.Itag + ":OK";
                        return PrepareStreamUrl(bestFormat.Url);
                    }

                    // Only mark as live when actual live indicators are present (not merely because VOD formats use SABR/cipher).
                    string hlsManifestUrl = data["streamingData"]?["hlsManifestUrl"]?.ToString();
                    string dashManifestUrl = data["streamingData"]?["dashManifestUrl"]?.ToString();
                    bool vidLive = data["videoDetails"]?["isLive"]?.Value<bool>() == true;
                    bool vidLiveContent = data["videoDetails"]?["isLiveContent"]?.Value<bool>() == true;
                    if (!isLive && Services.FormatSelector.IsLiveStreamingData(serverAbrUrl, hlsManifestUrl, dashManifestUrl, vidLive, vidLiveContent))
                    {
                        isLive = true;
                        LastResolveDebug += " (live)";
                    }

                    // 3. Fallback cho SABR streams (Google Server-side Adaptive Bitrate) - Ưu tiên số 1 cho livestream thay cho LiveMediaStreamSource
                    // Bỏ qua client ANDROID vì YouTube yêu cầu DroidGuard attestation sau 30s (SPS code 3)
                    if (allowSabr && !string.IsNullOrEmpty(serverAbrUrl) && client.ClientName != "ANDROID")
                    {
                        string ustreamerConfig = data["streamingData"]?["ustreamerConfig"]?.ToString();
                        if (string.IsNullOrEmpty(ustreamerConfig))
                        {
                            ustreamerConfig = data["playerConfig"]?["mediaCommonConfig"]?["mediaUstreamerRequestConfig"]?["videoPlaybackUstreamerConfig"]?.ToString();
                        }

                        string effectivePo = currentPoToken;
                        if (string.IsNullOrEmpty(effectivePo))
                        {
                            try
                            {
                                var ls = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                                string rawPo = ls.ContainsKey("CachedPoToken") ? ls["CachedPoToken"]?.ToString() : null;
                                string expiryStr = ls.ContainsKey("CachedPoTokenExpiry") ? ls["CachedPoTokenExpiry"]?.ToString() : null;
                                string tokenVd = ls.ContainsKey("CachedPoTokenVd") ? ls["CachedPoTokenVd"]?.ToString() : null;
                                effectivePo = Services.FormatSelector.GetValidCachedPoToken(rawPo, expiryStr, tokenVd, vd, DateTime.UtcNow) ?? "";
                            }
                            catch { }
                        }

                        LastResolveDebug += " SABR:OK";
                        string sabrQuality = null;
                        if (formats != null)
                        {
                            foreach (var fmt in formats)
                            {
                                int sItag = fmt["itag"]?.Value<int>() ?? 0;
                                string sMime = fmt["mimeType"]?.ToString();
                                if (sItag == 140 || sItag == 141 || sItag == 139 ||
                                    (!string.IsNullOrEmpty(sMime) && sMime.IndexOf("audio/mp4", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    int sBitrate = fmt["bitrate"]?.Value<int>() ?? 0;
                                    int sRate = ParseSampleRateToken(fmt["audioSampleRate"]);
                                    sabrQuality = Services.FormatSelector.FormatAudioQualityLabel(sItag, sMime, sBitrate, sRate, isLive);
                                    if (sItag == 140) break;
                                }
                            }
                        }
                        if (string.IsNullOrEmpty(sabrQuality))
                        {
                            sabrQuality = Services.FormatSelector.FormatAudioQualityLabel(140, "audio/mp4", isLive ? 0 : 128000, 44100, isLive);
                        }
                        LastResolvedQualityVideoId = videoId;
                        LastResolvedQualityLabel = sabrQuality;
                        string sabrDescriptor = "SABR:" + serverAbrUrl + "|" + (ustreamerConfig ?? "") + "|" + (client.UserAgent ?? "") + "|" + (client.RequestClientNameHeader ?? "") + "|" + (client.ClientVersion ?? "") + "|" + (effectivePo ?? "");
                        return sabrDescriptor;
                    }

                    // 4. Fallback cho Live stream qua DASH: [TẠM THỜI VÔ HIỆU HÓA để test SABR theo yêu cầu người dùng]
                    /*
                    string dashUrl = data["streamingData"]?["dashManifestUrl"]?.ToString();
                    if (!string.IsNullOrEmpty(dashUrl))
                    {
                        try
                        {
                            using (var dashResp = await _client.GetAsync(dashUrl))
                            {
                                if (dashResp.IsSuccessStatusCode)
                                {
                                    string xml = await dashResp.Content.ReadAsStringAsync();
                                    string dashBaseUrl = ExtractDashAudioBaseUrl(xml);
                                    long latestSeq = ExtractDashLatestSeq(xml);
                                    xml = null;
                                    if (!string.IsNullOrEmpty(dashBaseUrl))
                                    {
                                        LastResolveDebug += " DASH:s" + latestSeq + ":OK";
                                        if (latestSeq > 0)
                                        {
                                            dashBaseUrl += "#sq=" + latestSeq;
                                        }
                                        return PrepareStreamUrl(dashBaseUrl);
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            LastResolveDebug += " DASH_EX:" + ex.Message.Substring(0, Math.Min(15, ex.Message.Length));
                        }
                    }
                    */

                    LastResolveDebug += " NOURL";
                        } while (false);
                    }
                    catch (Exception ex)
                    {
                        LastResolveDebug += " EX:" + ex.Message.Substring(0, Math.Min(25, ex.Message.Length));
                    }

                    if (isLive || retriedDefaultVd || client.ClientName != "ANDROID" ||
                        string.Equals(vd, Services.FormatSelector.DefaultVisitorData, StringComparison.Ordinal))
                    {
                        break;
                    }
                    retriedDefaultVd = true;
                    InvalidateVisitorDataCache();
                    defaultVd = Services.FormatSelector.DefaultVisitorData;
                    LastResolveDebug += " [retry:defVd]";
                }
            }

            // Fallback to Piped API if all InnerTube clients fail to find a direct URL
            try
            {
                LastResolveDebug += " PIPED";
                string pipedUrl = "https://pipedapi.adminforge.de/streams/" + Uri.EscapeDataString(videoId);
                using (var req = new HttpRequestMessage(HttpMethod.Get, pipedUrl))
                using (var cts = new CancellationTokenSource(4000))
                using (var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                {
                    if (resp.IsSuccessStatusCode)
                    {
                        using (var netStream = await resp.Content.ReadAsStreamAsync())
                        using (var sr = new StreamReader(netStream))
                        using (var jr = new JsonTextReader(sr))
                        {
                            var data = JObject.Load(jr);
                            var audioStreams = data["audioStreams"];
                            if (audioStreams != null)
                            {
                                foreach (var stream in audioStreams)
                                {
                                    string url = stream["url"]?.ToString();
                                    if (!string.IsNullOrEmpty(url))
                                    {
                                        LastResolveDebug += " P:OK";
                                        return url; // Piped URLs usually don't need ratebypass
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LastResolveDebug += " P_EX:" + ex.Message.Substring(0, Math.Min(25, ex.Message.Length));
            }

            return null;
        }

        /// <summary>
        /// Chuẩn bị URL stream: giữ nguyên URL signed từ YouTube để tránh 403 Forbidden
        /// </summary>
        private static string PrepareStreamUrl(string url)
        {
            return url;
        }

        internal static string ExtractDashAudioBaseUrl(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            // Ưu tiên itag 140 (AAC 128kbps/144kbps), fallback itag 139 (AAC 48kbps)
            string[] audioItags = new[] { "140", "139" };
            foreach (string itag in audioItags)
            {
                string tag = "id=\"" + itag + "\"";
                int idx = xml.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    int bStart = xml.IndexOf("<BaseURL>", idx, StringComparison.OrdinalIgnoreCase);
                    if (bStart >= 0)
                    {
                        bStart += 9;
                        int bEnd = xml.IndexOf("</BaseURL>", bStart, StringComparison.OrdinalIgnoreCase);
                        if (bEnd > bStart)
                        {
                            string url = xml.Substring(bStart, bEnd - bStart).Trim();
                            url = url.Replace("&amp;", "&");
                            if (!string.IsNullOrEmpty(url)) return url;
                        }
                    }
                }
            }
            return null;
        }

        internal static long ExtractDashLatestSeq(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return -1;
            int lastSq = xml.LastIndexOf("sq/", StringComparison.OrdinalIgnoreCase);
            if (lastSq < 0) return -1;
            int numStart = lastSq + 3;
            int numEnd = xml.IndexOfAny(new[] { '/', '"', '<', '?', ' ' }, numStart);
            if (numEnd > numStart)
            {
                string numStr = xml.Substring(numStart, numEnd - numStart);
                long seq;
                if (long.TryParse(numStr, out seq))
                {
                    return seq;
                }
            }
            return -1;
        }

        // ==========================================
        // HELPERS
        // ==========================================
        private static string CleanChannelName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            if (name == "Nghệ sĩ") return "Artist";
            if (name.EndsWith(" - Topic")) name = name.Substring(0, name.Length - 8);
            else if (name.EndsWith(" - Chủ đề")) name = name.Substring(0, name.Length - 9);

            name = name.Trim();
            string[] prefixes = new string[] { "📻", "🎙", "🎧", "▶", "🔴" };
            bool stripped = true;
            while (stripped && name.Length > 0)
            {
                stripped = false;
                foreach (var p in prefixes)
                {
                    if (name.StartsWith(p))
                    {
                        name = name.Substring(p.Length).Trim();
                        stripped = true;
                        break;
                    }
                }
            }

            if (name.EndsWith(" - Radios", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 9).Trim();
            else if (name.EndsWith(" - Radio", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 8).Trim();

            return name;
        }

        // ==========================================
        // CAPTIONS / SUBTITLES
        // ==========================================
        public static async Task<List<CaptionTrack>> GetCaptionTracksAsync(string videoId)
        {
            var tracks = new List<CaptionTrack>();
            try
            {
                // [OPT] Use cached captions from ResolveStreamUrlAsync if available (same videoId)
                JToken captionsNode = null;
                lock (_captionsCacheLock)
                {
                    if (_cachedCaptionsVideoId == videoId && _cachedCaptionsData != null)
                        captionsNode = _cachedCaptionsData;
                }
                if (captionsNode != null)
                {
                    System.Diagnostics.Debug.WriteLine("[Captions] Using cached data from player response");
                }
                else
                {
                    // Fallback: make a separate API call (only when cache miss)
                    string vd = await GetVisitorDataAsync();
                    var capClient = new JObject
                    {
                        ["clientName"] = "ANDROID_VR",
                        ["clientVersion"] = "1.60.19",
                        ["deviceMake"] = "Oculus",
                        ["deviceModel"] = "Quest 3",
                        ["osName"] = "ANDROID",
                        ["osVersion"] = "12L",
                        ["platform"] = "MOBILE",
                        ["clientScreen"] = 0,
                        ["hl"] = "en",
                        ["gl"] = "US"
                    };
                    if (!string.IsNullOrEmpty(vd)) capClient["visitorData"] = vd;
                    string requestBody = new JObject
                    {
                        ["contentCheckOk"] = true,
                        ["context"] = new JObject { ["client"] = capClient },
                        ["videoId"] = videoId
                    }.ToString(Formatting.None);

                    string capUrl = "https://www.youtube.com/youtubei/v1/player?key=AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI&prettyPrint=false&fields=captions";
                    var resolvedCap = await Services.SecureDnsResolver.RewriteUrlAsync(capUrl).ConfigureAwait(false);

                    JObject data;
                    using (var req = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(resolvedCap.Url)))
                    {
                        if (resolvedCap.WasResolved && !string.IsNullOrEmpty(resolvedCap.OriginalHost))
                        {
                            req.Headers.Host = new Windows.Networking.HostName(resolvedCap.OriginalHost);
                        }
                        req.Content = new Windows.Web.Http.HttpStringContent(requestBody, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                        req.Headers.TryAppendWithoutValidation("User-Agent", "com.google.android.youtube/20.49.37 (Linux; U; Android 11) gzip");

                        var httpClient = resolvedCap.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                        using (var resp = await httpClient.SendRequestAsync(req, Windows.Web.Http.HttpCompletionOption.ResponseHeadersRead).AsTask().ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) return tracks;
                            using (var iStream = await resp.Content.ReadAsInputStreamAsync().AsTask().ConfigureAwait(false))
                            using (var netStream = iStream.AsStreamForRead())
                            using (var sr = new StreamReader(netStream))
                            using (var jr = new JsonTextReader(sr))
                            {
                                data = JObject.Load(jr);
                            }
                        }
                    }
                    captionsNode = data?["captions"];
                }

                var captionTracks = captionsNode?["playerCaptionsTracklistRenderer"]?["captionTracks"];
                if (captionTracks != null)
                {
                    foreach (var ct in captionTracks)
                    {
                        var track = new CaptionTrack
                        {
                            BaseUrl = ct["baseUrl"]?.ToString() ?? "",
                            LanguageCode = ct["languageCode"]?.ToString() ?? "",
                            LanguageName = ct["name"]?["simpleText"]?.ToString() ?? ct["name"]?["runs"]?[0]?["text"]?.ToString() ?? ""
                        };
                        if (!string.IsNullOrEmpty(track.BaseUrl))
                            tracks.Add(track);
                    }
                }
            }
            catch { }
            return tracks;
        }

        public static async Task<List<LyricLine>> FetchCaptionTextAsync(string captionUrl)
        {
            var lines = new List<LyricLine>();
            try
            {
                if (string.IsNullOrWhiteSpace(captionUrl)) return lines;
                Uri capUri;
                if (!Uri.TryCreate(captionUrl, UriKind.Absolute, out capUri) ||
                    !string.Equals(capUri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                    return lines;

                // YouTube's default TimedText XML uses <text start="1.5" dur="3.2">...</text>.
                // Matching SimpMusic: strip fmt=srv3 because srv3 emits <p>/<s> tags instead of <text>.
                string url = captionUrl;
                url = url.Replace("?fmt=srv3&", "?").Replace("&fmt=srv3", "").Replace("?fmt=srv3", "");

                string xml;
                using (var resp = await _client.GetAsync(url))
                {
                    if (!resp.IsSuccessStatusCode) return lines;
                    xml = await resp.Content.ReadAsStringAsync();
                }

                // Parse <text start="1.5" dur="3.2">Hello world</text>
                int pos = 0;
                while (pos < xml.Length)
                {
                    int textStart = xml.IndexOf("<text ", pos);
                    if (textStart < 0) break;

                    int contentStart = xml.IndexOf(">", textStart);
                    if (contentStart < 0) break;
                    contentStart++;

                    int contentEnd = xml.IndexOf("</text>", contentStart);
                    if (contentEnd < 0) break;

                    // Get start attribute within the <text ...> opening tag
                    int startAttr = xml.IndexOf("start=\"", textStart);
                    if (startAttr >= 0 && startAttr < contentStart)
                    {
                        int startValBegin = startAttr + 7;
                        int startValEnd = xml.IndexOf("\"", startValBegin);
                        if (startValEnd > startValBegin && startValEnd < contentStart)
                        {
                            string startStr = xml.Substring(startValBegin, startValEnd - startValBegin);
                            string content = DecodeCaptionEntities(xml.Substring(contentStart, contentEnd - contentStart));

                            double startSeconds;
                            if (double.TryParse(startStr, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out startSeconds))
                            {
                                string trimmed = content.Trim();
                                if (!string.IsNullOrWhiteSpace(trimmed))
                                {
                                    lines.Add(new LyricLine
                                    {
                                        Time = TimeSpan.FromMilliseconds((int)(startSeconds * 1000)),
                                        Text = trimmed,
                                        FontSize = 22
                                    });
                                }
                            }
                        }
                    }

                    pos = contentEnd + 7;
                }

                // Fallback: TimedText v3 (<p t="ms" d="ms"><s>...</s></p>) if server still returns srv3
                if (lines.Count == 0 && xml.IndexOf("<p ", StringComparison.Ordinal) >= 0)
                {
                    int pPos = 0;
                    while (pPos < xml.Length)
                    {
                        int pStart = xml.IndexOf("<p ", pPos);
                        if (pStart < 0) break;

                        int pContentStart = xml.IndexOf(">", pStart);
                        if (pContentStart < 0) break;
                        pContentStart++;

                        int pContentEnd = xml.IndexOf("</p>", pContentStart);
                        if (pContentEnd < 0) break;

                        int tAttr = xml.IndexOf("t=\"", pStart);
                        if (tAttr >= 0 && tAttr < pContentStart)
                        {
                            int tBegin = tAttr + 3;
                            int tEnd = xml.IndexOf("\"", tBegin);
                            if (tEnd > tBegin && tEnd < pContentStart)
                            {
                                double startMs;
                                string tStr = xml.Substring(tBegin, tEnd - tBegin);
                                if (double.TryParse(tStr, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out startMs))
                                {
                                    string rawInner = xml.Substring(pContentStart, pContentEnd - pContentStart);
                                    string stripped = StripSimpleXmlTags(rawInner);
                                    string trimmed = DecodeCaptionEntities(stripped).Trim();
                                    if (!string.IsNullOrWhiteSpace(trimmed))
                                    {
                                        lines.Add(new LyricLine
                                        {
                                            Time = TimeSpan.FromMilliseconds(startMs),
                                            Text = trimmed,
                                            FontSize = 22
                                        });
                                    }
                                }
                            }
                        }

                        pPos = pContentEnd + 4;
                    }
                }
            }
            catch { }
            return lines;
        }

        private static string DecodeCaptionEntities(string content)
        {
            if (string.IsNullOrEmpty(content)) return "";
            return content.Replace("&amp;", "&")
                          .Replace("&lt;", "<")
                          .Replace("&gt;", ">")
                          .Replace("&quot;", "\"")
                          .Replace("&#39;", "'")
                          .Replace("&apos;", "'")
                          .Replace("\r", "")
                          .Replace("\n", " ");
        }

        private static string StripSimpleXmlTags(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.IndexOf('<') < 0) return raw;
            var sb = new StringBuilder(raw.Length);
            bool inTag = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>') { inTag = false; continue; }
                if (!inTag) sb.Append(ch);
            }
            return sb.ToString();
        }
        /// <summary>
        /// Get video metadata (title, author, thumbnail) via InnerTube player.
        /// Uses ANDROID_VR client with videoDetails field for lightweight response.
        /// </summary>
        public static async Task<Tuple<string, string, string, bool, string>> GetVideoMetadataAsync(string videoId)
        {
            try
            {
                string vd = await GetVisitorDataAsync();
                var metaClient = new JObject
                {
                    ["clientName"] = "ANDROID_VR",
                    ["clientVersion"] = "1.60.19",
                    ["deviceMake"] = "Oculus",
                    ["deviceModel"] = "Quest 3",
                    ["osName"] = "ANDROID",
                    ["osVersion"] = "12L",
                    ["platform"] = "MOBILE",
                    ["clientScreen"] = 0,
                    ["hl"] = "en",
                    ["gl"] = "US"
                };
                if (!string.IsNullOrEmpty(vd)) metaClient["visitorData"] = vd;
                string requestBody = new JObject
                {
                    ["contentCheckOk"] = true,
                    ["context"] = new JObject { ["client"] = metaClient },
                    ["videoId"] = videoId
                }.ToString(Formatting.None);

                JObject data;
                using (var req = new HttpRequestMessage(HttpMethod.Post,
                    "https://www.youtube.com/youtubei/v1/player?key=AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI&prettyPrint=false&fields=videoDetails,microformat"))
                {
                    req.Content = new StringContent(requestBody, System.Text.Encoding.UTF8, "application/json");
                    req.Headers.TryAddWithoutValidation("User-Agent",
                        "com.google.android.youtube/20.49.37 (Linux; U; Android 11) gzip");

                    using (var resp = await _client.SendAsync(req))
                    {
                        if (!resp.IsSuccessStatusCode)
                            return new Tuple<string, string, string, bool, string>("", "", "", false, "");
                        string json = await resp.Content.ReadAsStringAsync();
                        data = JObject.Parse(json);
                    }
                }

                var details = data["videoDetails"];
                string title = details?["title"]?.ToString() ?? "";
                string author = details?["author"]?.ToString() ?? "";
                string channelId = details?["channelId"]?.ToString() ?? "";
                var thumbs = details?["thumbnail"]?["thumbnails"] as JArray;
                string thumbUrl = (thumbs != null && thumbs.Count > 0)
                    ? (thumbs.Last["url"]?.ToString() ?? thumbs.First["url"]?.ToString() ?? "")
                    : "";

                // Strict filter: only YouTube Music audio tracks (ATV)
                // MUSIC_VIDEO_TYPE_ATV = official audio track (song on YouTube Music)
                // Rejects: OMV (music videos), UGC (user content), regular YouTube videos
                bool isMusic = false;
                string musicVideoType = details?["musicVideoType"]?.ToString() ?? "";
                if (musicVideoType == "MUSIC_VIDEO_TYPE_ATV")
                    isMusic = true;

                // Also accept Topic channel tracks (auto-generated YouTube Music content)
                if (!isMusic)
                {
                    string ch = author ?? "";
                    if (ch.EndsWith(" - Topic") || ch.EndsWith(" - Chủ đề"))
                        isMusic = true;
                }

                // If thumbUrl is a YouTube video thumbnail (16:9), fetch true 1:1 square album art from YTM
                if (isMusic && !string.IsNullOrEmpty(title) && (thumbUrl.Contains("i.ytimg.com") || !thumbUrl.Contains("googleusercontent.com")))
                {
                    string squareArt = await GetSquareArtworkForTrackAsync(title, author, thumbUrl);
                    if (!string.IsNullOrEmpty(squareArt) && squareArt.Contains("googleusercontent.com"))
                    {
                        thumbUrl = squareArt;
                    }
                }

                return new Tuple<string, string, string, bool, string>(title, author, thumbUrl, isMusic, channelId);
            }
            catch
            {
                return new Tuple<string, string, string, bool, string>("", "", "", false, "");
            }
        }

        /// <summary>
        /// Fetch canonical English (hl=en, gl=US) title and author for a videoId when the active YouTube content
        /// language returned localized/auto-translated words that failed track matching.
        /// </summary>
        public static async Task<Tuple<string, string>> GetCanonicalVideoTitleAndAuthorAsync(string videoId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(videoId)
                || videoId.StartsWith("LOCAL:", StringComparison.Ordinal)
                || videoId.StartsWith("CHANNEL:", StringComparison.Ordinal)
                || videoId.StartsWith("PLAYLIST:", StringComparison.Ordinal)
                || videoId.StartsWith("ALBUM:", StringComparison.Ordinal))
            {
                return null;
            }

            try
            {
                string vd = await GetVisitorDataAsync().ConfigureAwait(false);
                var metaClient = new JObject
                {
                    ["clientName"] = "ANDROID_VR",
                    ["clientVersion"] = "1.60.19",
                    ["deviceMake"] = "Oculus",
                    ["deviceModel"] = "Quest 3",
                    ["osName"] = "ANDROID",
                    ["osVersion"] = "12L",
                    ["platform"] = "MOBILE",
                    ["clientScreen"] = 0,
                    ["hl"] = "en",
                    ["gl"] = "US"
                };
                if (!string.IsNullOrEmpty(vd)) metaClient["visitorData"] = vd;

                string requestBody = new JObject
                {
                    ["contentCheckOk"] = true,
                    ["context"] = new JObject { ["client"] = metaClient },
                    ["videoId"] = videoId
                }.ToString(Formatting.None);

                string endpointUrl = "https://www.youtube.com/youtubei/v1/player?key=AIzaSyDSXy9qVx1CzG2S7hYy7G-F6-HQ8_kB4vI&prettyPrint=false&fields=videoDetails";
                var resolved = await Services.SecureDnsResolver.RewriteUrlAsync(endpointUrl).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                using (var req = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(resolved.Url)))
                using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeoutCts.CancelAfter(6000);
                    if (resolved.WasResolved && !string.IsNullOrEmpty(resolved.OriginalHost))
                    {
                        req.Headers.Host = new Windows.Networking.HostName(resolved.OriginalHost);
                    }
                    req.Content = new Windows.Web.Http.HttpStringContent(requestBody, Windows.Storage.Streams.UnicodeEncoding.Utf8, "application/json");
                    req.Headers.TryAppendWithoutValidation("User-Agent", "com.google.android.youtube/20.49.37 (Linux; U; Android 11) gzip");
                    req.Headers.TryAppendWithoutValidation("Accept-Language", "en-US,en");

                    var httpClient = resolved.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                    using (var resp = await httpClient.SendRequestAsync(req, Windows.Web.Http.HttpCompletionOption.ResponseHeadersRead).AsTask(timeoutCts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        using (var iStream = await resp.Content.ReadAsInputStreamAsync().AsTask(timeoutCts.Token).ConfigureAwait(false))
                        using (var netStream = iStream.AsStreamForRead())
                        using (var sr = new StreamReader(netStream))
                        using (var jr = new JsonTextReader(sr))
                        {
                            var data = JObject.Load(jr);
                            var details = data["videoDetails"];
                            string title = details?["title"]?.ToString() ?? "";
                            string author = details?["author"]?.ToString() ?? "";
                            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(author)) return null;
                            return Tuple.Create(title, author);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Search YouTube Music for genuine 1:1 square album art (googleusercontent.com).
        /// </summary>
        public static async Task<string> GetSquareArtworkForTrackAsync(string title, string artist, string fallbackUrl = "")
        {
            if (string.IsNullOrEmpty(title)) return fallbackUrl;

            try
            {
                string query = string.IsNullOrEmpty(artist) ? title : (title + " " + artist);
                var bodyObj = new JObject
                {
                    ["context"] = new JObject
                    {
                        ["client"] = new JObject
                        {
                            ["clientName"] = "WEB_REMIX",
                            ["clientVersion"] = "1.20241016.01.00",
                            ["hl"] = CurrentLanguage,
                            ["gl"] = CurrentRegion
                        }
                    },
                    ["query"] = query
                };

                using (var req = new HttpRequestMessage(HttpMethod.Post, "https://music.youtube.com/youtubei/v1/search?prettyPrint=false"))
                {
                    req.Content = new StringContent(bodyObj.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                    req.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0.0.0 Safari/537.36");
                    req.Headers.Add("Origin", "https://music.youtube.com");
                    req.Headers.Add("Referer", "https://music.youtube.com/");

                    using (var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return fallbackUrl;
                        using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var sr = new StreamReader(stream, Encoding.UTF8))
                        using (var jr = new JsonTextReader(sr))
                        {
                            while (jr.Read())
                            {
                                if (jr.TokenType == JsonToken.String)
                                {
                                    string u = jr.Value as string;
                                    if (!string.IsNullOrEmpty(u) && u.IndexOf("googleusercontent.com", StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        int eq = u.LastIndexOf('=');
                                        return (eq > 0 ? u.Substring(0, eq) : u) + "=w480-h480-l90-rj";
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            return fallbackUrl;
        }

        /// <summary>
        /// Fetch algorithmic radio tracks for a video from YouTube Music /next endpoint.
        /// </summary>
        public static async Task<List<YouTubeTrack>> GetRadioTracksAsync(string videoId)
        {
            var list = new List<YouTubeTrack>();
            if (string.IsNullOrEmpty(videoId) || videoId.StartsWith("LOCAL:")) return list;

            try
            {
                string vd = await GetVisitorDataAsync().ConfigureAwait(false);
                var body = new JObject
                {
                    ["context"] = BuildMusicContext(vd),
                    ["videoId"] = videoId,
                    ["playlistId"] = "RDAMVM" + videoId,
                    ["isAudioOnly"] = true
                };

                string apiUrl = "https://music.youtube.com/youtubei/v1/next?prettyPrint=false";
                var data = await PostInnerTubeAsync(apiUrl, body, true).ConfigureAwait(false);
                ParseNextPlaylistPanelTracks(data, list);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InnerTube] GetRadioTracksAsync error: " + ex.Message);
            }

            return list;
        }

        /// <summary>
        /// Fetch tracks for an arbitrary radio/mix playlistId (such as Radio Builder `RDAT...` IDs)
        /// via `/next` when `/browse VL...` has no browse page (for example genre-only radios).
        /// </summary>
        public static async Task<List<YouTubeTrack>> GetRadioTracksByPlaylistIdAsync(string radioPlaylistId, int targetTrackCount = 45)
        {
            var list = new List<YouTubeTrack>();
            if (string.IsNullOrEmpty(radioPlaylistId)) return list;

            try
            {
                string vd = await GetVisitorDataAsync().ConfigureAwait(false);
                string apiUrl = "https://music.youtube.com/youtubei/v1/next?prettyPrint=false";
                string continuation = null;

                for (int page = 0; page < 3 && list.Count < targetTrackCount; page++)
                {
                    JObject data = null;
                    if (HasCookieAuth)
                    {
                        var extra = new JObject { ["playlistId"] = radioPlaylistId, ["isAudioOnly"] = true };
                        if (!string.IsNullOrEmpty(continuation)) extra["continuation"] = continuation;
                        try
                        {
                            data = await CookieInnerTubePostAsync("next", extra, "WEB_REMIX", "1.20260304.03.00").ConfigureAwait(false);
                        }
                        catch { data = null; }
                        if (data != null && (data["_error"] != null || data["error"] != null))
                        {
                            data = null;
                        }
                    }

                    if (data == null)
                    {
                        var body = new JObject
                        {
                            ["context"] = BuildMusicContext(vd),
                            ["playlistId"] = radioPlaylistId,
                            ["isAudioOnly"] = true
                        };
                        if (!string.IsNullOrEmpty(continuation)) body["continuation"] = continuation;
                        data = await PostInnerTubeAsync(apiUrl, body, true).ConfigureAwait(false);
                    }

                    if (data == null) break;
                    int before = list.Count;
                    ParseNextPlaylistPanelTracks(data, list);
                    continuation = data.SelectToken("$..playlistPanelRenderer.continuations[0].nextRadioContinuationData.continuation")?.ToString()
                                ?? data.SelectToken("$..playlistPanelRenderer.continuations[0].nextContinuationData.continuation")?.ToString();
                    if (string.IsNullOrEmpty(continuation) || list.Count == before) break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InnerTube] GetRadioTracksByPlaylistIdAsync error: " + ex.Message);
            }

            return list;
        }

        private static void ParseNextPlaylistPanelTracks(JObject data, List<YouTubeTrack> list)
        {
            if (data == null || list == null) return;

            var items = data.SelectToken("$..playlistPanelRenderer.contents") as JArray;
            if (items == null) return;

            foreach (var item in items)
            {
                var renderer = item["playlistPanelVideoRenderer"];
                if (renderer == null) continue;

                string vid = renderer["videoId"]?.ToString();
                string title = renderer.SelectToken("title.runs[0].text")?.ToString()
                            ?? renderer.SelectToken("title.simpleText")?.ToString() ?? "";

                string artist = "";
                var bylineRuns = renderer.SelectToken("shortBylineText.runs") as JArray
                             ?? renderer.SelectToken("longBylineText.runs") as JArray;
                if (bylineRuns != null && bylineRuns.Count > 0)
                {
                    var artistList = new List<string>();
                    foreach (var run in bylineRuns)
                    {
                        string text = run["text"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(text) && text != " • " && !text.Contains("views") && !text.Contains("likes"))
                        {
                            artistList.Add(text.Trim());
                        }
                    }
                    artist = artistList.Count > 0 ? string.Join(", ", artistList) : bylineRuns[0]["text"]?.ToString() ?? "";
                }
                else
                {
                    artist = renderer.SelectToken("shortBylineText.simpleText")?.ToString()
                          ?? renderer.SelectToken("longBylineText.simpleText")?.ToString() ?? "";
                }

                string thumb = "";
                var thumbs = renderer.SelectToken("thumbnail.thumbnails") as JArray;
                if (thumbs != null && thumbs.Count > 0)
                {
                    thumb = thumbs[thumbs.Count - 1]["url"]?.ToString() ?? "";
                }

                if (!string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(title))
                {
                    list.Add(new YouTubeTrack
                    {
                        VideoId = vid,
                        Title = title,
                        ChannelName = string.IsNullOrEmpty(artist) ? "Unknown Artist" : artist,
                        ThumbnailUrl = thumb
                    });
                }
            }
        }

        /// <summary>
        /// Retrieves song credits (Performed by, Written by, Produced by, Source) and detailed metadata.
        /// </summary>
        public static async Task<SongCredits> GetSongCreditsAsync(string videoId, string title, string artist, string creditsBrowseId = null, string albumName = null)
        {
            var credits = new SongCredits
            {
                Title = title ?? "",
                Artist = artist ?? "",
                Album = !string.IsNullOrEmpty(albumName) ? albumName : "Single / Album",
                HasCredits = false
            };

            if (string.IsNullOrEmpty(videoId) || videoId.StartsWith("LOCAL:"))
            {
                credits.AudioFormat = "Local Audio File";
                return credits;
            }

            try
            {
                // 1. If creditsBrowseId is missing, try to search for the track to obtain its MPTC browseId
                if (string.IsNullOrEmpty(creditsBrowseId))
                {
                    try
                    {
                        string q = string.IsNullOrEmpty(artist) ? title : (title + " " + artist);
                        string vd = await GetVisitorDataAsync();
                        var searchBody = new JObject
                        {
                            ["context"] = BuildMusicContext(vd),
                            ["query"] = q
                        };
                        var searchData = await PostInnerTubeAsync("https://music.youtube.com/youtubei/v1/search?prettyPrint=false", searchBody, true);
                        var allItems = searchData?.SelectTokens("$..musicResponsiveListItemRenderer");
                        if (allItems != null)
                        {
                            foreach (var item in allItems)
                            {
                                var menuItems = item["menu"]?["menuRenderer"]?["items"];
                                if (menuItems != null)
                                {
                                    foreach (var mi in menuItems)
                                    {
                                        string bId = mi["menuNavigationItemRenderer"]?["navigationEndpoint"]?["browseEndpoint"]?["browseId"]?.ToString();
                                        if (!string.IsNullOrEmpty(bId) && bId.StartsWith("MPTC"))
                                        {
                                            creditsBrowseId = bId;
                                            break;
                                        }
                                    }
                                }
                                if (!string.IsNullOrEmpty(creditsBrowseId)) break;
                            }
                        }
                    }
                    catch { }
                }

                // 2. If we have a creditsBrowseId (MPTC...), fetch the official song credits dialog
                if (!string.IsNullOrEmpty(creditsBrowseId))
                {
                    try
                    {
                        string vd = await GetVisitorDataAsync();
                        var browseBody = new JObject
                        {
                            ["context"] = BuildMusicContext(vd),
                            ["browseId"] = creditsBrowseId
                        };
                        var browseData = await PostInnerTubeAsync("https://music.youtube.com/youtubei/v1/browse?prettyPrint=false", browseBody, true);
                        var sections = browseData?.SelectTokens("$..dismissableDialogContentSectionRenderer");
                        if (sections != null)
                        {
                            foreach (var sec in sections)
                            {
                                string secTitle = sec["title"]?["runs"]?[0]?["text"]?.ToString() ?? "";
                                var subRuns = sec["subtitle"]?["runs"];
                                string secContent = "";
                                if (subRuns != null)
                                {
                                    foreach (var r in subRuns)
                                    {
                                        secContent += r["text"]?.ToString();
                                    }
                                }
                                secContent = secContent.Trim();

                                if (secTitle.IndexOf("Performed", StringComparison.OrdinalIgnoreCase) >= 0)
                                    credits.PerformedBy = secContent;
                                else if (secTitle.IndexOf("Written", StringComparison.OrdinalIgnoreCase) >= 0)
                                    credits.WrittenBy = secContent;
                                else if (secTitle.IndexOf("Produced", StringComparison.OrdinalIgnoreCase) >= 0)
                                    credits.ProducedBy = secContent;
                                else if (secTitle.IndexOf("Source", StringComparison.OrdinalIgnoreCase) >= 0 || secTitle.IndexOf("Provided", StringComparison.OrdinalIgnoreCase) >= 0)
                                    credits.ProvidedBy = secContent;
                            }
                        }
                        if (!string.IsNullOrEmpty(credits.PerformedBy) || !string.IsNullOrEmpty(credits.WrittenBy) || !string.IsNullOrEmpty(credits.ProvidedBy))
                        {
                            credits.HasCredits = true;
                        }
                    }
                    catch { }
                }

                // 3. Supplement with video details (Plays / Views, Publish Date, Format)
                try
                {
                    string vd = await GetVisitorDataAsync();
                    var creditClient = new JObject
                    {
                        ["clientName"] = "WEB_REMIX",
                        ["clientVersion"] = "1.20260304.03.00",
                        ["hl"] = "en",
                        ["gl"] = "US"
                    };
                    if (!string.IsNullOrEmpty(vd)) creditClient["visitorData"] = vd;
                    string reqBody = new JObject
                    {
                        ["contentCheckOk"] = true,
                        ["context"] = new JObject { ["client"] = creditClient },
                        ["videoId"] = videoId
                    }.ToString(Formatting.None);
                    using (var req = new HttpRequestMessage(HttpMethod.Post, "https://music.youtube.com/youtubei/v1/player?prettyPrint=false&fields=videoDetails,microformat"))
                    {
                        req.Content = new StringContent(reqBody, Encoding.UTF8, "application/json");
                        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:128.0) Gecko/20100101 Firefox/128.0");
                        req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");

                        using (var resp = await _client.SendAsync(req))
                        {
                        if (resp.IsSuccessStatusCode)
                        {
                            string json = await resp.Content.ReadAsStringAsync();
                            var data = JObject.Parse(json);
                            var details = data["videoDetails"];
                            if (details != null)
                            {
                                string vc = details["viewCount"]?.ToString();
                                if (!string.IsNullOrEmpty(vc))
                                {
                                    long viewNum;
                                    if (long.TryParse(vc, out viewNum))
                                    {
                                        if (viewNum >= 1000000000)
                                            credits.ViewCount = (viewNum / 1000000000.0).ToString("0.#") + "B plays";
                                        else if (viewNum >= 1000000)
                                            credits.ViewCount = (viewNum / 1000000.0).ToString("0.#") + "M plays";
                                        else if (viewNum >= 1000)
                                            credits.ViewCount = (viewNum / 1000.0).ToString("0.#") + "K plays";
                                        else
                                            credits.ViewCount = viewNum.ToString("N0") + " plays";
                                    }
                                }

                                string pubDate = data["microformat"]?["microformatDataRenderer"]?["publishDate"]?.ToString()
                                    ?? data["microformat"]?["microformatDataRenderer"]?["uploadDate"]?.ToString();
                                if (!string.IsNullOrEmpty(pubDate))
                                {
                                    DateTime dt;
                                    if (DateTime.TryParse(pubDate, out dt))
                                    {
                                        credits.PublishDate = dt.ToString("MMM d, yyyy");
                                    }
                                    else
                                    {
                                        credits.PublishDate = pubDate;
                                    }
                                }

                                if (string.IsNullOrEmpty(credits.PerformedBy))
                                {
                                    credits.PerformedBy = details["author"]?.ToString() ?? artist;
                                }
                            }
                        }
                        }
                    }
                }
                catch { }

                credits.AudioFormat = "Opus / AAC 128-256 kbps";
            }
            catch { }

            return credits;
        }
        // ==========================================
        // REAL COMMENTS SNIPPET (ANDROID CLIENT)
        // ==========================================
        public class CommentSnippetResult
        {
            public string CommentCountText { get; set; }
            public string Author { get; set; }
            public string Text { get; set; }
        }

        private static readonly Dictionary<string, CommentSnippetResult> _commentSnippetCache = new Dictionary<string, CommentSnippetResult>();

        private static void CacheCommentSnippet(string videoId, CommentSnippetResult result)
        {
            if (string.IsNullOrEmpty(videoId) || result == null) return;
            lock (_commentSnippetCache)
            {
                if (_commentSnippetCache.Count >= 100)
                {
                    _commentSnippetCache.Clear();
                }
                _commentSnippetCache[videoId] = result;
            }
        }

        public static async Task<CommentSnippetResult> GetTopCommentSnippetAsync(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return null;

            lock (_commentSnippetCache)
            {
                if (_commentSnippetCache.ContainsKey(videoId))
                    return _commentSnippetCache[videoId];
            }

            try
            {
                var body = new JObject
                {
                    ["context"] = new JObject
                    {
                        ["client"] = new JObject
                        {
                            ["clientName"] = "ANDROID",
                            ["clientVersion"] = "19.09.37",
                            ["hl"] = CurrentLanguage ?? "en",
                            ["gl"] = CurrentRegion ?? "US"
                        }
                    },
                    ["videoId"] = videoId
                };

                string countText = null;
                string continuationToken = null;

                var data = await PostWinrtJsonAsync("https://www.youtube.com/youtubei/v1/next?prettyPrint=false", body, "com.google.android.youtube/19.09.37").ConfigureAwait(false);
                if (data == null) return null;
                var panels = data["engagementPanels"];
                if (panels != null)
                {
                    foreach (var p in panels)
                    {
                        var r = p["engagementPanelSectionListRenderer"];
                        if (r != null && r["panelIdentifier"] != null && r["panelIdentifier"].ToString().IndexOf("comments", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            countText = r["header"]?["engagementPanelTitleHeaderRenderer"]?["contextualInfo"]?["runs"]?[0]?["text"]?.ToString();
                            var content = r["content"]?["sectionListRenderer"];
                            if (content != null)
                            {
                                var secs = content["contents"];
                                if (secs != null)
                                {
                                    foreach (var c in secs)
                                    {
                                        var itemSec = c["itemSectionRenderer"]?["contents"];
                                        if (itemSec != null)
                                        {
                                            foreach (var ic in itemSec)
                                            {
                                                var cont = ic["continuationItemRenderer"];
                                                if (cont != null)
                                                {
                                                    continuationToken = cont["continuationEndpoint"]?["continuationCommand"]?["token"]?.ToString();
                                                    break;
                                                }
                                            }
                                        }
                                        if (!string.IsNullOrEmpty(continuationToken)) break;
                                    }
                                }
                            }
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(continuationToken))
                {
                    if (!string.IsNullOrEmpty(countText))
                    {
                        var fallback = new CommentSnippetResult { CommentCountText = countText, Author = "", Text = "" };
                        CacheCommentSnippet(videoId, fallback);
                        return fallback;
                    }
                    return null;
                }

                // 2. Fetch top comment using continuation token
                var bodyCont = new JObject
                {
                    ["context"] = new JObject
                    {
                        ["client"] = new JObject
                        {
                            ["clientName"] = "ANDROID",
                            ["clientVersion"] = "19.09.37",
                            ["hl"] = CurrentLanguage ?? "en",
                            ["gl"] = CurrentRegion ?? "US"
                        }
                    },
                    ["continuation"] = continuationToken
                };

                var dataCont = await PostWinrtJsonAsync("https://www.youtube.com/youtubei/v1/next?prettyPrint=false", bodyCont, "com.google.android.youtube/19.09.37").ConfigureAwait(false);
                if (dataCont == null) return null;
                string author = "";
                string topText = "";
                var endpoints = dataCont["onResponseReceivedEndpoints"];
                        if (endpoints != null)
                        {
                            foreach (var ep in endpoints)
                            {
                                var items = ep["reloadContinuationItemsCommand"]?["continuationItems"]
                                         ?? ep["appendContinuationItemsAction"]?["continuationItems"];
                                if (items != null)
                                {
                                    foreach (var it in items)
                                    {
                                        var comm = it["commentThreadRenderer"]?["comment"]?["commentRenderer"];
                                        if (comm != null)
                                        {
                                            author = comm["authorText"]?["simpleText"]?.ToString() ?? "";
                                            var contentRuns = comm["contentText"]?["runs"];
                                            if (contentRuns != null)
                                            {
                                                var sb = new System.Text.StringBuilder();
                                                foreach (var run in contentRuns)
                                                {
                                                    sb.Append(run["text"]?.ToString() ?? "");
                                                }
                                                topText = sb.ToString();
                                            }
                                            break;
                                        }
                                    }
                                }
                                if (!string.IsNullOrEmpty(topText)) break;
                            }
                        }

                if (!string.IsNullOrEmpty(topText) || !string.IsNullOrEmpty(countText))
                {
                    var result = new CommentSnippetResult
                    {
                        CommentCountText = countText,
                        Author = author,
                        Text = topText
                    };
                    CacheCommentSnippet(videoId, result);
                    return result;
                }
            }
            catch { }

            return null;
        }

        private static void CachePlaybackTrackingFromPlayerResponse(string videoId, string cpn, JObject data, string serverAbrUrl)
        {
            if (string.IsNullOrEmpty(videoId) || data == null) return;
            try
            {
                var tracking = data["playbackTracking"];
                if (tracking == null) return;

                string fexp = Services.PlaybackTrackingHelper.ExtractFexp(serverAbrUrl);
                string playbackRaw = tracking["videostatsPlaybackUrl"]?["baseUrl"]?.ToString();
                string watchtimeRaw = tracking["videostatsWatchtimeUrl"]?["baseUrl"]?.ToString();
                string atrRaw = tracking["atrUrl"]?["baseUrl"]?.ToString();

                var info = new Services.PlaybackTrackingInfo
                {
                    VideoId = videoId,
                    PlaybackUrl = Services.PlaybackTrackingHelper.NormalizeStatsUrl(playbackRaw, fexp),
                    WatchtimeUrl = Services.PlaybackTrackingHelper.NormalizeStatsUrl(watchtimeRaw, fexp),
                    AtrUrl = Services.PlaybackTrackingHelper.NormalizeStatsUrl(atrRaw, fexp),
                    Cpn = string.IsNullOrEmpty(cpn) ? Services.PlaybackTrackingHelper.GenerateCpn() : cpn
                };

                if (!info.IsValid) return;

                lock (_playbackTrackingLock)
                {
                    _cachedPlaybackTracking = info;
                }
            }
            catch { }
        }

        public static Services.PlaybackTrackingInfo GetCachedPlaybackTracking(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return null;
            lock (_playbackTrackingLock)
            {
                if (_cachedPlaybackTracking != null && string.Equals(_cachedPlaybackTracking.VideoId, videoId, StringComparison.Ordinal))
                {
                    return _cachedPlaybackTracking;
                }
                return null;
            }
        }

        public static void ClearCachedPlaybackTracking()
        {
            lock (_playbackTrackingLock)
            {
                _cachedPlaybackTracking = null;
            }
        }

        /// <summary>
        /// Fetch authenticated WEB_REMIX playbackTracking URLs (videostatsPlaybackUrl, videostatsWatchtimeUrl, atrUrl)
        /// for a videoId when the stream URL was resolved via an unauthenticated/mobile client.
        /// </summary>
        public static async Task<Services.PlaybackTrackingInfo> FetchPlaybackTrackingAsync(
            string videoId,
            string accessToken = null,
            string playlistId = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(videoId) || videoId.StartsWith("LOCAL:") || videoId.StartsWith("CHANNEL:") || videoId.StartsWith("PLAYLIST:"))
                return null;

            string cookie = _cookieString;
            string sapisid = _sapisid;
            bool useCookie = !string.IsNullOrEmpty(cookie) && !string.IsNullOrEmpty(sapisid);
            if (!useCookie && string.IsNullOrEmpty(accessToken))
                return null;

            try
            {
                string visitorData = await GetVisitorDataAsync().ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return null;

                string cpn = Services.PlaybackTrackingHelper.GenerateCpn();
                var clientObj = new JObject
                {
                    ["clientName"] = "WEB_REMIX",
                    ["clientVersion"] = "1.20260304.03.00",
                    ["hl"] = CurrentLanguage,
                    ["gl"] = CurrentRegion,
                    ["osName"] = "Windows",
                    ["osVersion"] = "10.0",
                    ["platform"] = "DESKTOP"
                };
                if (!string.IsNullOrEmpty(visitorData))
                {
                    clientObj["visitorData"] = visitorData;
                }

                var bodyObj = new JObject
                {
                    ["contentCheckOk"] = true,
                    ["racyCheckOk"] = true,
                    ["context"] = new JObject { ["client"] = clientObj },
                    ["videoId"] = videoId,
                    ["cpn"] = cpn,
                    ["playbackContext"] = new JObject
                    {
                        ["contentPlaybackContext"] = new JObject
                        {
                            ["signatureTimestamp"] = Services.PlaybackTrackingHelper.ComputeSignatureTimestamp(DateTime.UtcNow)
                        }
                    }
                };
                string cleanListId = Services.PlaybackTrackingHelper.ExtractTrackablePlaylistId(playlistId);
                if (!string.IsNullOrEmpty(cleanListId))
                {
                    bodyObj["playlistId"] = cleanListId;
                }

                string url = "https://music.youtube.com/youtubei/v1/player?key=AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30&prettyPrint=false&fields=playbackTracking,streamingData.serverAbrStreamingUrl";
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Content = new StringContent(bodyObj.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    req.Headers.TryAddWithoutValidation("X-Goog-Api-Format-Version", "1");
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
                    req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "67");
                    req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", "1.20260304.03.00");
                    req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
                    req.Headers.TryAddWithoutValidation("x-origin", "https://music.youtube.com");
                    req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");

                    if (useCookie)
                    {
                        req.Headers.TryAddWithoutValidation("Cookie", cookie);
                        req.Headers.TryAddWithoutValidation("Authorization", GenerateSAPISIDHash(sapisid, "https://music.youtube.com"));
                        AddIdentityHeaders(req);
                    }
                    else
                    {
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
                    }

                    using (var resp = await _authClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var sr = new StreamReader(netStream))
                        using (var jr = new JsonTextReader(sr))
                        {
                            var data = JObject.Load(jr);
                            string serverAbrUrl = data["streamingData"]?["serverAbrStreamingUrl"]?.ToString();
                            CachePlaybackTrackingFromPlayerResponse(videoId, cpn, data, serverAbrUrl);
                            return GetCachedPlaybackTracking(videoId);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Send a playback/watchtime/atr ping to YouTube Music stats endpoint (returns true on 2xx such as 204).
        /// </summary>
        public static async Task<bool> SendPlaybackStatsAsync(
            string url,
            bool usePost = false,
            string accessToken = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(url)) return false;

            string cookie = _cookieString;
            string sapisid = _sapisid;
            bool useCookie = !string.IsNullOrEmpty(cookie) && !string.IsNullOrEmpty(sapisid);
            if (!useCookie && string.IsNullOrEmpty(accessToken))
                return false;

            try
            {
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                string unixMs = ((long)(DateTime.UtcNow - epoch).TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);

                using (var req = new HttpRequestMessage(usePost ? HttpMethod.Post : HttpMethod.Get, url))
                {
                    if (usePost)
                    {
                        req.Content = new StringContent(string.Empty, Encoding.UTF8, "application/x-www-form-urlencoded");
                    }

                    req.Headers.TryAddWithoutValidation("X-Goog-Api-Format-Version", "1");
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
                    req.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "67");
                    req.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", "1.20260304.03.00");
                    req.Headers.TryAddWithoutValidation("X-Goog-Event-Time", unixMs);
                    req.Headers.TryAddWithoutValidation("X-Goog-Request-Time", unixMs);
                    req.Headers.TryAddWithoutValidation("Origin", "https://music.youtube.com");
                    req.Headers.TryAddWithoutValidation("x-origin", "https://music.youtube.com");
                    req.Headers.TryAddWithoutValidation("Referer", "https://music.youtube.com/");

                    if (useCookie)
                    {
                        req.Headers.TryAddWithoutValidation("Cookie", cookie);
                        req.Headers.TryAddWithoutValidation("Authorization", GenerateSAPISIDHash(sapisid, "https://music.youtube.com"));
                        AddIdentityHeaders(req);
                    }
                    else
                    {
                        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
                    }

                    using (var resp = await _authClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        return resp.IsSuccessStatusCode;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    public class CaptionTrack
    {
        public string BaseUrl { get; set; } = "";
        public string LanguageCode { get; set; } = "";
        public string LanguageName { get; set; } = "";
    }
}
