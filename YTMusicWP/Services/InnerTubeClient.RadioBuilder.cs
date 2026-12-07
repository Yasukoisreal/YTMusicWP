using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using YTMusicWP.Services;

namespace YTMusicWP
{
    public static partial class InnerTubeClient
    {
        private const string AndroidMusicBrowseUrl = "https://music.youtube.com/youtubei/v1/browse?key=AIzaSyAOghZGza2MQSZkY_zfZ370N-PUdXEo8AI&prettyPrint=false";
        private const string AndroidMusicClientVersion = "7.27.52";
        private const string AndroidMusicUserAgent = "com.google.android.apps.youtube.music/7.27.52 (Linux; U; Android 11) gzip";

        private static JObject BuildAndroidMusicContext(string visitorData)
        {
            var client = new JObject
            {
                ["clientName"] = "ANDROID_MUSIC",
                ["clientVersion"] = AndroidMusicClientVersion,
                ["osName"] = "Android",
                ["osVersion"] = "11",
                ["hl"] = CurrentLanguage,
                ["gl"] = CurrentRegion
            };
            if (!string.IsNullOrEmpty(visitorData))
                client["visitorData"] = visitorData;

            return new JObject { ["client"] = client };
        }

        private static JObject ExtractRadioBuilderModelFromStream(Stream stream)
        {
            if (stream == null) return null;
            using (var reader = new StreamReader(stream))
            using (var jsonReader = new Newtonsoft.Json.JsonTextReader(reader))
            {
                while (jsonReader.Read())
                {
                    if (jsonReader.TokenType == Newtonsoft.Json.JsonToken.PropertyName &&
                        string.Equals(jsonReader.Value as string, "musicRadioBuilderModel", StringComparison.Ordinal))
                    {
                        if (jsonReader.Read() && jsonReader.TokenType == Newtonsoft.Json.JsonToken.StartObject)
                        {
                            var model = JObject.Load(jsonReader);
                            return new JObject { ["musicRadioBuilderModel"] = model };
                        }
                    }
                }
            }
            return null;
        }

        private static async Task<JObject> TryPostAndroidMusicDirectAsync(string jsonBody, string visitorData)
        {
            try
            {
                // Direct hostname URL (NO SecureDnsResolver IP rewrite) because System.Net.Http.HttpClient
                // cannot ignore InvalidName TLS mismatches on IP literals.
                using (var request = new HttpRequestMessage(HttpMethod.Post, AndroidMusicBrowseUrl))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", AndroidMusicUserAgent);
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Name", "21");
                    request.Headers.TryAddWithoutValidation("X-YouTube-Client-Version", AndroidMusicClientVersion);
                    if (!string.IsNullOrEmpty(CurrentLanguage))
                        request.Headers.TryAddWithoutValidation("Accept-Language", CurrentLanguage);
                    if (!string.IsNullOrEmpty(visitorData))
                        request.Headers.TryAddWithoutValidation("X-Goog-Visitor-Id", visitorData);

                    request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                    using (var resp = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            System.Diagnostics.Debug.WriteLine("[RadioBuilder] Direct _client HTTP " + (int)resp.StatusCode);
                            return null;
                        }
                        using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            return ExtractRadioBuilderModelFromStream(stream);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[RadioBuilder] Direct _client error: " + ex.Message);
                return null;
            }
        }

