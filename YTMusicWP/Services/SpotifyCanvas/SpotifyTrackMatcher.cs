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
            "feat", "ft", "featuring", "mukana"
        };

        private static readonly HashSet<string> DecorationWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "official", "video", "audio", "lyric", "lyrics", "mv", "hd", "visualizer", "visualiser"
        };

        // Used ONLY inside (...) / [...] / trailing " - ..." segments so ordinary song titles in Vietnamese/Italian/etc.
        // containing common words like "lời", "bài", "hát", "nhạc", "bản", "con", "with", "với" are never stripped.
        private static readonly HashSet<string> BracketDecorationWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "official", "video", "music", "audio", "lyric", "lyrics", "mv", "m", "v", "hd", "4k", "8k", "with",
            "visualizer", "visualiser", "explicit", "clean", "track", "topic", "ncs", "release", "version", "ver", "original",
            "chính", "thức", "âm", "thanh", "nhạc", "lời", "bài", "hát", "ca", "có", "với", "phiên", "bản", "gốc", "trình", "hiển", "thị", "hình", "ảnh",
            "ufficiale", "musicale", "testo", "canzone", "con", "originale", "versione",
            "oficial", "vídeo", "áudio", "clipe", "letra", "música", "versión", "versão", "com",
            "officiel", "officielle", "clip", "vidéo", "paroles", "chanson", "avec",
            "offiziell", "offizielles", "musikvideo", "songtext", "liedtext", "mit"
        };

        private static readonly HashSet<string> VersionWords = new HashSet<string>(StringComparer.Ordinal)
        {
            "remix", "remixed", "mix", "edit", "live", "acoustic", "unplugged",
            "instrumental", "karaoke", "cover", "demo", "extended", "vip",
            "bootleg", "rework", "flip", "slowed", "sped", "reverb",
            "nightcore", "orchestral"
        };

        private static readonly Regex TopicSuffixRegex = new Regex(
            @"\s*-\s*(?:Topic|Chủ\s+đề|Argomento|Thème|Thema|Tema|Temat|Onderwerp|Topik|Konu|Тема|トピック|주제|主题|主題|หัวข้อ)$",
            RegexOptions.IgnoreCase);

        private static readonly Regex ArtistSplitRegex = new Regex(
            @"\s*(?:,|&|\bx\b|\bfeat\.?\b|\bft\.?\b|\bfeaturing\b|\bcùng\s+với\b|\bhợp\s+tác\s+với\b|\bhợp\s+tác\s+cùng\b|\bvà\b|\bmukana\b|\bund\b|\bdan\b|\bи\b|合作音乐人:\s*|和)\s*",
            RegexOptions.IgnoreCase);

        private static readonly Regex BracketSegmentRegex = new Regex(
            @"[\(\[（【]([^\)\]）】]*)[\)\]）】]");

        private static readonly Regex BracketFeaturingPrefixRegex = new Regex(
            @"^\s*(?:feat\.?|ft\.?|featuring|cùng\s+với|hợp\s+tác\s+với|hợp\s+tác\s+cùng|kết\s+hợp\s+với|góp\s+giọng|với|with|con|mukana|com|avec|mit|bersama|при\s+участии|с\s+участии|с\s+участием|合作音乐人\s*:?)(?:(?:\s+|:\s*)(.*))?$",
            RegexOptions.IgnoreCase);

        private static readonly Regex InlineFeaturingPrefixRegex = new Regex(
            @"\b(?:feat\.?|ft\.?|featuring|cùng\s+với|hợp\s+tác\s+với|hợp\s+tác\s+cùng|mukana|合作音乐人:?)\s*",
            RegexOptions.IgnoreCase);

        private static readonly Regex InlineLocalizedFeaturingTailRegex = new Regex(
            @"(?:^|\s)(?:cùng\s+với|hợp\s+tác\s+với|hợp\s+tác\s+cùng|合作音乐人:?)\b.*$",
            RegexOptions.IgnoreCase);

        private static readonly Regex TrailingDashSuffixRegex = new Regex(
            @"\s+-\s+([^\-]+)$");

        private static readonly Regex ConnectorCleanupRegex = new Regex(
            @"( và | & | и | e | und |, |和| dan)",
            RegexOptions.IgnoreCase);

        private static readonly KeyValuePair<Regex, string>[] LocalizedVersionReplacements = new[]
        {
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:nhạc\s+không\s+lời|không\s+lời|strumentale)\b", RegexOptions.IgnoreCase), " instrumental "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:biểu\s+diễn\s+trực\s+tiếp|trực\s+tiếp|dal\s+vivo|en\s+vivo|ao\s+vivo|en\s+directo|en\s+direct)\b", RegexOptions.IgnoreCase), " live "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:bản\s+phối\s+lại|phối\s+lại)\b", RegexOptions.IgnoreCase), " remix "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:hát\s+lại)\b", RegexOptions.IgnoreCase), " cover "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:acustico|acustica|acoustique|acústico|acústica)\b", RegexOptions.IgnoreCase), " acoustic "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:làm\s+chậm)\b", RegexOptions.IgnoreCase), " slowed "),
            new KeyValuePair<Regex, string>(new Regex(@"\b(?:tăng\s+tốc)\b", RegexOptions.IgnoreCase), " sped ")
        };

        public static IList<string> SplitArtists(string channelName)
        {
            if (string.IsNullOrWhiteSpace(channelName))
                return new List<string>();

            string cleaned = TopicSuffixRegex.Replace(channelName, string.Empty).Trim();
            if (cleaned.Length > 4 && cleaned.EndsWith("VEVO", StringComparison.Ordinal))
                cleaned = cleaned.Substring(0, cleaned.Length - 4).Trim();

            string[] parts = ArtistSplitRegex.Split(cleaned);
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
            string cleanedTitle = CleanTitleForSearch(title ?? string.Empty);
            string raw = string.IsNullOrEmpty(firstArtist)
                ? cleanedTitle
                : (string.IsNullOrEmpty(cleanedTitle) ? firstArtist : (cleanedTitle + " " + firstArtist));

            string q = InlineFeaturingPrefixRegex.Replace(raw, " ");
            q = ConnectorCleanupRegex.Replace(q, " ");
            q = Regex.Replace(q, @"[()\[\]（）【】]", "");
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
            string canonical = text ?? string.Empty;
            for (int i = 0; i < LocalizedVersionReplacements.Length; i++)
            {
                canonical = LocalizedVersionReplacements[i].Key.Replace(canonical, LocalizedVersionReplacements[i].Value);
            }

            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in Words(canonical))
            {
                if (VersionWords.Contains(w)) tags.Add(w);
            }
            return tags;
        }

        private static HashSet<string> TitleWords(string title)
        {
            string cleaned = CleanTitleForMatching(title ?? string.Empty);
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string w in Words(cleaned))
            {
                if (FeaturingWords.Contains(w)) break;
                if (!DecorationWords.Contains(w)) set.Add(w);
            }
            return set;
        }

        private static string CleanTitleForSearch(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;

            string result = BracketSegmentRegex.Replace(title, m =>
            {
                string inner = m.Groups[1].Value;
                if (IsAllDecorationWords(Words(inner)))
                    return " ";

                Match featMatch = BracketFeaturingPrefixRegex.Match(inner);
                if (featMatch.Success)
                {
                    string rest = featMatch.Groups[1].Value.Trim();
                    return string.IsNullOrEmpty(rest) ? " " : (" " + rest + " ");
                }
                return StripDecorationBracketInner(inner);
            });

            result = StripTrailingDecorationDash(result);
            return Regex.Replace(result, @"\s+", " ").Trim();
        }

        private static string CleanTitleForMatching(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return string.Empty;

            string result = BracketSegmentRegex.Replace(title, m =>
            {
                string inner = m.Groups[1].Value;
                if (BracketFeaturingPrefixRegex.IsMatch(inner))
                    return " ";

                string canonical = inner;
                for (int i = 0; i < LocalizedVersionReplacements.Length; i++)
                {
                    canonical = LocalizedVersionReplacements[i].Key.Replace(canonical, LocalizedVersionReplacements[i].Value);
                }
                return StripDecorationBracketInner(canonical);
            });

            result = StripTrailingDecorationDash(result);
            result = InlineLocalizedFeaturingTailRegex.Replace(result, string.Empty);
            for (int i = 0; i < LocalizedVersionReplacements.Length; i++)
            {
                result = LocalizedVersionReplacements[i].Key.Replace(result, LocalizedVersionReplacements[i].Value);
            }
            return result;
        }

        private static bool IsAllDecorationWords(List<string> words)
        {
            if (words == null || words.Count == 0) return false;
            for (int i = 0; i < words.Count; i++)
            {
                if (!BracketDecorationWords.Contains(words[i])) return false;
            }
            return true;
        }

        private static string StripDecorationBracketInner(string inner)
        {
            List<string> words = Words(inner);
            if (words.Count == 0) return " ";

            bool allDecoration = true;
            bool hasVersion = false;
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i];
                if (VersionWords.Contains(w)) hasVersion = true;
                if (!BracketDecorationWords.Contains(w)) allDecoration = false;
            }

            if (allDecoration) return " ";

            if (hasVersion)
            {
                var kept = new List<string>(words.Count);
                for (int i = 0; i < words.Count; i++)
                {
                    string w = words[i];
                    if (!BracketDecorationWords.Contains(w))
                        kept.Add(w);
                }
                return kept.Count > 0 ? (" " + string.Join(" ", kept) + " ") : " ";
            }

            return " " + inner + " ";
        }

        private static string StripTrailingDecorationDash(string title)
        {
            string current = title;
            for (int pass = 0; pass < 3; pass++)
            {
                Match dash = TrailingDashSuffixRegex.Match(current);
                if (!dash.Success) break;
                List<string> tailWords = Words(dash.Groups[1].Value);
                if (tailWords.Count == 0) break;

                bool allDecoration = true;
                for (int i = 0; i < tailWords.Count; i++)
                {
                    if (!BracketDecorationWords.Contains(tailWords[i]))
                    {
                        allDecoration = false;
                        break;
                    }
                }
                if (!allDecoration) break;
                current = current.Substring(0, dash.Index).TrimEnd();
            }
            return current;
        }

        private static bool SameName(string a, string b)
        {
            if (Dice(new HashSet<string>(Words(a), StringComparer.Ordinal),
                     new HashSet<string>(Words(b), StringComparer.Ordinal)) >= MinNameSimilarity)
            {
                return true;
            }

            string ca = CompactAlnum(a);
            string cb = CompactAlnum(b);
            return ca.Length >= 3 && string.Equals(ca, cb, StringComparison.Ordinal);
        }

        private static string CompactAlnum(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            string lower = text.ToLowerInvariant();
            var sb = new StringBuilder(lower.Length);
            for (int i = 0; i < lower.Length; i++)
            {
                char ch = lower[i];
                if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            }
            return sb.ToString();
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
