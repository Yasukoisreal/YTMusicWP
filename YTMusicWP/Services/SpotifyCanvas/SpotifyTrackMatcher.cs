using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace YTMusicWP.Services.SpotifyCanvas
{
    internal sealed class SpotifyTrackCandidate
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public IList<string> Artists { get; set; }
        public long DurationMs { get; set; }
    }

    /// <summary>
    /// Ports SimpMusic's Spotify track search query cleaner and candidate matcher
    /// (TrackMatch.kt + LyricsCanvasRepositoryImpl.kt trackMatching) so Canvas lookups
    /// reject remixes/slowed/re-uploaded cuts and select the same Spotify track ID.
    /// Pure C# (no WinRT) for unit testing.
    /// </summary>
    internal static class SpotifyTrackMatcher
    {
        public const long DurationToleranceMs = 3000L;
        private const float MinTitleSimilarity = 0.6f;
        private const float MinNameSimilarity = 0.5f;

        private static readonly HashSet<string> FeaturingWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "feat", "ft", "featuring"
        };

        private static readonly HashSet<string> DecorationWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "official", "video", "audio", "lyric", "lyrics", "mv", "hd", "visualizer"
        };

        private static readonly HashSet<string> VersionWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "remix", "remixed", "mix", "edit", "live", "acoustic", "unplugged",
            "instrumental", "karaoke", "cover", "demo", "extended", "vip",
            "bootleg", "rework", "flip", "slowed", "sped", "reverb",
            "nightcore", "orchestral"
        };

        public static IList<string> SplitArtists(string channelName)
        {
            if (string.IsNullOrWhiteSpace(channelName))
                return new List<string>();

            string cleaned = Regex.Replace(channelName, @"\s*-\s*Topic$", string.Empty, RegexOptions.IgnoreCase).Trim();
            string[] parts = Regex.Split(cleaned, @"\s*(?:,|&|\bx\b|\bfeat\.?\b|\bft\.?\b|\bfeaturing\b)\s*", RegexOptions.IgnoreCase);
            var list = new List<string>(parts.Length);
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.Length > 0) list.Add(p);
            }
            return list;
        }

        public static string BuildSearchQuery(string title, string channelName)
        {
            IList<string> artists = SplitArtists(channelName);
            string firstArtist = artists.Count > 0 ? artists[0] : string.Empty;
            string raw = string.IsNullOrEmpty(firstArtist)
                ? (title ?? string.Empty)
                : ((title ?? string.Empty) + " " + firstArtist);

            string q = Regex.Replace(raw, @"\((feat\.|ft\.|cùng với|con|mukana|com|avec|合作音乐人:\s*) ", " ", RegexOptions.IgnoreCase);
            q = Regex.Replace(q, @"( và | & | и | e | und |, |和| dan)", " ", RegexOptions.IgnoreCase);
            q = Regex.Replace(q, @"[()\[\]]", "");
            q = q.Replace(".", " ");
            return Regex.Replace(q, @"\s+", " ").Trim();
        }

        public static float TrackMatchScore(
            string title,
            IList<string> artists,
            string candidateTitle,
            IList<string> candidateArtists)
        {
            HashSet<string> myVersions = TrackVersionTags(title);
            HashSet<string> theirVersions = TrackVersionTags(candidateTitle);
            if (!myVersions.SetEquals(theirVersions)) return 0f;

            float similarity = Dice(TitleWords(title), TitleWords(candidateTitle));
            if (similarity < MinTitleSimilarity) return 0f;

            var mine = artists != null
                ? artists.Where(a => !string.IsNullOrWhiteSpace(a)).ToList()
                : new List<string>();
            var theirs = candidateArtists != null
                ? candidateArtists.Where(a => !string.IsNullOrWhiteSpace(a)).ToList()
                : new List<string>();

            if (mine.Count > 0 && theirs.Count > 0)
            {
                bool anyArtist = false;
                for (int i = 0; i < mine.Count && !anyArtist; i++)
                {
                    for (int j = 0; j < theirs.Count; j++)
                    {
                        if (SameName(mine[i], theirs[j]))
                        {
                            anyArtist = true;
                            break;
                        }
                    }
                }
                if (!anyArtist) return 0f;
            }

            return similarity;
        }

        public static string PickBestMatch(
            IEnumerable<SpotifyTrackCandidate> candidates,
            string title,
            IList<string> artists,
            long targetDurationMs)
        {
            if (candidates == null) return null;

            string bestId = null;
            float bestScore = 0f;

            foreach (SpotifyTrackCandidate c in candidates)
            {
                if (c == null || string.IsNullOrEmpty(c.Id) || string.IsNullOrEmpty(c.Name))
                    continue;

                float score = string.IsNullOrWhiteSpace(title)
                    ? 1f
                    : TrackMatchScore(title, artists, c.Name, c.Artists);
                if (score <= 0f) continue;

                bool lengthMatches = targetDurationMs <= 0
                    || (c.DurationMs > 0 && Math.Abs(c.DurationMs - targetDurationMs) <= DurationToleranceMs);
                if (!lengthMatches) continue;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestId = c.Id;
                }
            }

            return bestId;
        }

        private static HashSet<string> TrackVersionTags(string text)
        {
            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in Words(text))
            {
                if (VersionWords.Contains(w)) tags.Add(w);
            }
            return tags;
        }

        private static HashSet<string> TitleWords(string title)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in Words(title))
            {
                if (FeaturingWords.Contains(w)) break;
                if (!DecorationWords.Contains(w)) set.Add(w);
            }
            return set;
        }

        private static bool SameName(string a, string b)
        {
            return Dice(new HashSet<string>(Words(a), StringComparer.Ordinal),
                        new HashSet<string>(Words(b), StringComparer.Ordinal)) >= MinNameSimilarity;
        }

        private static float Dice(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || b.Count == 0) return 0f;
            int intersect = 0;
            foreach (string s in a)
            {
                if (b.Contains(s)) intersect++;
            }
            return (2f * intersect) / (a.Count + b.Count);
        }

        private static List<string> Words(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;

            string lower = text.ToLowerInvariant();
            var sb = new StringBuilder();
            for (int i = 0; i < lower.Length; i++)
            {
                char ch = lower[i];
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(ch);
                }
                else if (sb.Length > 0)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                }
            }
            if (sb.Length > 0) result.Add(sb.ToString());
            return result;
        }
    }
}