        private static async Task<JObject> TryPostAndroidMusicWinrtAsync(string jsonBody, string visitorData)
        {
            try
            {
                var resolved = await Services.SecureDnsResolver.RewriteUrlAsync(AndroidMusicBrowseUrl).ConfigureAwait(false);
                using (var request = new Windows.Web.Http.HttpRequestMessage(Windows.Web.Http.HttpMethod.Post, new Uri(resolved.Url)))
                {
                    if (resolved.WasResolved && !string.IsNullOrEmpty(resolved.OriginalHost))
                    {
                        request.Headers.Host = new Windows.Networking.HostName(resolved.OriginalHost);
                    }
                    request.Headers.TryAppendWithoutValidation("User-Agent", AndroidMusicUserAgent);
                    request.Headers.TryAppendWithoutValidation("X-YouTube-Client-Name", "21");
                    request.Headers.TryAppendWithoutValidation("X-YouTube-Client-Version", AndroidMusicClientVersion);
                    if (!string.IsNullOrEmpty(CurrentLanguage))
                        request.Headers.TryAppendWithoutValidation("Accept-Language", CurrentLanguage);
                    if (!string.IsNullOrEmpty(visitorData))
                        request.Headers.TryAppendWithoutValidation("X-Goog-Visitor-Id", visitorData);

                    request.Content = new Windows.Web.Http.HttpStringContent(
                        jsonBody,
                        Windows.Storage.Streams.UnicodeEncoding.Utf8,
                        "application/json");

                    // Always pair SecureDnsResolver IP rewrites with GetWinrtDirectIpClient (tolerates InvalidName on IP literal).
                    var client = resolved.WasResolved ? GetWinrtDirectIpClient() : GetWinrtClient();
                    using (var resp = await client.SendRequestAsync(request, Windows.Web.Http.HttpCompletionOption.ResponseHeadersRead).AsTask().ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            System.Diagnostics.Debug.WriteLine("[RadioBuilder] WinRT client HTTP " + (int)resp.StatusCode);
                            return null;
                        }
                        using (var stream = await resp.Content.ReadAsInputStreamAsync().AsTask().ConfigureAwait(false))
                        using (var netStream = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream))
                        {
                            return ExtractRadioBuilderModelFromStream(netStream);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[RadioBuilder] WinRT client error: " + ex.Message);
                return null;
            }
        }

        private static async Task<JObject> PostAndroidMusicBrowseSignedOutAsync(string browseId, string visitorData)
        {
            var body = new JObject
            {
                ["context"] = BuildAndroidMusicContext(visitorData),
                ["browseId"] = browseId
            };
            string jsonBody = body.ToString(Newtonsoft.Json.Formatting.None);

            // Prefer WinRT DoH path first when DNS bypass is active (also handles WP8.1 TLS 1.2 + gzip natively),
            // and fall back to cookie-free _client if WinRT fails or returns HTTP 400.
            JObject result = await TryPostAndroidMusicWinrtAsync(jsonBody, visitorData).ConfigureAwait(false);
            if (result != null) return result;

            return await TryPostAndroidMusicDirectAsync(jsonBody, visitorData).ConfigureAwait(false);
        }

        public static async Task<RadioBuilderPageData> GetRadioBuilderAsync(IList<RadioSeed> localSongSeeds = null, int maxGenreQueries = 5)
        {
            string vd = await GetVisitorDataAsync().ConfigureAwait(false);

            Task<JObject> builderTask = PostAndroidMusicBrowseSignedOutAsync("FEmusic_radio_builder", vd);
            Task<IList<IList<RadioSeed>>> tasteTask = HasCookieAuth
                ? FetchTasteBuilderArtistsAsync(vd)
                : Task.FromResult<IList<IList<RadioSeed>>>(null);
            Task<List<RadioSeed>> genresTask = FetchRadioGenresForSongsAsync(localSongSeeds, maxGenreQueries, vd);

            await Task.WhenAll(builderTask, tasteTask, genresTask).ConfigureAwait(false);

            JObject builderRoot = builderTask.Result;
            var page = ParseRadioBuilderPage(builderRoot);
            if (page == null) return null;

            RadioBuilderRules.MergeTasteAndLocalSeeds(page, tasteTask.Result, localSongSeeds, genresTask.Result);
            return page;
        }

        private static async Task<IList<IList<RadioSeed>>> FetchTasteBuilderArtistsAsync(string vd)
        {
            try
            {
                var body = new JObject
                {
                    ["context"] = BuildMusicContext(vd),
                    ["browseId"] = "FEmusic_tastebuilder"
                };
                JObject root = await FetchBrowseJsonAsync(body, null).ConfigureAwait(false);
                return ParseTasteArtists(root);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<List<RadioSeed>> FetchRadioGenresForSongsAsync(IList<RadioSeed> songSeeds, int maxQueries, string vd)
        {
            var result = new List<RadioSeed>();
            if (songSeeds == null || songSeeds.Count == 0 || maxQueries <= 0) return result;

            var tasks = new List<Task<List<RadioSeed>>>();
            int count = Math.Min(maxQueries, songSeeds.Count);
            for (int i = 0; i < count; i++)
            {
                var seed = songSeeds[i];
                if (seed == null || string.IsNullOrEmpty(seed.Token) || !seed.Token.StartsWith("RDATv", StringComparison.Ordinal))
                    continue;
                string videoId = seed.Token.Substring(5);
                if (!string.IsNullOrEmpty(videoId))
                {
                    tasks.Add(FetchGenreChipsForVideoAsync(videoId, vd));
                }
            }

            if (tasks.Count == 0) return result;
            var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int b = 0; b < batches.Length; b++)
            {
                var batch = batches[b];
                if (batch == null) continue;
                for (int i = 0; i < batch.Count; i++)
                {
                    var g = batch[i];
                    if (g != null && !string.IsNullOrEmpty(g.Token) && seen.Add(g.Token))
                    {
                        result.Add(g);
                    }
                }
            }
            return result;
        }

        private static async Task<List<RadioSeed>> FetchGenreChipsForVideoAsync(string videoId, string vd)
        {
            try
            {
                var body = new JObject
                {
                    ["context"] = BuildMusicContext(vd),
                    ["videoId"] = videoId,
                    ["playlistId"] = "RDAMVM" + videoId,
                    ["isAudioOnly"] = true
                };
                JObject root = await PostInnerTubeAsync("https://music.youtube.com/youtubei/v1/next?prettyPrint=false", body, true).ConfigureAwait(false);
                return ParseGenreChips(root);
            }
            catch
            {
                return new List<RadioSeed>(0);
            }
        }

        public static RadioBuilderPageData ParseRadioBuilderPage(JObject root)
        {
            if (root == null) return null;
            JObject model = FindPropertyObjectRecursive(root, "musicRadioBuilderModel");
            if (model == null) return null;

            var gridItems = model.SelectToken("seedGrid.items") as JArray;
            var seeds = new List<RadioSeed>();
            if (gridItems != null)
            {
                foreach (var item in gridItems)
                {
                    string token = item["opaqueToken"]?.ToString();
                    string title = item["title"]?.ToString();
                    if (string.IsNullOrEmpty(token) || !token.StartsWith(RadioBuilderRules.Prefix, StringComparison.Ordinal) || string.IsNullOrEmpty(title))
                        continue;

                    string thumb = null;
                    var sources = item.SelectToken("musicThumbnail.image.sources") as JArray;
                    if (sources != null && sources.Count > 0)
                    {
                        thumb = sources[sources.Count - 1]["url"]?.ToString();
                    }

                    string style = item["style"]?.ToString();
                    var kind = style == "SELECTABLE_THUMBNAIL_ITEM_STYLE_ARTIST" ? RadioSeedKind.Artist : RadioSeedKind.Song;
                    seeds.Add(new RadioSeed
                    {
                        Title = title,
                        ThumbnailUrl = thumb,
                        Token = token,
                        Kind = kind
                    });
                }
            }
            if (seeds.Count == 0) return null;

            var initialChips = new List<KeyValuePair<string, string>>();
            var selectedArr = model.SelectToken("formSchema.initialValues.selectedChips") as JArray;
            if (selectedArr != null)
            {
                foreach (var chip in selectedArr)
                {
                    string chipId = chip["chipId"]?.ToString();
                    string chipLabel = chip["chipLabel"]?.ToString() ?? string.Empty;
                    if (!string.IsNullOrEmpty(chipId))
                    {
                        initialChips.Add(new KeyValuePair<string, string>(chipId, chipLabel));
                    }
                }
            }

            JObject tuningData = model.SelectToken("tuningPage.data") as JObject;
            var sections = new List<RadioTuningSection>();
            var tuningSectionsArr = tuningData != null ? tuningData["tuningSections"] as JArray : null;
            if (tuningSectionsArr != null)
            {
                foreach (var secTok in tuningSectionsArr)
                {
                    var secObj = secTok as JObject;
                    if (secObj == null) continue;

                    string chipStyle = null;
                    var groups = new List<RadioChipGroup>();
                    var groupsArr = secObj["tuningChipGroups"] as JArray;
                    if (groupsArr != null)
                    {
                        foreach (var grpTok in groupsArr)
                        {
                            var grpObj = grpTok as JObject;
                            if (grpObj == null) continue;

                            var chips = new List<RadioChip>();
                            var chipsArr = grpObj["chips"] as JArray;
                            if (chipsArr != null)
                            {
                                foreach (var chipTok in chipsArr)
                                {
                                    string label = chipTok["chipLabel"]?.ToString();
                                    string id = chipTok["chipId"]?.ToString();
                                    if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(id) || !id.StartsWith(RadioBuilderRules.Prefix, StringComparison.Ordinal))
                                        continue;

                                    if (chipStyle == null) chipStyle = chipTok["chipStyle"]?.ToString();

                                    RadioChipIcon icon = RadioChipIcon.None;
                                    string iconVar = chipTok["iconVariant"]?.ToString();
                                    if (iconVar == "MUSIC_CHIP_ICON_VARIANT_FAMILIAR") icon = RadioChipIcon.Familiar;
                                    else if (iconVar == "MUSIC_CHIP_ICON_VARIANT_BLEND") icon = RadioChipIcon.Blend;
                                    else if (iconVar == "MUSIC_CHIP_ICON_VARIANT_DISCOVER") icon = RadioChipIcon.Discover;

                                    chips.Add(new RadioChip { Label = label, Id = id, Icon = icon });
                                }
                            }
                            if (chips.Count == 0) continue;

                            bool required = grpObj["requiredChoice"] != null && grpObj["requiredChoice"].Value<bool>();
                            string initialId = null;
                            for (int c = 0; c < chips.Count && initialId == null; c++)
                            {
                                for (int k = 0; k < initialChips.Count; k++)
                                {
                                    if (string.Equals(initialChips[k].Key, chips[c].Id, StringComparison.Ordinal) &&
                                        string.Equals(initialChips[k].Value, chips[c].Label, StringComparison.Ordinal))
                                    {
                                        initialId = chips[c].Id;
                                        break;
                                    }
                                }
                            }
                            if (initialId == null && required) initialId = chips[0].Id;

                            groups.Add(new RadioChipGroup
                            {
                                Required = required,
                                Chips = chips,
                                InitialChipId = initialId
                            });
                        }
                    }
                    if (groups.Count == 0) continue;

                    RadioTuningStyle style = RadioTuningStyle.Chips;
                    if (!string.IsNullOrEmpty(chipStyle))
                    {
                        if (chipStyle.Contains("MEDIUM_ROUNDED")) style = RadioTuningStyle.Segmented;
                        else if (chipStyle.Contains("LARGE_ROUND")) style = RadioTuningStyle.Circles;
                    }

                    sections.Add(new RadioTuningSection
                    {
                        Title = secObj["sectionTitle"]?.ToString() ?? string.Empty,
                        Style = style,
                        Groups = groups
                    });
                }
            }

            return new RadioBuilderPageData
            {
                Title = model["title"]?.ToString() ?? "Pick music",
                TuneLabel = model.SelectToken("tuningPageButton.title")?.ToString() ?? "Tune",
                TuningTitle = tuningData != null ? (tuningData["title"]?.ToString() ?? "Adjust") : "Adjust",
                DoneLabel = tuningData != null ? (tuningData.SelectToken("playbackButton.title")?.ToString() ?? "Done") : "Done",
                Seeds = seeds,
                Sections = sections,
                Related = new Dictionary<string, List<RadioSeed>>(StringComparer.Ordinal)
            };
        }

        public static IList<IList<RadioSeed>> ParseTasteArtists(JObject root)
        {
            var lists = new List<IList<RadioSeed>>();
            if (root == null) return lists;

            var renderers = new List<JObject>();
            CollectPropertyObjectsRecursive(root, "tastebuilderItemListRenderer", renderers);
            foreach (var listObj in renderers)
            {
                var contents = listObj["contents"] as JArray;
                if (contents == null || contents.Count == 0) continue;

                var parsed = new List<RadioSeed>();
                bool firstFailed = false;
                for (int i = 0; i < contents.Count; i++)
                {
                    var itemObj = contents[i]["tastebuilderItemRenderer"] as JObject;
                    var seed = ParseTasteArtistItem(itemObj);
                    if (seed == null)
                    {
                        if (i == 0)
                        {
                            firstFailed = true;
                            break;
                        }
                        continue;
                    }
                    parsed.Add(seed);
                }

                if (!firstFailed && parsed.Count > 0)
                {
                    lists.Add(parsed);
                }
            }

            return lists;
        }

        private static RadioSeed ParseTasteArtistItem(JObject item)
        {
            if (item == null) return null;
            string token = RadioBuilderRules.FormatTasteArtistToken(item["selectionFormValue"]?.ToString());
            if (string.IsNullOrEmpty(token)) return null;

            string title = item.SelectToken("title.runs[0].text")?.ToString();
            if (string.IsNullOrWhiteSpace(title)) return null;

            string thumb = null;
            var thumbs = item.SelectToken("thumbnailRenderer.musicArtistThumbnailRenderer.thumbnail.thumbnails") as JArray;
            if (thumbs != null && thumbs.Count > 0)
            {
                thumb = thumbs[thumbs.Count - 1]["url"]?.ToString();
            }

            return new RadioSeed
            {
                Title = title.Trim(),
                ThumbnailUrl = thumb,
                Token = token,
                Kind = RadioSeedKind.Artist
            };
        }

        public static List<RadioSeed> ParseGenreChips(JObject root)
        {
            var genres = new List<RadioSeed>();
            if (root == null) return genres;

            var chipObjects = new List<JObject>();
            CollectPropertyObjectsRecursive(root, "chipCloudChipRenderer", chipObjects);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var chip in chipObjects)
            {
                string playlistId = FindFirstStringPropertyRecursive(chip, "playlistId");
                string token = RadioBuilderRules.ExtractGenreSeedToken(playlistId);
                if (string.IsNullOrEmpty(token)) continue;

                var runs = chip.SelectToken("text.runs") as JArray;
                if (runs == null || runs.Count == 0) continue;

                var sb = new StringBuilder();
                foreach (var run in runs)
                {
                    string part = run["text"]?.ToString();
                    if (!string.IsNullOrEmpty(part)) sb.Append(part);
                }
                string label = sb.ToString().Trim();
                if (string.IsNullOrEmpty(label) || !seen.Add(token)) continue;

                genres.Add(new RadioSeed
                {
                    Title = label,
                    ThumbnailUrl = null,
                    Token = token,
                    Kind = RadioSeedKind.Genre
                });
            }

            return genres;
        }

