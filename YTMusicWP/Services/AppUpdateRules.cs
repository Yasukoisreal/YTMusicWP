using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace YTMusicWP.Services
{
    public sealed class AppReleaseInfo
    {
        public string TagName { get; set; }
        public string Name { get; set; }
        public string PublishedAt { get; set; }
        public string Body { get; set; }
        public string HtmlUrl { get; set; }
        public string AssetDownloadUrl { get; set; }
        public string AssetName { get; set; }
    }

    /// <summary>
    /// Version comparison, timestamp formatting, and release-note cleanup rules for GitHub Releases update checks.
    /// Mirrors SimpMusic's VersionManager logic in pure C# 6.0 so unit tests run directly against it.
    /// </summary>
    public static class AppUpdateRules
    {
        public const string ReleasesLatestApiUrl = "https://api.github.com/repos/Yasukoisreal/YTMusicWP/releases/latest";
        public const string ReleasesPageUrl = "https://github.com/Yasukoisreal/YTMusicWP/releases/latest";

        public static string FormatAppVersion(ushort major, ushort minor, ushort build, ushort revision)
        {
            if (revision == 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}", major, minor, build);
            return string.Format(CultureInfo.InvariantCulture, "{0}.{1}.{2}.{3}", major, minor, build, revision);
        }

        public static string NormalizeVersionString(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return string.Empty;
            string s = version.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(1).TrimStart();
            if (s.EndsWith("-dev", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s.Trim();
        }

        /// <summary>
        /// Dotted numeric comparison ignoring any "-suffix" (e.g. "2.10.0" > "2.9.0", "2.4.0.0" == "2.4.0").
        /// Returns -1 if a &lt; b, 0 if equal, 1 if a &gt; b.
        /// </summary>
        public static int CompareVersions(string a, string b)
        {
            int[] x = ParseVersionParts(a);
            int[] y = ParseVersionParts(b);
            int maxLen = Math.Max(x.Length, y.Length);
            for (int i = 0; i < maxLen; i++)
            {
                int vx = i < x.Length ? x[i] : 0;
                int vy = i < y.Length ? y[i] : 0;
                int diff = vx.CompareTo(vy);
                if (diff != 0) return diff;
            }
            return 0;
        }

        /// <summary>
        /// True when <paramref name="releaseTag"/> represents a newer release than <paramref name="currentVersion"/>.
        /// Matches SimpMusic's semantics: avoids offering downgrades to dev/beta builds ahead of the latest tag,
        /// while still catching same-number hotfixes (e.g. "v2.4.0-hf" when running "2.4.0").
        /// </summary>
        public static bool IsNewerRelease(string currentVersion, string releaseTag)
        {
            string rel = NormalizeVersionString(releaseTag);
            if (string.IsNullOrEmpty(rel)) return false;

            string cur = NormalizeVersionString(currentVersion);
            if (string.IsNullOrEmpty(cur)) return true;

            int cmp = CompareVersions(cur, rel);
            if (cmp < 0) return true;
            if (cmp > 0) return false;

            string curSuffix = ExtractSuffix(cur);
            string relSuffix = ExtractSuffix(rel);
            if (string.Equals(curSuffix, relSuffix, StringComparison.OrdinalIgnoreCase)) return false;

            // Base version (no suffix) vs suffixed release: release with suffix is newer than base
            if (string.IsNullOrEmpty(curSuffix) && !string.IsNullOrEmpty(relSuffix)) return true;

            // Current has a suffix, release is base version.
            // Prerelease suffixes (beta/alpha/rc) mean current is older than base;
            // hotfix or other suffix means current is newer or equal.
            if (!string.IsNullOrEmpty(curSuffix) && string.IsNullOrEmpty(relSuffix))
            {
                var lower = curSuffix.ToLowerInvariant();
                if (lower.StartsWith("beta") || lower.StartsWith("alpha") || lower.StartsWith("rc"))
                    return true;
                return false;
            }

            // Both have suffixes, different ones: compare lexicographically
            return string.Compare(curSuffix, relSuffix, StringComparison.OrdinalIgnoreCase) < 0;
        }

        public static string FormatReleaseDate(string isoTimestamp)
        {
            if (string.IsNullOrWhiteSpace(isoTimestamp)) return string.Empty;
            DateTimeOffset dto;
            if (DateTimeOffset.TryParse(isoTimestamp.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
                return dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return isoTimestamp.Trim();
        }

        public static string FormatTimestampMs(long unixMs)
        {
            if (unixMs <= 0L) return string.Empty;
            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime local = epoch.AddMilliseconds(unixMs).ToLocalTime();
            return local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        public static string CleanReleaseNotes(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;

            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] rawLines = normalized.Split('\n');
            var sb = new StringBuilder(normalized.Length);
            bool lastBlank = true;

            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i].Trim();
                if (line.Length == 0)
                {
                    if (!lastBlank)
                    {
                        sb.AppendLine();
                        lastBlank = true;
                    }
                    continue;
                }

                line = Regex.Replace(line, @"^#{1,6}\s*", string.Empty);
                if (line.StartsWith("- ") || line.StartsWith("* "))
                    line = "• " + line.Substring(2).TrimStart();
                line = line.Replace("**", string.Empty).Replace("__", string.Empty).Replace("`", string.Empty);
                line = Regex.Replace(line, @"\[([^\]]+)\]\(([^)]+)\)", "$1");

                sb.AppendLine(line);
                lastBlank = false;
            }

            return sb.ToString().Trim();
        }

        private static int[] ParseVersionParts(string version)
        {
            string norm = NormalizeVersionString(version);
            if (string.IsNullOrEmpty(norm)) return new[] { 0 };
            int dash = norm.IndexOf('-');
            string core = dash >= 0 ? norm.Substring(0, dash) : norm;
            string[] tokens = core.Split('.');
            var parts = new int[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                int val;
                parts[i] = int.TryParse(tokens[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ? val : 0;
            }
            return parts;
        }

        private static string ExtractSuffix(string normalizedVersion)
        {
            if (string.IsNullOrEmpty(normalizedVersion)) return string.Empty;
            int dash = normalizedVersion.IndexOf('-');
            return dash >= 0 && dash + 1 < normalizedVersion.Length
                ? normalizedVersion.Substring(dash + 1).Trim()
                : string.Empty;
        }
    }
}
