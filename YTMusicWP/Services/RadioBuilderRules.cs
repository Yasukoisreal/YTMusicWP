using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace YTMusicWP.Services
{
    public enum RadioSeedKind
    {
        Artist,
        Song,
        Genre
    }

    public enum RadioChipIcon
    {
        None,
        Familiar,
        Blend,
        Discover
    }

    public enum RadioTuningStyle
    {
        Segmented,
        Circles,
        Chips
    }

    public sealed class RadioSeed
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string ThumbnailUrl { get; set; }
        public string Token { get; set; }
        public RadioSeedKind Kind { get; set; }
    }

    public sealed class RadioChip
    {
        public string Label { get; set; }
        public string Id { get; set; }
        public RadioChipIcon Icon { get; set; }
    }

    public sealed class RadioChipGroup
    {
        public bool Required { get; set; }
        public List<RadioChip> Chips { get; set; }
        public string InitialChipId { get; set; }
    }

    public sealed class RadioTuningSection
    {
        public string Title { get; set; }
        public RadioTuningStyle Style { get; set; }
        public List<RadioChipGroup> Groups { get; set; }
    }

    public sealed class RadioBuilderPageData
    {
        public string Title { get; set; }
        public string TuneLabel { get; set; }
        public string TuningTitle { get; set; }
        public string DoneLabel { get; set; }
        public List<RadioSeed> Seeds { get; set; }
        public List<RadioTuningSection> Sections { get; set; }
        public Dictionary<string, List<RadioSeed>> Related { get; set; }
    }

    /// <summary>
    /// Pure radio builder token formatting, tuning-id assembly, taste/local seed merging,
    /// and 3-column grid trimming rules mirroring SimpMusic 2.7.0 (zero WinRT/JSON dependencies).
    /// </summary>
    public static class RadioBuilderRules
    {
        public const string Prefix = "RDAT";
        private static readonly Regex GenrePlaylistPattern = new Regex("^RDAT(G[A-Za-z0-9_-]+?E)");

        /// <summary>
        /// Converts a WEB_REMIX tastebuilder `selectionFormValue` (e.g. "tastebuilder_selection=/m/0gjdn4c")
        /// into an artist radio seed token (`RDATa0gjdn4cEz`). Returns null if empty/invalid.
        /// </summary>
        public static string FormatTasteArtistToken(string selectionFormValue)
        {
            if (string.IsNullOrEmpty(selectionFormValue)) return null;

            int eq = selectionFormValue.IndexOf('=');
            string path = eq >= 0 ? selectionFormValue.Substring(eq + 1) : selectionFormValue;
            int slash = path.LastIndexOf('/');
            string kgId = (slash >= 0 ? path.Substring(slash + 1) : path).Trim();
            if (string.IsNullOrEmpty(kgId)) return null;

            string token = Prefix + "a" + kgId + "E";
            return token.Length == 13 ? token + "z" : token;
        }

        /// <summary>
        /// Formats a song video ID into a single-song radio seed token (`RDATv&lt;videoId&gt;`).
        /// </summary>
        public static string FormatSongSeedToken(string videoId)
        {
            if (string.IsNullOrWhiteSpace(videoId) || videoId.StartsWith("LOCAL:", StringComparison.Ordinal))
                return null;
            return Prefix + "v" + videoId.Trim();
        }

        /// <summary>
        /// Extracts a standalone genre seed token (`RDATG&lt;id&gt;E`) from a /next chip playlistId
        /// (`RDATG&lt;id&gt;Ev&lt;videoId&gt;`), or null if the playlistId is not a genre chip.
        /// </summary>
        public static string ExtractGenreSeedToken(string playlistId)
        {
            if (string.IsNullOrEmpty(playlistId)) return null;
            Match m = GenrePlaylistPattern.Match(playlistId);
            if (!m.Success) return null;
            return Prefix + m.Groups[1].Value;
        }

        /// <summary>
        /// Builds the combined `RDAT...` radio playlist ID from picked seed tokens and selected chip IDs
        /// (chip IDs listed in section/group display order; encoded in reverse order as required by `/next`).
        /// Returns null when no valid seeds are selected.
        /// </summary>
        public static string BuildRadioId(IList<string> seedTokens, IList<string> selectedChipIds)
        {
            if (seedTokens == null || seedTokens.Count == 0) return null;

            var genres = new List<string>();
            var artists = new List<string>();
            var songs = new List<string>();

            for (int i = 0; i < seedTokens.Count; i++)
            {
                string raw = seedTokens[i];
                if (string.IsNullOrEmpty(raw)) continue;
                string part = raw.StartsWith(Prefix, StringComparison.Ordinal) ? raw.Substring(Prefix.Length) : raw;
                if (string.IsNullOrEmpty(part)) continue;

                char head = part[0];
                if (head == 'G')
                {
                    genres.Add(part);
                }
                else if (head == 'a')
                {
                    int lastE = part.LastIndexOf('E');
                    string kgId = lastE > 1 ? part.Substring(1, lastE - 1) : part.Substring(1);
                    if (!string.IsNullOrEmpty(kgId)) artists.Add(kgId);
                }
                else if (head == 'v')
                {
                    songs.Add(part);
                }
            }

            if (genres.Count == 0 && artists.Count == 0 && songs.Count == 0) return null;

            var sb = new StringBuilder();
            sb.Append(Prefix);
            for (int i = 0; i < genres.Count; i++)
            {
                sb.Append(genres[i]);
            }

            if (selectedChipIds != null)
            {
                for (int i = selectedChipIds.Count - 1; i >= 0; i--)
                {
                    string raw = selectedChipIds[i];
                    if (string.IsNullOrEmpty(raw)) continue;
                    string code = raw.StartsWith(Prefix, StringComparison.Ordinal) ? raw.Substring(Prefix.Length) : raw;
                    if (string.IsNullOrEmpty(code) || string.Equals(code, "z", StringComparison.Ordinal)) continue;
                    sb.Append(code);
                }
            }

            if (artists.Count > 0)
            {
                for (int i = 0; i < artists.Count; i++)
                {
                    sb.Append(i == 0 ? 'a' : 'I').Append(artists[i]);
                }
                sb.Append('E');
            }

            for (int i = 0; i < songs.Count; i++)
            {
                sb.Append(songs[i]);
            }

            string id = sb.ToString();
            return id.Length == 13 ? id + "z" : id;
        }

        /// <summary>
        /// Replaces regional artists with signed-in Taste Builder heads (mapping related artists
        /// while filtering regional padding), appends local song + genre seeds, deduplicates by token,
        /// and shuffles the combined pool.
        /// </summary>
        public static void MergeTasteAndLocalSeeds(
            RadioBuilderPageData page,
            IList<IList<RadioSeed>> tasteLists,
            IList<RadioSeed> songSeeds,
            IList<RadioSeed> genreSeeds,
            Random rng = null)
        {
            if (page == null) return;

            var baseSeeds = page.Seeds ?? new List<RadioSeed>();
            var relatedMap = new Dictionary<string, List<RadioSeed>>(StringComparer.Ordinal);
            IList<RadioSeed> artistSeeds = baseSeeds;

            if (tasteLists != null && tasteLists.Count > 0)
            {
                var regional = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < baseSeeds.Count; i++)
                {
                    string tok = baseSeeds[i] != null ? StripTrailingZ(baseSeeds[i].Token) : null;
                    if (!string.IsNullOrEmpty(tok)) regional.Add(tok);
                }

                var heads = new List<RadioSeed>();
                var seenHeadTokens = new HashSet<string>(StringComparer.Ordinal);

                for (int i = 0; i < tasteLists.Count; i++)
                {
                    var list = tasteLists[i];
                    if (list == null || list.Count == 0 || list[0] == null) continue;
                    var head = list[0];
                    if (regional.Contains(StripTrailingZ(head.Token))) continue;

                    if (seenHeadTokens.Add(head.Token))
                    {
                        heads.Add(head);
                    }

                    if (!relatedMap.ContainsKey(head.Token))
                    {
                        var relList = new List<RadioSeed>();
                        for (int j = 1; j < list.Count; j++)
                        {
                            var candidate = list[j];
                            if (candidate == null || regional.Contains(StripTrailingZ(candidate.Token))) continue;
                            relList.Add(candidate);
                        }
                        relatedMap[head.Token] = relList;
                    }
                }

                if (heads.Count > 0)
                {
                    artistSeeds = heads;
                }
            }

            var combined = new List<RadioSeed>(artistSeeds.Count + (songSeeds != null ? songSeeds.Count : 0) + (genreSeeds != null ? genreSeeds.Count : 0));
            var seenTokens = new HashSet<string>(StringComparer.Ordinal);

            AddUnique(combined, seenTokens, artistSeeds);
            AddUnique(combined, seenTokens, songSeeds);
            AddUnique(combined, seenTokens, genreSeeds);

            var random = rng ?? new Random();
            for (int i = combined.Count - 1; i > 0; i--)
            {
                int swap = random.Next(i + 1);
                RadioSeed tmp = combined[i];
                combined[i] = combined[swap];
                combined[swap] = tmp;
            }

            page.Seeds = combined;
            page.Related = relatedMap;
        }

        /// <summary>
        /// Drops the minimum trailing unpicked Artist seeds so the seed grid ends cleanly on a full row.
        /// Returns the original list untouched if there are not enough unpicked artists.
        /// </summary>
        public static List<RadioSeed> TrimToFullRows(IList<RadioSeed> seeds, int columns, ISet<string> pickedTokens)
        {
            var list = new List<RadioSeed>(seeds != null ? seeds.Count : 0);
            if (seeds == null || seeds.Count == 0) return list;

            for (int i = 0; i < seeds.Count; i++) list.Add(seeds[i]);
            if (columns <= 1) return list;

            int extra = list.Count % columns;
            if (extra == 0) return list;

            var dropIndices = new List<int>(extra);
            for (int i = list.Count - 1; i >= 0 && dropIndices.Count < extra; i--)
            {
                var item = list[i];
                if (item != null && item.Kind == RadioSeedKind.Artist &&
                    (pickedTokens == null || !pickedTokens.Contains(item.Token)))
                {
                    dropIndices.Add(i);
                }
            }

            if (dropIndices.Count < extra) return list;

            for (int i = 0; i < dropIndices.Count; i++)
            {
                list.RemoveAt(dropIndices[i]);
            }
            return list;
        }

        private static string StripTrailingZ(string token)
        {
            if (string.IsNullOrEmpty(token)) return string.Empty;
            return token.EndsWith("z", StringComparison.Ordinal) ? token.Substring(0, token.Length - 1) : token;
        }

        private static void AddUnique(List<RadioSeed> dest, HashSet<string> seen, IList<RadioSeed> source)
        {
            if (source == null) return;
            for (int i = 0; i < source.Count; i++)
            {
                var item = source[i];
                if (item != null && !string.IsNullOrEmpty(item.Token) && seen.Add(item.Token))
                {
                    dest.Add(item);
                }
            }
        }
    }
}
