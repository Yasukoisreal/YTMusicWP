using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace YTMusicWP.Services.SpotifyCanvas
{
    /// <summary>
    /// Fetches Spotify Canvas (.cnvs.mp4) vertical/looping videos directly from the device's IP
    /// using BouncyCastle TLS 1.2 for endpoints whose ciphers WP8.1 SChannel rejects.
    /// Flow matches SimpMusic: secretDict.json -> server-time + TOTP -> /api/token ->
    /// clienttoken -> Pathfinder searchTracks -> spclient /canvaz-cache/v0/canvases (protobuf).
    /// </summary>
    public static class SpotifyCanvasService
    {
        private const string SpDcSettingKey = "SpotifySpDc";
        private const string CanvasEnabledKey = "SpotifyCanvasEnabled";
        private const string PriorityKey = "SpotifyCanvasFirst";
        private const string AccessTokenKey = "SpotifyAccessToken";
        private const string AccessTokenExpKey = "SpotifyAccessTokenExpMs";
        private const string ClientTokenKey = "SpotifyClientToken";
        private const string ClientTokenExpKey = "SpotifyClientTokenExpSec";
        private const string CacheFileName = "spotify_canvas_cache_v3.json";
        private const string TempPrefix = "temp_canvas_";
        private const int MaxCacheEntries = 400;
        private const int MaxTempCanvasFiles = 2;

        private const string SecretDictUrl = "https://raw.githubusercontent.com/xyloflake/spot-secrets-go/refs/heads/main/secrets/secretDict.json";
        private const string ServerTimeUrl = "https://open.spotify.com/api/server-time";
        private const string TokenBaseUrl = "https://open.spotify.com/api/token";
        private const string ClientTokenUrl = "https://clienttoken.spotify.com/v1/clienttoken";
        private const string SearchTracksBaseUrl = "https://api-partner.spotify.com/pathfinder/v1/query";
        private const string SearchTracksSha256 = "bc1ca2fcd0ba1013a0fc88e6cc4f190af501851e3dafd3e1ef85840297694428";
        private const string CanvazCacheUrl = "https://spclient.wg.spotify.com/canvaz-cache/v0/canvases";

        private const string WebUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/135.0.0.0 Safari/537.36";
        private const string ClientTokenUserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/135.0.0.0 Safari/537.36 Edg/135.0.0.0";
        private const string CanvazIosUserAgent = "Spotify/9.0.34.593 iOS/18.4 (iPhone15,3)";

        private static readonly SemaphoreSlim _tokenLock = new SemaphoreSlim(1, 1);
        private static readonly SemaphoreSlim _cacheLock = new SemaphoreSlim(1, 1);
        private static readonly HashSet<string> _sessionMisses = new HashSet<string>(StringComparer.Ordinal);
        private static Dictionary<string, string> _cache;

        private sealed class SpotifyUnauthorizedException : Exception
        {
            public SpotifyUnauthorizedException(string message) : base(message) { }
        }

        private static int _totpVersion;
        private static int[] _totpCipherBytes;
        private static string _cachedAccessToken;
        private static long _cachedAccessTokenExpMs;
        private static string _cachedClientToken;
        private static long _cachedClientTokenExpSec;

        public static bool IsSpDcInvalid { get; private set; }
        public static string LastStatus { get; private set; }

        public static void RecordStatus(string status)
        {
            LastStatus = status;
        }

        public static string SpDc
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    return s.ContainsKey(SpDcSettingKey) ? NormalizeSpDc(s[SpDcSettingKey] as string) : string.Empty;
                }
                catch { return string.Empty; }
            }
            set
            {
                string cleaned = NormalizeSpDc(value);
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    string prev = s.ContainsKey(SpDcSettingKey) ? NormalizeSpDc(s[SpDcSettingKey] as string) : string.Empty;
                    s[SpDcSettingKey] = cleaned;
                    if (!string.Equals(prev, cleaned, StringComparison.Ordinal))
                    {
                        InvalidateTokens(s);
                        ClearSessionMisses();
                    }
                }
                catch { }
            }
        }

        public static bool HasSpDc
        {
            get { return !string.IsNullOrEmpty(SpDc); }
        }

        public static bool IsEnabled
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    return !s.ContainsKey(CanvasEnabledKey) || (bool)s[CanvasEnabledKey];
                }
                catch { return true; }
            }
            set
            {
                try { ApplicationData.Current.LocalSettings.Values[CanvasEnabledKey] = value; } catch { }
            }
        }

        public static bool PreferCanvasFirst
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    return !s.ContainsKey(PriorityKey) || (bool)s[PriorityKey];
                }
                catch { return true; }
            }
            set
            {
                try { ApplicationData.Current.LocalSettings.Values[PriorityKey] = value; } catch { }
            }
        }

        public static Task<string> GetLocalCanvasUriAsync(YouTubeTrack track, CancellationToken ct)
        {
            return GetLocalCanvasUriAsync(track, 0L, ct);
        }

        public static async Task<string> GetLocalCanvasUriAsync(YouTubeTrack track, long fallbackDurationMs, CancellationToken ct)
        {
            if (track == null || string.IsNullOrEmpty(track.VideoId) || track.VideoId.StartsWith("LOCAL:"))
                return null;
            if (!IsEnabled || !HasSpDc)
                return null;

            Tuple<string, string> entry = await ResolveCanvasEntryAsync(track, fallbackDurationMs, ct).ConfigureAwait(false);
            if (entry == null || string.IsNullOrEmpty(entry.Item2))
                return null;

            try
            {
                return await DownloadCanvasToTempUriAsync(entry.Item2, track.VideoId, entry.Item1, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                LastStatus = "Canvas download error: " + ex.Message;
                return null;
            }
        }

        public static Task<string> ResolveCanvasRemoteUrlAsync(YouTubeTrack track, CancellationToken ct)
        {
            return ResolveCanvasRemoteUrlAsync(track, 0L, ct);
        }

        public static async Task<string> ResolveCanvasRemoteUrlAsync(YouTubeTrack track, long fallbackDurationMs, CancellationToken ct)
        {
            Tuple<string, string> entry = await ResolveCanvasEntryAsync(track, fallbackDurationMs, ct).ConfigureAwait(false);
            return entry != null ? entry.Item2 : null;
        }

        private static async Task<Tuple<string, string>> ResolveCanvasEntryAsync(YouTubeTrack track, long fallbackDurationMs, CancellationToken ct)
        {
            await LoadCacheAsync().ConfigureAwait(false);
            string cached = null;
            await _cacheLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_cache != null) _cache.TryGetValue(track.VideoId, out cached);
            }
            finally
            {
                _cacheLock.Release();
            }
            if (cached != null)
            {
                string cachedSpotifyId;
                string cachedUrl;
                ParseCachedEntry(cached, out cachedSpotifyId, out cachedUrl);
                if (!string.IsNullOrEmpty(cachedUrl))
                {
                    LastStatus = "Cache hit (" + (string.IsNullOrEmpty(cachedSpotifyId) ? "?" : cachedSpotifyId) + "): " + track.Title;
                    return Tuple.Create(cachedSpotifyId, cachedUrl);
                }
            }

            if (IsSessionMiss(track.VideoId))
            {
                LastStatus = "No canvas (session): " + track.Title;
                return null;
            }

            Tuple<string, string> entry = null;
            bool transientFailure = false;
            try
            {
                entry = await LookUpRemoteCanvasEntryAsync(track, fallbackDurationMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                transientFailure = true;
                LastStatus = "Lookup error (" + track.Title + "): " + ex.Message;
                Debug.WriteLine("[SpotifyCanvas] lookup failed: " + ex.Message);
            }

            if (transientFailure || IsSpDcInvalid)
                return null;

            if (entry != null && !string.IsNullOrEmpty(entry.Item2))
                await RememberAsync(track.VideoId, FormatCachedEntry(entry.Item1, entry.Item2)).ConfigureAwait(false);
            else
                AddSessionMiss(track.VideoId);

            return entry;
        }

        public static async Task ForgetAsync(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return;
            RemoveSessionMiss(videoId);
            await LoadCacheAsync().ConfigureAwait(false);
            bool removed = false;
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cache != null) removed = _cache.Remove(videoId);
            }
            finally
            {
                _cacheLock.Release();
            }
            if (removed)
                await SaveCacheAsync().ConfigureAwait(false);
        }

        public static async Task MarkPlaybackFailedAsync(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return;
            await ForgetAsync(videoId).ConfigureAwait(false);
            AddSessionMiss(videoId);
            try
            {
                string prefix = TempPrefix + SanitizeFileToken(videoId);
                IReadOnlyList<StorageFile> files = await ApplicationData.Current.TemporaryFolder.GetFilesAsync();
                foreach (StorageFile file in files)
                {
                    if (file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        try { await file.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                    }
                }
            }
            catch { }
        }

        public static async Task ClearAllCacheAsync()
        {
            ClearSessionMisses();
            await LoadCacheAsync().ConfigureAwait(false);
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cache != null) _cache.Clear();
            }
            finally
            {
                _cacheLock.Release();
            }
            await SaveCacheAsync().ConfigureAwait(false);
        }

        public static async Task<bool> ValidateSpDcAsync(string spDcCandidate, CancellationToken ct)
        {
            string cleaned = NormalizeSpDc(spDcCandidate);
            if (string.IsNullOrEmpty(cleaned)) return false;
            var tokenInfo = await FetchAccessTokenWithTotpAsync(cleaned, ct).ConfigureAwait(false);
            return tokenInfo != null && !tokenInfo.Item3 && !string.IsNullOrEmpty(tokenInfo.Item1);
        }

        private static async Task<Tuple<string, string>> LookUpRemoteCanvasEntryAsync(YouTubeTrack track, long fallbackDurationMs, CancellationToken ct)
        {
            string rawTitle = track.Title ?? string.Empty;
            string query = SpotifyTrackMatcher.BuildSearchQuery(rawTitle, track.ChannelName);
            if (string.IsNullOrEmpty(query)) return null;

            string spDc = SpDc;
            if (string.IsNullOrEmpty(spDc)) return null;

            IList<string> artists = SpotifyTrackMatcher.SplitArtists(track.ChannelName);
            long durationMs = ParseDurationMs(track.Duration);
            if (durationMs <= 0 && fallbackDurationMs > 0) durationMs = fallbackDurationMs;

            bool fetchedCanonical = false;
            Tuple<string, string> canonicalMeta = null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0)
                    InvalidateTokens(ApplicationData.Current.LocalSettings.Values);

                Tuple<string, string> tokens = await EnsureTokensAsync(spDc, ct).ConfigureAwait(false);
                if (tokens == null) return null;

                try
                {
                    int candCount = 0;
                    string spotifyTrackId = await SearchSpotifyTrackIdAsync(
                        query, rawTitle, artists, durationMs, tokens.Item1, tokens.Item2, ct,
                        n => candCount = n).ConfigureAwait(false);

                    // When YouTube UI/content language is not English (e.g. vi, it), YouTube can localize or
                    // auto-translate parts of the title. Fall back once to YouTube's hl=en title/author.
                    if (string.IsNullOrEmpty(spotifyTrackId) && !IsEnglishContentLanguage())
                    {
                        if (!fetchedCanonical)
                        {
                            fetchedCanonical = true;
                            canonicalMeta = await InnerTubeClient.GetCanonicalVideoTitleAndAuthorAsync(track.VideoId, ct).ConfigureAwait(false);
                        }

                        if (canonicalMeta != null && !string.IsNullOrEmpty(canonicalMeta.Item1))
                        {
                            string enTitle = canonicalMeta.Item1;
                            string enAuthor = canonicalMeta.Item2 ?? string.Empty;
                            IList<string> combinedArtists = MergeArtistLists(artists, SpotifyTrackMatcher.SplitArtists(enAuthor));

                            string primaryArtistHint = !string.IsNullOrEmpty(track.ChannelName) ? track.ChannelName : enAuthor;
                            string enQuery = SpotifyTrackMatcher.BuildSearchQuery(enTitle, primaryArtistHint);
                            int enCandCount = 0;

                            if (!string.IsNullOrEmpty(enQuery)
                                && (!string.Equals(enQuery, query, StringComparison.OrdinalIgnoreCase)
                                    || !string.Equals(enTitle, rawTitle, StringComparison.OrdinalIgnoreCase)))
                            {
                                spotifyTrackId = await SearchSpotifyTrackIdAsync(
                                    enQuery, enTitle, combinedArtists, durationMs, tokens.Item1, tokens.Item2, ct,
                                    n => enCandCount = n).ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(spotifyTrackId))
                                    candCount = enCandCount;
                            }

                            if (string.IsNullOrEmpty(spotifyTrackId) && !string.IsNullOrEmpty(enAuthor))
                            {
                                string enAuthorQuery = SpotifyTrackMatcher.BuildSearchQuery(enTitle, enAuthor);
                                if (!string.IsNullOrEmpty(enAuthorQuery)
                                    && !string.Equals(enAuthorQuery, query, StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(enAuthorQuery, enQuery, StringComparison.OrdinalIgnoreCase))
                                {
                                    spotifyTrackId = await SearchSpotifyTrackIdAsync(
                                        enAuthorQuery, enTitle, combinedArtists, durationMs, tokens.Item1, tokens.Item2, ct,
                                        n => enCandCount = n).ConfigureAwait(false);
                                    if (!string.IsNullOrEmpty(spotifyTrackId))
                                        candCount = enCandCount;
                                }
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(spotifyTrackId))
                    {
                        LastStatus = "No Spotify match (dur=" + durationMs + "ms, n=" + candCount + "): " + rawTitle;
                        return null;
                    }

                    string canvasUrl = await FetchCanvasUrlFromProtoAsync(spotifyTrackId, tokens.Item1, tokens.Item2, ct).ConfigureAwait(false);
                    LastStatus = string.IsNullOrEmpty(canvasUrl)
                        ? ("No Canvas on Spotify (" + spotifyTrackId + ", dur=" + durationMs + "ms): " + rawTitle)
                        : ("Canvas found (" + spotifyTrackId + "): " + rawTitle);
                    return string.IsNullOrEmpty(canvasUrl) ? null : Tuple.Create(spotifyTrackId, canvasUrl);
                }
                catch (SpotifyUnauthorizedException)
                {
                    if (attempt == 0) continue;
                    throw;
                }
            }

            return null;
        }

        private static bool IsEnglishContentLanguage()
        {
            return string.Equals(
                LocaleSupport.PrimarySubtag(InnerTubeClient.CurrentLanguage),
                LocaleSupport.English,
                StringComparison.Ordinal);
        }

        private static IList<string> MergeArtistLists(IList<string> primary, IList<string> secondary)
        {
            var merged = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (primary != null)
            {
                for (int i = 0; i < primary.Count; i++)
                {
                    string a = primary[i];
                    if (!string.IsNullOrWhiteSpace(a) && seen.Add(a)) merged.Add(a);
                }
            }
            if (secondary != null)
            {
                for (int i = 0; i < secondary.Count; i++)
                {
                    string a = secondary[i];
                    if (!string.IsNullOrWhiteSpace(a) && seen.Add(a)) merged.Add(a);
                }
            }
            return merged;
        }

        private static async Task<Tuple<string, string>> EnsureTokensAsync(string spDc, CancellationToken ct)
        {
            long nowMs = NowUnixMilliseconds();
            long nowSec = nowMs / 1000L;

            if (!string.IsNullOrEmpty(_cachedAccessToken) && _cachedAccessTokenExpMs > nowMs + 60000L
                && !string.IsNullOrEmpty(_cachedClientToken) && _cachedClientTokenExpSec > nowSec + 60L)
            {
                return Tuple.Create(_cachedAccessToken, _cachedClientToken);
            }

            await _tokenLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                nowMs = NowUnixMilliseconds();
                nowSec = nowMs / 1000L;
                LoadTokensFromSettings();

                if (string.IsNullOrEmpty(_cachedAccessToken) || _cachedAccessTokenExpMs <= nowMs + 60000L)
                {
                    // Tuple: (accessToken, expMs, isAnonymous)
                    Tuple<string, long, bool> fetched = await FetchAccessTokenWithTotpAsync(spDc, ct).ConfigureAwait(false);
                    if (fetched == null || string.IsNullOrEmpty(fetched.Item1))
                    {
                        LastStatus = "Failed to fetch Spotify access token";
                        return null;
                    }
                    if (fetched.Item3)
                    {
                        IsSpDcInvalid = true;
                        LastStatus = "Spotify sp_dc expired or invalid (anonymous token)";
                        return null;
                    }
                    IsSpDcInvalid = false;
                    _cachedAccessToken = fetched.Item1;
                    _cachedAccessTokenExpMs = fetched.Item2;
                    SaveAccessTokenToSettings(_cachedAccessToken, _cachedAccessTokenExpMs);
                }

                if (string.IsNullOrEmpty(_cachedClientToken) || _cachedClientTokenExpSec <= nowSec + 60L)
                {
                    Tuple<string, long> ctFetched = await FetchClientTokenAsync(ct).ConfigureAwait(false);
                    if (ctFetched == null || string.IsNullOrEmpty(ctFetched.Item1))
                    {
                        LastStatus = "Failed to fetch Spotify client token";
                        return null;
                    }
                    _cachedClientToken = ctFetched.Item1;
                    _cachedClientTokenExpSec = ctFetched.Item2;
                    SaveClientTokenToSettings(_cachedClientToken, _cachedClientTokenExpSec);
                }

                LastStatus = "OK";
                return Tuple.Create(_cachedAccessToken, _cachedClientToken);
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        private static async Task EnsureTotpSecretAsync(CancellationToken ct)
        {
            if (_totpCipherBytes != null && _totpCipherBytes.Length > 0) return;
            try
            {
                var headers = new Dictionary<string, string>
                {
                    { "User-Agent", WebUserAgent }
                };
                TlsHttpResponse resp = await BouncyCastleTlsHttpClient.GetAsync(SecretDictUrl, headers, ct).ConfigureAwait(false);
                if (resp.StatusCode >= 200 && resp.StatusCode < 300)
                {
                    JObject dict = JObject.Parse(resp.GetBodyString());
                    JProperty lastProp = null;
                    foreach (JProperty p in dict.Properties())
                    {
                        lastProp = p;
                    }
                    if (lastProp != null && lastProp.Value is JArray)
                    {
                        int ver;
                        if (int.TryParse(lastProp.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out ver))
                        {
                            var arr = (JArray)lastProp.Value;
                            var list = new int[arr.Count];
                            for (int i = 0; i < arr.Count; i++)
                                list[i] = (int)arr[i];
                            _totpVersion = ver;
                            _totpCipherBytes = list;
                            return;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[SpotifyCanvas] secretDict fallback: " + ex.Message);
            }

            _totpVersion = SpotifyTotpGenerator.DefaultVersion;
            _totpCipherBytes = SpotifyTotpGenerator.DefaultCipherBytes;
        }

        private static async Task<Tuple<string, long, bool>> FetchAccessTokenWithTotpAsync(string spDc, CancellationToken ct)
        {
            await EnsureTotpSecretAsync(ct).ConfigureAwait(false);

            var openHeaders = new Dictionary<string, string>
            {
                { "User-Agent", WebUserAgent },
                { "Origin", "https://open.spotify.com" },
                { "Referer", "https://open.spotify.com/" },
                { "Cookie", "sp_dc=" + spDc }
            };

            TlsHttpResponse stResp = await BouncyCastleTlsHttpClient.GetAsync(ServerTimeUrl, openHeaders, ct).ConfigureAwait(false);
            if (stResp.StatusCode < 200 || stResp.StatusCode >= 300)
                throw new InvalidOperationException("server-time HTTP " + stResp.StatusCode);

            JObject stJson = JObject.Parse(stResp.GetBodyString());
            long serverTime = (long)(stJson["serverTime"] ?? 0);
            if (serverTime <= 0)
                throw new InvalidOperationException("Invalid Spotify serverTime");

            string otp = SpotifyTotpGenerator.GenerateAtServerSeconds(_totpCipherBytes, serverTime);

            Tuple<string, long, bool> first = await RequestTokenModeAsync(spDc, otp, _totpVersion, "transport", ct).ConfigureAwait(false);
            if (first != null && !string.IsNullOrEmpty(first.Item1) && !first.Item3 && first.Item1.Length == 374)
                return first;

            return await RequestTokenModeAsync(spDc, otp, _totpVersion, "init", ct).ConfigureAwait(false);
        }

        private static async Task<Tuple<string, long, bool>> RequestTokenModeAsync(
            string spDc,
            string otp,
            int totpVersion,
            string reason,
            CancellationToken ct)
        {
            string url = TokenBaseUrl
                + "?reason=" + Uri.EscapeDataString(reason)
                + "&productType=mobile-web-player"
                + "&totp=" + Uri.EscapeDataString(otp)
                + "&totpServer=" + Uri.EscapeDataString(otp)
                + "&totpVer=" + totpVersion.ToString(CultureInfo.InvariantCulture);

            var headers = new Dictionary<string, string>
            {
                { "User-Agent", WebUserAgent },
                { "Origin", "https://open.spotify.com" },
                { "Referer", "https://open.spotify.com/" },
                { "Cookie", "sp_dc=" + spDc },
                { "Accept", "application/json" }
            };

            TlsHttpResponse resp = await BouncyCastleTlsHttpClient.GetAsync(url, headers, ct).ConfigureAwait(false);
            if (resp.StatusCode < 200 || resp.StatusCode >= 300) return null;

            JObject json = JObject.Parse(resp.GetBodyString());
            string token = (string)json["accessToken"];
            long expMs = json["accessTokenExpirationTimestampMs"] != null
                ? (long)json["accessTokenExpirationTimestampMs"]
                : NowUnixMilliseconds() + 3600000L;
            bool isAnon = json["isAnonymous"] != null && (bool)json["isAnonymous"];
            return Tuple.Create(token, expMs, isAnon);
        }

        private static async Task<Tuple<string, long>> FetchClientTokenAsync(CancellationToken ct)
        {
            var payload = new JObject
            {
                {
                    "client_data", new JObject
                    {
                        { "client_version", "1.2.62.476.g2ad6e7f3" },
                        { "client_id", "d8a5ed958d274c2e8ee717e6a4b0971d" },
                        {
                            "js_sdk_data", new JObject
                            {
                                { "device_brand", "Apple" },
                                { "device_model", "unknown" },
                                { "os", "macos" },
                                { "os_version", "10.15.7" },
                                { "device_id", Guid.NewGuid().ToString() },
                                { "device_type", "computer" }
                            }
                        }
                    }
                }
            };

            var headers = new Dictionary<string, string>
            {
                { "User-Agent", ClientTokenUserAgent },
                { "Accept", "application/json" }
            };
            byte[] bodyBytes = Encoding.UTF8.GetBytes(payload.ToString(Newtonsoft.Json.Formatting.None));
            TlsHttpResponse resp = await BouncyCastleTlsHttpClient.PostAsync(ClientTokenUrl, headers, bodyBytes, "application/json", ct).ConfigureAwait(false);
            if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                throw new InvalidOperationException("clienttoken HTTP " + resp.StatusCode);

            JObject json = JObject.Parse(resp.GetBodyString());
            JToken granted = json["granted_token"];
            if (granted == null) return null;

            string token = (string)granted["token"];
            long ttl = granted["expires_after_seconds"] != null ? (long)granted["expires_after_seconds"] : 1200000L;
            return Tuple.Create(token, NowUnixMilliseconds() / 1000L + ttl);
        }

        private static async Task<string> SearchSpotifyTrackIdAsync(
            string query,
            string targetTitle,
            IList<string> targetArtists,
            long targetDurationMs,
            string accessToken,
            string clientToken,
            CancellationToken ct,
            Action<int> reportCandidateCount)
        {
            var variables = new JObject
            {
                { "searchTerm", query },
                { "offset", 0 },
                { "limit", 5 },
                { "numberOfTopResults", 5 },
                { "includeAudiobooks", true },
                { "includePreReleases", false }
            };
            var extensions = new JObject
            {
                {
                    "persistedQuery", new JObject
                    {
                        { "version", 1 },
                        { "sha256Hash", SearchTracksSha256 }
                    }
                }
            };

            string url = SearchTracksBaseUrl
                + "?operationName=searchTracks"
                + "&variables=" + Uri.EscapeDataString(variables.ToString(Newtonsoft.Json.Formatting.None))
                + "&extensions=" + Uri.EscapeDataString(extensions.ToString(Newtonsoft.Json.Formatting.None));

            var headers = new Dictionary<string, string>
            {
                { "User-Agent", WebUserAgent },
                { "Authorization", "Bearer " + accessToken },
                { "Client-Token", clientToken },
                { "Accept", "application/json" }
            };

            TlsHttpResponse resp = await BouncyCastleTlsHttpClient.GetAsync(url, headers, ct).ConfigureAwait(false);
            if (resp.StatusCode == 401)
                throw new SpotifyUnauthorizedException("searchTracks HTTP 401");
            if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                throw new InvalidOperationException("searchTracks HTTP " + resp.StatusCode);

            JObject json = JObject.Parse(resp.GetBodyString());
            var items = json.SelectToken("data.searchV2.tracksV2.items") as JArray;
            if (items == null || items.Count == 0) return null;

            var candidates = new List<SpotifyTrackCandidate>(items.Count);
            foreach (JToken entry in items)
            {
                JToken data = entry.SelectToken("item.data");
                if (data == null) continue;

                string id = (string)data["id"];
                string name = (string)data["name"];
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) continue;

                var candArtists = new List<string>();
                var artistItems = data.SelectToken("artists.items") as JArray;
                if (artistItems != null)
                {
                    for (int i = 0; i < artistItems.Count; i++)
                    {
                        string candArtist = (string)artistItems[i].SelectToken("profile.name");
                        if (!string.IsNullOrEmpty(candArtist)) candArtists.Add(candArtist);
                    }
                }

                long durMs = data.SelectToken("duration.totalMilliseconds") != null
                    ? (long)data.SelectToken("duration.totalMilliseconds")
                    : 0L;

                candidates.Add(new SpotifyTrackCandidate
                {
                    Id = id,
                    Name = name,
                    Artists = candArtists,
                    DurationMs = durMs
                });
            }

            if (reportCandidateCount != null) reportCandidateCount(candidates.Count);
            return SpotifyTrackMatcher.PickBestMatch(candidates, targetTitle, targetArtists, targetDurationMs);
        }

        private static async Task<string> FetchCanvasUrlFromProtoAsync(
            string spotifyTrackId,
            string accessToken,
            string clientToken,
            CancellationToken ct)
        {
            byte[] reqBytes = SpotifyCanvasProto.EncodeCanvasRequest(spotifyTrackId);
            var headers = new Dictionary<string, string>
            {
                { "User-Agent", CanvazIosUserAgent },
                { "Accept", "application/protobuf" },
                { "Authorization", "Bearer " + accessToken },
                { "Client-Token", clientToken }
            };

            TlsHttpResponse resp = await BouncyCastleTlsHttpClient.PostAsync(CanvazCacheUrl, headers, reqBytes, "application/protobuf", ct).ConfigureAwait(false);
            if (resp.StatusCode == 401)
                throw new SpotifyUnauthorizedException("canvaz-cache HTTP 401");
            if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                throw new InvalidOperationException("canvaz-cache HTTP " + resp.StatusCode);

            List<SpotifyCanvasItem> items = SpotifyCanvasProto.DecodeCanvasResponse(resp.Body);
            foreach (SpotifyCanvasItem item in items)
            {
                if (!string.IsNullOrEmpty(item.CanvasUrl) && item.CanvasUrl.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    return item.CanvasUrl;
            }
            return items.Count > 0 ? items[0].CanvasUrl : null;
        }

        private static async Task<string> DownloadCanvasToTempUriAsync(string remoteUrl, string videoId, string spotifyTrackId, CancellationToken ct)
        {
            string safeId = SanitizeFileToken(videoId);
            string safeSpotId = string.IsNullOrEmpty(spotifyTrackId) ? "x" : SanitizeFileToken(spotifyTrackId);
            string fileName = TempPrefix + safeId + "_" + safeSpotId + ".mp4";
            string tmpFileName = fileName + ".tmp";
            StorageFolder tempFolder = ApplicationData.Current.TemporaryFolder;

            try
            {
                StorageFile existing = await tempFolder.GetFileAsync(fileName);
                var props = await existing.GetBasicPropertiesAsync();
                if (props.Size > 1024)
                {
                    LastStatus = "Canvas cached (" + safeSpotId + ", " + (props.Size / 1024) + " KB): " + videoId;
                    return "ms-appdata:///temp/" + fileName;
                }
            }
            catch { }

            await PruneTempCanvasFilesAsync(tempFolder, fileName).ConfigureAwait(false);

            var headers = new Dictionary<string, string>
            {
                { "User-Agent", CanvazIosUserAgent },
                { "Accept", "*/*" }
            };

            StorageFile tmpFile = await tempFolder.CreateFileAsync(tmpFileName, CreationCollisionOption.ReplaceExisting);
            long totalBytes = 0;
            bool strippedAudio = false;
            bool failedDownload = false;
            try
            {
                using (var ras = await tmpFile.OpenAsync(FileAccessMode.ReadWrite))
                using (Stream outStream = ras.AsStream())
                {
                    TlsHttpResponse resp = await BouncyCastleTlsHttpClient.DownloadToStreamAsync(
                        remoteUrl, headers, outStream, 25L * 1024L * 1024L, ct, 25000).ConfigureAwait(false);
                    totalBytes = outStream.Length;
                    if (resp.StatusCode < 200 || resp.StatusCode >= 300 || totalBytes < 1024)
                    {
                        LastStatus = "Canvas download failed (HTTP " + resp.StatusCode + ", bytes=" + totalBytes + ")";
                        failedDownload = true;
                    }
                    else
                    {
                        outStream.Flush();
                        strippedAudio = Mp4KeyframeParser.StripAudioTracksInStream(outStream);
                        outStream.Flush();
                    }
                }

                if (failedDownload)
                {
                    try { await tmpFile.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                    return null;
                }

                await tmpFile.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
            }
            catch
            {
                try { await tmpFile.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                throw;
            }

            LastStatus = "Canvas ready (" + safeSpotId + ", " + (totalBytes / 1024) + " KB" + (strippedAudio ? ", audio stripped" : "") + "): " + videoId;
            return "ms-appdata:///temp/" + fileName;
        }

        private static async Task PruneTempCanvasFilesAsync(StorageFolder tempFolder, string keepFileName)
        {
            try
            {
                IReadOnlyList<StorageFile> files = await tempFolder.GetFilesAsync();
                var canvasFiles = new List<StorageFile>();
                foreach (StorageFile f in files)
                {
                    if (f.Name.StartsWith(TempPrefix, StringComparison.OrdinalIgnoreCase) && !string.Equals(f.Name, keepFileName, StringComparison.OrdinalIgnoreCase))
                        canvasFiles.Add(f);
                }
                while (canvasFiles.Count >= MaxTempCanvasFiles)
                {
                    StorageFile victim = canvasFiles[0];
                    canvasFiles.RemoveAt(0);
                    try { await victim.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
                }
            }
            catch { }
        }

        private static string NormalizeSpDc(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            if (s.StartsWith("sp_dc=", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(6).Trim();
            int semi = s.IndexOf(';');
            if (semi >= 0) s = s.Substring(0, semi).Trim();
            return s;
        }

        private static void InvalidateTokens(Windows.Foundation.Collections.IPropertySet s)
        {
            _cachedAccessToken = null;
            _cachedAccessTokenExpMs = 0;
            _cachedClientToken = null;
            _cachedClientTokenExpSec = 0;
            IsSpDcInvalid = false;
            try
            {
                if (s != null)
                {
                    s.Remove(AccessTokenKey);
                    s.Remove(AccessTokenExpKey);
                    s.Remove(ClientTokenKey);
                    s.Remove(ClientTokenExpKey);
                }
            }
            catch { }
        }

        private static void LoadTokensFromSettings()
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings.Values;
                if (string.IsNullOrEmpty(_cachedAccessToken) && s.ContainsKey(AccessTokenKey) && s.ContainsKey(AccessTokenExpKey))
                {
                    _cachedAccessToken = s[AccessTokenKey] as string;
                    _cachedAccessTokenExpMs = Convert.ToInt64(s[AccessTokenExpKey], CultureInfo.InvariantCulture);
                }
                if (string.IsNullOrEmpty(_cachedClientToken) && s.ContainsKey(ClientTokenKey) && s.ContainsKey(ClientTokenExpKey))
                {
                    _cachedClientToken = s[ClientTokenKey] as string;
                    _cachedClientTokenExpSec = Convert.ToInt64(s[ClientTokenExpKey], CultureInfo.InvariantCulture);
                }
            }
            catch { }
        }

        private static void SaveAccessTokenToSettings(string token, long expMs)
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings.Values;
                s[AccessTokenKey] = token;
                s[AccessTokenExpKey] = expMs;
            }
            catch { }
        }

        private static void SaveClientTokenToSettings(string token, long expSec)
        {
            try
            {
                var s = ApplicationData.Current.LocalSettings.Values;
                s[ClientTokenKey] = token;
                s[ClientTokenExpKey] = expSec;
            }
            catch { }
        }

        private static long NowUnixMilliseconds()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private static string SanitizeFileToken(string s)
        {
            if (string.IsNullOrEmpty(s)) return "canvas";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
            }
            return sb.Length > 0 ? sb.ToString() : "canvas";
        }

        private static long ParseDurationMs(string durationText)
        {
            if (string.IsNullOrEmpty(durationText)) return 0L;
            string[] parts = durationText.Trim().Split(':');
            long totalSec = 0;
            for (int i = 0; i < parts.Length; i++)
            {
                long val;
                if (!long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) return 0L;
                totalSec = totalSec * 60L + val;
            }
            return totalSec * 1000L;
        }

        private static string FormatCachedEntry(string spotifyTrackId, string url)
        {
            if (string.IsNullOrEmpty(url)) return string.Empty;
            return string.IsNullOrEmpty(spotifyTrackId) ? url : (spotifyTrackId + "|" + url);
        }

        private static void ParseCachedEntry(string value, out string spotifyTrackId, out string url)
        {
            spotifyTrackId = null;
            url = null;
            if (string.IsNullOrEmpty(value)) return;
            int sep = value.IndexOf('|');
            if (sep > 0 && sep + 1 < value.Length && value.IndexOf("://", StringComparison.Ordinal) > sep)
            {
                spotifyTrackId = value.Substring(0, sep);
                url = value.Substring(sep + 1);
            }
            else
            {
                url = value;
            }
        }

        private static bool IsSessionMiss(string videoId)
        {
            lock (_sessionMisses)
            {
                return _sessionMisses.Contains(videoId);
            }
        }

        private static void AddSessionMiss(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return;
            lock (_sessionMisses)
            {
                if (_sessionMisses.Count >= MaxCacheEntries) _sessionMisses.Clear();
                _sessionMisses.Add(videoId);
            }
        }

        private static void RemoveSessionMiss(string videoId)
        {
            if (string.IsNullOrEmpty(videoId)) return;
            lock (_sessionMisses)
            {
                _sessionMisses.Remove(videoId);
            }
        }

        private static void ClearSessionMisses()
        {
            lock (_sessionMisses)
            {
                _sessionMisses.Clear();
            }
        }

        private static async Task LoadCacheAsync()
        {
            if (_cache != null) return;
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cache != null) return;
                var cache = new Dictionary<string, string>();
                try
                {
                    StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(CacheFileName);
                    string text = await FileIO.ReadTextAsync(file);
                    JObject obj = JObject.Parse(text);
                    foreach (JProperty p in obj.Properties())
                    {
                        string val = (string)p.Value;
                        if (!string.IsNullOrEmpty(val))
                            cache[p.Name] = val;
                    }
                }
                catch { }
                _cache = cache;
            }
            finally
            {
                _cacheLock.Release();
            }
        }

        private static async Task RememberAsync(string videoId, string url)
        {
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_cache.Count >= MaxCacheEntries)
                {
                    var oldestKey = _cache.Keys.First();
                    _cache.Remove(oldestKey);
                }
                _cache[videoId] = url;
            }
            finally
            {
                _cacheLock.Release();
            }
            await SaveCacheAsync().ConfigureAwait(false);
        }

        private static async Task SaveCacheAsync()
        {
            await _cacheLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var obj = new JObject();
                foreach (var kv in _cache)
                {
                    obj[kv.Key] = kv.Value ?? string.Empty;
                }
                StorageFile file = await ApplicationData.Current.LocalFolder.CreateFileAsync(CacheFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, obj.ToString(Newtonsoft.Json.Formatting.None));
            }
            catch { }
            finally
            {
                _cacheLock.Release();
            }
        }
    }
}
