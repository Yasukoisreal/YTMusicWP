using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace YTMusicWP
{
    public static partial class InnerTubeClient
    {
        // ==========================================
        // COOKIE-BASED AUTH (SAPISIDHASH)
        // ==========================================
        private static string _cookieString = null;
        private static string _sapisid = null;

        public static bool HasCookieAuth => !string.IsNullOrEmpty(_cookieString) && !string.IsNullOrEmpty(_sapisid);

        public static void SetCookieAuth(string cookieString, string sapisid)
        {
            _cookieString = cookieString;
            _sapisid = sapisid;
        }

        public static void ClearCookieAuth()
        {
            _cookieString = null;
            _sapisid = null;
            SetCookieIdentity(0, null);
        }

        public static void LoadCookieAuthFromSettings()
        {
            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                if (settings.ContainsKey("GoogleCookieString") && settings.ContainsKey("GoogleSAPISID"))
                {
                    _cookieString = settings["GoogleCookieString"]?.ToString();
                    _sapisid = settings["GoogleSAPISID"]?.ToString();

                    // Which account / brand channel of that session is active (multi-account)
                    int authUser = 0;
                    if (settings.ContainsKey("GoogleAuthUser"))
                    {
                        object v = settings["GoogleAuthUser"];
                        if (v is int) authUser = (int)v; else int.TryParse(v?.ToString(), out authUser);
                    }
                    SetCookieIdentity(authUser, settings.ContainsKey("GooglePageId") ? settings["GooglePageId"]?.ToString() : null);
                }
            }
            catch { }
        }

        private static string ComputeSapisidDigest(string sapisid, long timestamp, string origin)
        {
            string input = timestamp + " " + sapisid + " " + origin;

            // SHA1 hash
            var provider = Windows.Security.Cryptography.Core.HashAlgorithmProvider.OpenAlgorithm(
                Windows.Security.Cryptography.Core.HashAlgorithmNames.Sha1);
            var buffer = Windows.Security.Cryptography.CryptographicBuffer.ConvertStringToBinary(
                input, Windows.Security.Cryptography.BinaryStringEncoding.Utf8);
            var hashBuffer = provider.HashData(buffer);
            return Windows.Security.Cryptography.CryptographicBuffer.EncodeToHexString(hashBuffer).ToLowerInvariant();
        }

        private static string GenerateSAPISIDHash(string sapisid, string origin = "https://music.youtube.com")
        {
            long timestamp = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            return "SAPISIDHASH " + timestamp + "_" + ComputeSapisidDigest(sapisid, timestamp, origin);
        }

        private static string BuildCookieAuthorizationHeader(string cookieString, string fallbackSapisid, string origin)
        {
            var tokens = Services.InnerTubeAuthRules.ExtractSapisidTokens(cookieString, fallbackSapisid);
            long timestamp = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

            var parts = new System.Collections.Generic.List<string>(3);
            if (!string.IsNullOrEmpty(tokens.Sapisid))
                parts.Add("SAPISIDHASH " + timestamp + "_" + ComputeSapisidDigest(tokens.Sapisid, timestamp, origin));
            if (!string.IsNullOrEmpty(tokens.Sapisid1P))
                parts.Add("SAPISID1PHASH " + timestamp + "_" + ComputeSapisidDigest(tokens.Sapisid1P, timestamp, origin));
            if (!string.IsNullOrEmpty(tokens.Sapisid3P))
                parts.Add("SAPISID3PHASH " + timestamp + "_" + ComputeSapisidDigest(tokens.Sapisid3P, timestamp, origin));

            if (parts.Count == 0 && !string.IsNullOrEmpty(fallbackSapisid))
                return "SAPISIDHASH " + timestamp + "_" + ComputeSapisidDigest(fallbackSapisid, timestamp, origin);

            return string.Join(" ", parts);
        }

        /// <summary>
        /// Cookie-based InnerTube POST request using SAPISIDHASH auth.
        /// This is the same approach SimpMusic uses - works perfectly with WEB_REMIX.
        /// </summary>
        public static async Task<JObject> CookieInnerTubePostAsync(string endpoint, JObject extraParams, string clientName = "WEB_REMIX", string clientVersion = "1.20260304.03.00")
        {
            string visitorData = await GetVisitorDataAsync().ConfigureAwait(false);
            var clientObj = new JObject
            {
                ["clientName"] = clientName,
                ["clientVersion"] = clientVersion,
                ["hl"] = CurrentLanguage,
                ["gl"] = CurrentRegion,
                ["userAgent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36"
            };
            if (!string.IsNullOrEmpty(visitorData))
                clientObj["visitorData"] = visitorData;

            var body = new JObject
            {
                ["context"] = new JObject { ["client"] = clientObj }
            };
            foreach (var prop in extraParams.Properties())
                body[prop.Name] = prop.Value;

            string cookie = _cookieString;
            string sapisid = _sapisid;
            if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(sapisid))
                return new JObject { ["_error"] = -1, ["_message"] = "Not authenticated" };

            string apiKey = "AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30";
            string url = $"https://music.youtube.com/youtubei/v1/{endpoint}?key={apiKey}&prettyPrint=false";
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    request.Content = new StringContent(body.ToString(Formatting.None), System.Text.Encoding.UTF8, "application/json");

                    // Headers matching SimpMusic's WEB_REMIX approach
                    request.Headers.Add("X-Goog-Api-Format-Version", "1");
                    request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", GetClientNameHeader(clientName));
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", clientVersion);
                    if (!string.IsNullOrEmpty(CurrentLanguage))
                    {
                        request.Headers.Add("Accept-Language", CurrentLanguage);
                    }
                    request.Headers.Add("Origin", "https://music.youtube.com");
                    request.Headers.TryAddWithoutValidation("x-origin", "https://music.youtube.com");
                    request.Headers.Add("Referer", "https://music.youtube.com/");
                    AddIdentityHeaders(request);

                    // Cookie + SAPISIDHASH auth
                    request.Headers.TryAddWithoutValidation("Cookie", cookie);
                    request.Headers.TryAddWithoutValidation("Authorization", BuildCookieAuthorizationHeader(cookie, sapisid, "https://music.youtube.com"));

                    using (var response = await _authClient.SendAsync(request).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string resultJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            return new JObject { ["_error"] = (int)response.StatusCode, ["_body"] = resultJson.Length > 100 ? resultJson.Substring(0, 100) : resultJson };
                        }

                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream))
                        using (var jsonReader = new JsonTextReader(reader))
                        {
                            var parsed = JObject.Load(jsonReader);
                            LogSignedInState(endpoint, parsed);
                            return parsed;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[InnerTubeAuth] CookieInnerTubePostAsync error: " + ex.Message);
                return new JObject { ["_error"] = -1, ["_message"] = ex.Message };
            }
        }

        private static string GetClientNameHeader(string clientName)
        {
            switch (clientName)
            {
                case "WEB_REMIX": return "67";
                case "WEB": return "1";
                case "TVHTML5": return "7";
                case "ANDROID": return "3";
                case "ANDROID_MUSIC": return "21";
                default: return "67";
            }
        }

        /// <summary>
        /// Authenticated InnerTube POST request using Cookie SAPISIDHASH (preferred) or OAuth Bearer Token.
        /// Defaults to TVHTML5 client for OAuth fallback, or WEB_REMIX for Cookie auth.
        /// </summary>
        public static async Task<JObject> AuthInnerTubePostAsync(string endpoint, JObject extraParams, string accessToken, string clientName = "TVHTML5", string clientVersion = "7.20250312.16.00", string domain = "music.youtube.com")
        {
            string visitorData = await GetVisitorDataAsync().ConfigureAwait(false);
            var clientObj = new JObject
            {
                ["clientName"] = clientName,
                ["clientVersion"] = clientVersion,
                ["hl"] = CurrentLanguage,
                ["gl"] = CurrentRegion
            };
            if (clientName == "WEB_REMIX" || clientName == "WEB")
            {
                clientObj["osName"] = "Windows";
                clientObj["osVersion"] = "10.0";
                clientObj["platform"] = "DESKTOP";
            }
            if (clientName == "ANDROID_MUSIC")
            {
                clientObj["osName"] = "Android";
                clientObj["osVersion"] = "12";
                clientObj["androidSdkVersion"] = 31;
            }
            if (!string.IsNullOrEmpty(visitorData))
                clientObj["visitorData"] = visitorData;

            var body = new JObject
            {
                ["context"] = new JObject { ["client"] = clientObj }
            };
            foreach (var prop in extraParams.Properties())
                body[prop.Name] = prop.Value;

            string targetDomain = string.IsNullOrEmpty(domain) ? "music.youtube.com" : domain;
            string origin = "https://" + targetDomain;
            string apiKey = Services.InnerTubeAuthRules.GetApiKeyForClient(clientName);
            string url = $"https://{targetDomain}/youtubei/v1/{endpoint}?key={apiKey}&prettyPrint=false";
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    string effectiveClientName = clientName;
                    string effectiveClientVersion = clientVersion;

                    // Cookie auth is prioritized over OAuth Bearer when available (TVHTML5 OAuth is blocked on WEB_REMIX endpoints).
                    // Keep explicit WEB client requests intact (used for main YouTube actions such as Watch Later "WL").
                    string cookie = _cookieString;
                    string sapisid = _sapisid;
                    if (!string.IsNullOrEmpty(cookie) && !string.IsNullOrEmpty(sapisid))
                    {
                        if (clientName != "WEB_REMIX" && clientName != "WEB")
                        {
                            effectiveClientName = "WEB_REMIX";
                            effectiveClientVersion = Services.InnerTubeAuthRules.WebRemixClientVersion;
                            clientObj["clientName"] = effectiveClientName;
                            clientObj["clientVersion"] = effectiveClientVersion;
                            clientObj["osName"] = "Windows";
                            clientObj["osVersion"] = "10.0";
                            clientObj["platform"] = "DESKTOP";

                            apiKey = Services.InnerTubeAuthRules.GetApiKeyForClient(effectiveClientName);
                            request.RequestUri = new Uri($"https://{targetDomain}/youtubei/v1/{endpoint}?key={apiKey}&prettyPrint=false");
                        }

                        request.Content = new StringContent(body.ToString(Formatting.None), System.Text.Encoding.UTF8, "application/json");
                        request.Headers.TryAddWithoutValidation("Cookie", cookie);
                        request.Headers.TryAddWithoutValidation("Authorization", BuildCookieAuthorizationHeader(cookie, sapisid, origin));
                        AddIdentityHeaders(request);
                    }
                    else
                    {
                        request.Content = new StringContent(body.ToString(Formatting.None), System.Text.Encoding.UTF8, "application/json");
                        if (!string.IsNullOrEmpty(accessToken))
                        {
                            request.Headers.Add("Authorization", "Bearer " + accessToken);
                        }
                    }

                    // Required headers for standard API calls
                    request.Headers.TryAddWithoutValidation("X-Goog-Api-Format-Version", "1");
                    request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", GetClientNameHeader(effectiveClientName));
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", effectiveClientVersion);
                    if (!string.IsNullOrEmpty(CurrentLanguage))
                    {
                        request.Headers.TryAddWithoutValidation("Accept-Language", CurrentLanguage);
                    }
                    request.Headers.TryAddWithoutValidation("Origin", origin);
                    request.Headers.TryAddWithoutValidation("x-origin", origin);
                    request.Headers.TryAddWithoutValidation("Referer", origin + "/");

                    using (var response = await _authClient.SendAsync(request).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string resultJson = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            return new JObject { ["_error"] = (int)response.StatusCode, ["_body"] = resultJson.Length > 100 ? resultJson.Substring(0, 100) : resultJson };
                        }

                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream))
                        using (var jsonReader = new JsonTextReader(reader))
                        {
                            var parsed = JObject.Load(jsonReader);
                            LogSignedInState(endpoint, parsed);
                            return parsed;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[InnerTubeAuth] AuthInnerTubePostAsync error: " + ex.Message);
                return new JObject { ["_error"] = -1, ["_message"] = ex.Message };
            }
        }
    }
}