        private static JObject FindPropertyObjectRecursive(JToken token, string propertyName)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var direct = obj[propertyName] as JObject;
                if (direct != null) return direct;
                foreach (var prop in obj.Properties())
                {
                    var found = FindPropertyObjectRecursive(prop.Value, propertyName);
                    if (found != null) return found;
                }
                return null;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    var found = FindPropertyObjectRecursive(arr[i], propertyName);
                    if (found != null) return found;
                }
            }
            return null;
        }

        private static void CollectPropertyObjectsRecursive(JToken token, string propertyName, List<JObject> results)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var direct = obj[propertyName] as JObject;
                if (direct != null) results.Add(direct);
                foreach (var prop in obj.Properties())
                {
                    CollectPropertyObjectsRecursive(prop.Value, propertyName, results);
                }
                return;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    CollectPropertyObjectsRecursive(arr[i], propertyName, results);
                }
            }
        }

        private static string FindFirstStringPropertyRecursive(JToken token, string propertyName)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var direct = obj[propertyName] as JValue;
                if (direct != null && direct.Type == JTokenType.String)
                {
                    return direct.Value<string>();
                }
                foreach (var prop in obj.Properties())
                {
                    string found = FindFirstStringPropertyRecursive(prop.Value, propertyName);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
                return null;
            }
            var arr = token as JArray;
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    string found = FindFirstStringPropertyRecursive(arr[i], propertyName);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
            return null;
        }
    }
}
