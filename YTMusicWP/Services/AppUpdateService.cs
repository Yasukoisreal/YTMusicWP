using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Storage;
using YTMusicWP.Services.SpotifyCanvas;

namespace YTMusicWP.Services
{
    public sealed class AppUpdateCheckResult
    {
        public bool Success { get; set; }
        public bool IsUpdateAvailable { get; set; }
        public string CurrentVersion { get; set; }
        public AppReleaseInfo Release { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Checks GitHub Releases (Yasukoisreal/YTMusicWP) over BouncyCastle TLS 1.2 so api.github.com works reliably on WP8.1.
    /// </summary>
    public static class AppUpdateService
    {
        private const string AutoCheckKey = "AutoCheckUpdate";
        private const string LastCheckedKey = "CheckForUpdateAt";

        public static bool AutoCheckEnabled
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    return !s.ContainsKey(AutoCheckKey) || Convert.ToBoolean(s[AutoCheckKey]);
                }
                catch { return true; }
            }
            set
            {
                try { ApplicationData.Current.LocalSettings.Values[AutoCheckKey] = value; } catch { }
            }
        }

        public static long LastCheckedAtMs
        {
            get
            {
                try
                {
                    var s = ApplicationData.Current.LocalSettings.Values;
                    if (s.ContainsKey(LastCheckedKey))
                        return Convert.ToInt64(s[LastCheckedKey], CultureInfo.InvariantCulture);
                }
                catch { }
                return 0L;
            }
            private set
            {
                try { ApplicationData.Current.LocalSettings.Values[LastCheckedKey] = value; } catch { }
            }
        }

        public static string GetCurrentVersionString()
        {
            try
            {
                PackageVersion v = Package.Current.Id.Version;
                return AppUpdateRules.FormatAppVersion(v.Major, v.Minor, v.Build, v.Revision);
            }
            catch
            {
                return "2.4.0";
            }
        }

        public static async Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct)
        {
            string currentVer = GetCurrentVersionString();
            try
            {
                var headers = new Dictionary<string, string>
                {
                    { "User-Agent", "YTMusicWP/" + currentVer },
                    { "Accept", "application/vnd.github+json" },
                    { "X-GitHub-Api-Version", "2022-11-28" }
                };

                TlsHttpResponse resp = await BouncyCastleTlsHttpClient.GetAsync(
                    AppUpdateRules.ReleasesLatestApiUrl,
                    headers,
                    ct,
                    12000).ConfigureAwait(false);

                LastCheckedAtMs = NowUnixMilliseconds();

                if (resp.StatusCode == 404)
                {
                    return new AppUpdateCheckResult
                    {
                        Success = true,
                        IsUpdateAvailable = false,
                        CurrentVersion = currentVer
                    };
                }

                if (resp.StatusCode < 200 || resp.StatusCode >= 300)
                {
                    return new AppUpdateCheckResult
                    {
                        Success = false,
                        IsUpdateAvailable = false,
                        CurrentVersion = currentVer,
                        ErrorMessage = "HTTP " + resp.StatusCode
                    };
                }

                JObject json = JObject.Parse(resp.GetBodyString());
                if (json["draft"] != null && (bool)json["draft"])
                {
                    return new AppUpdateCheckResult
                    {
                        Success = true,
                        IsUpdateAvailable = false,
                        CurrentVersion = currentVer
                    };
                }

                string tagName = (string)json["tag_name"] ?? string.Empty;
                string releaseName = (string)json["name"] ?? tagName;
                string publishedAt = (string)json["published_at"] ?? string.Empty;
                string body = (string)json["body"] ?? string.Empty;
                string htmlUrl = (string)json["html_url"];
                if (string.IsNullOrEmpty(htmlUrl))
                    htmlUrl = AppUpdateRules.ReleasesPageUrl;

                string assetUrl = null;
                string assetName = null;
                var assets = json["assets"] as JArray;
                if (assets != null)
                {
                    for (int i = 0; i < assets.Count; i++)
                    {
                        JToken asset = assets[i];
                        string name = (string)asset["name"];
                        string dlUrl = (string)asset["browser_download_url"];
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dlUrl)) continue;
                        if (name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase)
                            || name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase)
                            || (assetUrl == null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
                        {
                            assetUrl = dlUrl;
                            assetName = name;
                            if (name.EndsWith(".appx", StringComparison.OrdinalIgnoreCase)
                                || name.EndsWith(".appxbundle", StringComparison.OrdinalIgnoreCase))
                            {
                                break;
                            }
                        }
                    }
                }

                var release = new AppReleaseInfo
                {
                    TagName = tagName,
                    Name = releaseName,
                    PublishedAt = publishedAt,
                    Body = body,
                    HtmlUrl = htmlUrl,
                    AssetDownloadUrl = assetUrl,
                    AssetName = assetName
                };

                bool isNewer = AppUpdateRules.IsNewerRelease(currentVer, tagName);
                return new AppUpdateCheckResult
                {
                    Success = true,
                    IsUpdateAvailable = isNewer,
                    CurrentVersion = currentVer,
                    Release = release
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[AppUpdate] Check failed: " + ex.Message);
                return new AppUpdateCheckResult
                {
                    Success = false,
                    IsUpdateAvailable = false,
                    CurrentVersion = currentVer,
                    ErrorMessage = ex.Message
                };
            }
        }

        private static long NowUnixMilliseconds()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }
    }
}
