using System;

namespace YTMusicWP.Services
{
    public sealed class PlaylistEditTarget
    {
        public string PlaylistId { get; set; }
        public string ClientName { get; set; }
        public string ClientVersion { get; set; }
        public string Domain { get; set; }
        public bool IsWatchLater { get; set; }
    }

    public sealed class CookieSapisidTokens
    {
        public string Sapisid { get; set; }
        public string Sapisid1P { get; set; }
        public string Sapisid3P { get; set; }
    }

    /// <summary>
    /// Pure helpers for InnerTube authenticated requests and Watch Later / playlist edit routing.
    /// Kept WinRT-free so unit tests can verify routing and cookie token extraction directly.
    /// </summary>
    public static class InnerTubeAuthRules
    {
        public const string WebClientVersion = "2.20250312.04.00";
        public const string WebRemixClientVersion = "1.20260304.03.00";
        public const string TvHtml5ClientVersion = "7.20250312.16.00";

        public static string NormalizePlaylistId(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return string.Empty;
            string trimmed = playlistId.Trim();
            if (trimmed.StartsWith("VL", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 2)
                return trimmed.Substring(2);
            return trimmed;
        }

        /// <summary>
        /// Watch Later (WL) belongs to main YouTube (www.youtube.com / WEB client), not YouTube Music
        /// (music.youtube.com / WEB_REMIX). When OAuth-only (no cookies), requests must use TVHTML5
        /// because TVHTML5 OAuth tokens are rejected by WEB and WEB_REMIX clients.
        /// </summary>
        public static PlaylistEditTarget ResolvePlaylistEditTarget(string playlistId, bool hasCookieAuth)
        {
            string normalized = NormalizePlaylistId(playlistId);
            bool isWatchLater = string.Equals(normalized, "WL", StringComparison.OrdinalIgnoreCase);

            if (hasCookieAuth)
            {
                if (isWatchLater)
                {
                    return new PlaylistEditTarget
                    {
                        PlaylistId = normalized,
                        ClientName = "WEB",
                        ClientVersion = WebClientVersion,
                        Domain = "www.youtube.com",
                        IsWatchLater = true
                    };
                }

                return new PlaylistEditTarget
                {
                    PlaylistId = normalized,
                    ClientName = "WEB_REMIX",
                    ClientVersion = WebRemixClientVersion,
                    Domain = "music.youtube.com",
                    IsWatchLater = false
                };
            }

            return new PlaylistEditTarget
            {
                PlaylistId = normalized,
                ClientName = "TVHTML5",
                ClientVersion = TvHtml5ClientVersion,
                Domain = isWatchLater ? "www.youtube.com" : "music.youtube.com",
                IsWatchLater = isWatchLater
            };
        }

        public static string GetApiKeyForClient(string clientName)
        {
            if (clientName == "WEB_REMIX") return "AIzaSyC9XL3ZjWddXya6X74dJoCTL-WEYFDNX30";
            if (clientName == "WEB") return "AIzaSyAO_FJ2SlqU8Q4STEHLGCilw_Y9_11qcW8";
            if (clientName == "ANDROID_MUSIC") return "AIzaSyA8eiZmM1FaDVjRy-df2KTyQ_vz_yYM39w";
            return "AIzaSyDCU8hByM-4DrUqRUYnGn-3llEO78bcxq8";
        }

        /// <summary>
        /// Extracts SAPISID, __Secure-1PAPISID, and __Secure-3PAPISID tokens from a Cookie header
        /// so Authorization headers match the exact cookies present and SAPISID is never shadowed by __Secure-3PAPISID.
        /// </summary>
        public static CookieSapisidTokens ExtractSapisidTokens(string cookieString, string fallbackSapisid)
        {
            var tokens = new CookieSapisidTokens();

            if (!string.IsNullOrEmpty(cookieString))
            {
                string[] parts = cookieString.Split(';');
                for (int i = 0; i < parts.Length; i++)
                {
                    string part = parts[i].Trim();
                    if (part.Length == 0) continue;

                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;

                    string name = part.Substring(0, eq).Trim();
                    string value = part.Substring(eq + 1).Trim();
                    if (value.Length == 0) continue;

                    if (name == "SAPISID")
                        tokens.Sapisid = value;
                    else if (name == "__Secure-1PAPISID")
                        tokens.Sapisid1P = value;
                    else if (name == "__Secure-3PAPISID")
                        tokens.Sapisid3P = value;
                }
            }

            if (string.IsNullOrEmpty(tokens.Sapisid) &&
                string.IsNullOrEmpty(tokens.Sapisid1P) &&
                string.IsNullOrEmpty(tokens.Sapisid3P) &&
                !string.IsNullOrEmpty(fallbackSapisid))
            {
                tokens.Sapisid = fallbackSapisid;
            }

            return tokens;
        }
    }
}
