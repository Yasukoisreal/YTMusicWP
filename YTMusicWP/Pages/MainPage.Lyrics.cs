using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using YTMusicWP.Services;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        // ── Word-by-Word Synchronized Lyrics Brushes (Apple Music & SimpMusic v2.2.0 Parity) ──
        // Pending: future words/characters waiting to be sung (~36% opacity)
        private static readonly SolidColorBrush _lyricPendingBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(92, 255, 255, 255));
        // Flare Head: character immediately ahead of the travelling light (~55% opacity)
        private static readonly SolidColorBrush _lyricFlareHeadBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 255, 255, 255));
        // Travelling Spotlight: the exact character being sung right now (100% pure blazing white flare)
        private static readonly SolidColorBrush _lyricSpotlightBrush = new SolidColorBrush(Windows.UI.Colors.White);
        // Flare Tail: character that just finished being sung (~92% opacity wake)
        private static readonly SolidColorBrush _lyricFlareTailBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(235, 255, 255, 255));
        // Past: words/characters already sung and settled (~78% clean soft white)
        private static readonly SolidColorBrush _lyricPastBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 255, 255, 255));

        // Interlude Dots • • •:
        private static readonly SolidColorBrush _lyricDotActiveBrush = new SolidColorBrush(Windows.UI.Colors.White);
        private static readonly SolidColorBrush _lyricDotPastBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(180, 255, 255, 255));
        private static readonly SolidColorBrush _lyricDotPendingBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(92, 255, 255, 255));

        private struct LyricCharInfo
        {
            public TimeSpan StartTime;
            public TimeSpan EndTime;
            public int WordIndex;
        }


        // ── Spicy-Lyrics-style per-word animation overlay ──
        // Run trong TextBlock không có transform riêng, nên khi một dòng word-by-word được hát, ta đo vị trí thật
        // của từng từ (TextPointer.GetCharacterRect) rồi phủ lên đúng chỗ đó mỗi từ một TextBlock riêng:
        //   • từ:        gradient trắng quét mượt (mép mềm 20%), phóng 1.00 → 1.045 → 1.00 + nhấc rất nhẹ, dừng kiểu lò xo
        //   • dấu chấm:  nghỉ ở 0.75 / 35% → tới lượt thì nảy lên 1.05 + nhấc + sáng dần; cuối đoạn cả nhóm thu lại rồi biến mất
        // Toàn bộ chạy bằng Storyboard (60fps), timer 60ms chỉ quyết định khi nào từ nào bắt đầu.
        private static readonly Windows.UI.Color _wordDimColor = Windows.UI.Color.FromArgb(92, 255, 255, 255);
        private static readonly SolidColorBrush _wordHiddenBrush = new SolidColorBrush(Windows.UI.Colors.Transparent);
        private static readonly SolidColorBrush _dotBrush = new SolidColorBrush(Windows.UI.Colors.White);

        private sealed class WordVisual
        {
            public TextBlock Text;
            public CompositeTransform Transform;
            public GradientStop LitStop, DimStop;           // null với dấu chấm
            public Windows.UI.Xaml.Media.Animation.Storyboard Anim;
            public TimeSpan Start, End;
            public int State = -1;                           // 0 = chưa hát, 1 = đang hát, 2 = đã hát
        }

        private sealed class WordOverlayState
        {
            public int LineIndex = -1;
            public bool Pending;                             // đã dựng run từng ký tự, chờ layout để đo vị trí từ
            public readonly List<LyricCharInfo> Chars = new List<LyricCharInfo>(128);
            public TextBlock Sharp;
            public Canvas Layer;
            public bool IsInterlude;
            public double BuiltWidth, BuiltFontSize;
            public TimeSpan LineEnd;
            public Windows.UI.Xaml.Media.Animation.Storyboard GroupExit; // chỉ dùng cho dấu chấm
            public bool GroupExitStarted;
            public readonly List<WordVisual> Words = new List<WordVisual>(16);
        }

        // Nhiều dòng chạy song song: dòng hiện tại + dòng vừa qua đang chạy nốt chữ cuối + dòng hát chồng (song ca/bè)
        private readonly List<WordOverlayState> _regularOverlays = new List<WordOverlayState>(3);
        private readonly List<WordOverlayState> _fsOverlays = new List<WordOverlayState>(3);
        private readonly List<int> _liveLineScratch = new List<int>(4);
        private readonly Dictionary<Canvas, Windows.UI.Xaml.Media.Animation.Storyboard> _retiringLayers =
            new Dictionary<Canvas, Windows.UI.Xaml.Media.Animation.Storyboard>();
        private const double RetireFadeMs = 280;

        private DispatcherTimer _lyricsWordTimer;

        private bool TryParseLrcTime(string timeStr, out TimeSpan result)
        {
            return Services.LrcParser.TryParseLrcTime(timeStr, out result);
        }

        private TimeSpan ParseLrcTime(string timeStr)
        {
            return Services.LrcParser.ParseLrcTime(timeStr);
        }
        private class LyricsCacheEntry
        {
            public string Synced { get; set; }
            public string Plain { get; set; }
            public List<LyricLine> Lines { get; set; }
        }

        // ── Lyrics Cache (in-memory LRU, keyed by cleaned title+artist) ──
        private static readonly Dictionary<string, LyricsCacheEntry> _lyricsCache = new Dictionary<string, LyricsCacheEntry>();
        private static readonly List<string> _lyricsCacheOrder = new List<string>();
        private const int MAX_LYRICS_CACHE = 20;

        internal static void ClearLyricsCache()
        {
            try
            {
                _lyricsCache.Clear();
                _lyricsCacheOrder.Clear();
            }
            catch { }
        }

        private async Task UpdateLyricsAsync(string title, string artist)
        {
            var oldLyricsCts = _lyricsCts;
            _lyricsCts = new CancellationTokenSource();
            if (oldLyricsCts != null)
            {
                try { oldLyricsCts.Cancel(); } catch { }
            }
            var token = _lyricsCts.Token;

            currentLyrics.Clear();
            currentLyricIndex = -1;
            _hasWordSyncedLyrics = false;
            _hasEverUpdatedAppleFocus = false;
            StopAllLyricsMotion();
            ClearLitLines();
            ClearMiniLyric();
            UpdateAppleMusicLyricStrip(TimeSpan.Zero, force: true);
            SyncCanvasIdleLyric();
            UpdateLyricsOffsetUI();
            _cachedLyricsScrollViewer = null;
            _cachedFullscreenLyricsScrollViewer = null;
            UpdateWordTimerState();

            LyricsFallbackScrollViewer.Visibility = Visibility.Collapsed;
            LyricsListView.Visibility = Visibility.Visible;
            LyricsLoadingBar.Visibility = Visibility.Visible;

            try
            {
                if (title.StartsWith("LOCAL:"))
                {
                    LyricsFallbackText.Text = "No lyrics for offline files.";
                    LyricsFallbackScrollViewer.Visibility = Visibility.Visible;
                    LyricsListView.Visibility = Visibility.Collapsed;
                    LyricsLoadingBar.Visibility = Visibility.Collapsed;
                    return;
                }

                string cleanTitle = title
                    .Replace(" (Official Video)", "").Replace(" (Lyric Video)", "")
                    .Replace(" (Official Audio)", "").Replace(" (Audio)", "")
                    .Replace(" (Official MV)", "").Replace(" (Official Music Video)", "")
                    .Replace(" (Visualizer)", "").Replace(" (Visualiser)", "")
                    .Replace(" [Official Video]", "").Replace(" [Official Audio]", "")
                    .Replace(" [NCS Release]", "").Replace(" [NCS]", "")
                    .Replace(" (NCS Release)", "").Replace(" (NCS)", "");
                // Strip (feat. ...) and [feat. ...]
                cleanTitle = Regex.Replace(cleanTitle, @"\s*[\(\[](feat\.?|ft\.?|featuring)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
                // Strip trailing (Remix), (Extended Mix), etc.
                cleanTitle = Regex.Replace(cleanTitle, @"\s*[\(\[](?:Remix|Extended Mix|Radio Edit|Sped Up|Slowed)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
                cleanTitle = cleanTitle.Trim();
                string cleanArtist = CleanChannelName(artist);

                // Extract artist from title if needed
                string[] typeLabels = { "Song", "Video", "Artist", "Playlist", "Album", "EP", "Single", "" };
                if (Array.IndexOf(typeLabels, cleanArtist) >= 0)
                {
                    if (title.Contains(" - "))
                    {
                        var parts = title.Split(new[] { " - " }, StringSplitOptions.None);
                        if (parts.Length >= 2)
                        {
                            cleanArtist = parts[0].Trim();
                            cleanTitle = parts[1].Replace(" (Official Video)", "").Replace(" (Lyric Video)", "")
                                .Replace(" (Official Audio)", "").Replace(" (Audio)", "")
                                .Replace(" (Official MV)", "").Trim();
                        }
                    }
                }
                else if (cleanTitle.Contains(" - "))
                {
                    var titleParts = cleanTitle.Split(new[] { " - " }, StringSplitOptions.None);
                    if (titleParts.Length >= 2 && titleParts[0].Trim().Equals(cleanArtist, StringComparison.OrdinalIgnoreCase))
                        cleanTitle = titleParts[1].Trim();
                }

                string cacheKey = (cleanTitle + "|" + cleanArtist).ToLowerInvariant();

                // ── Check Cache First (LRU Touch) ──
                LyricsCacheEntry cachedEntry;
                if (_lyricsCache.TryGetValue(cacheKey, out cachedEntry))
                {
                    _lyricsCacheOrder.Remove(cacheKey);
                    _lyricsCacheOrder.Add(cacheKey);

                    if (cachedEntry.Lines != null && cachedEntry.Lines.Count > 0)
                    {
                        DisplayLoadedLyrics(cachedEntry.Lines);
                        LyricsLoadingBar.Visibility = Visibility.Collapsed;
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(cachedEntry.Synced))
                    {
                        ParseAndDisplaySyncedLyrics(cachedEntry.Synced);
                        LyricsLoadingBar.Visibility = Visibility.Collapsed;
                        return;
                    }
                    if (!string.IsNullOrWhiteSpace(cachedEntry.Plain))
                    {
                        LyricsFallbackText.Text = cachedEntry.Plain;
                        LyricsFallbackScrollViewer.Visibility = Visibility.Visible;
                        LyricsListView.Visibility = Visibility.Collapsed;
                        LyricsLoadingBar.Visibility = Visibility.Collapsed;
                        return;
                    }
                }

                token.ThrowIfCancellationRequested();

                string syncedLyrics = null;
                string plainLyrics = null;

                // Helper: pick best synced lyrics match, preferring duration match and word-synced entries
                double trackDurationSec = 0;
                Func<JArray, double, string[]> pickBestMatch = (arr, dur) =>
                {
                    if (arr == null || arr.Count == 0) return new string[] { null, null, null };

                    JToken bestSynced = null;
                    double bestSyncedDiff = double.MaxValue;
                    bool bestSyncedRich = false;

                    foreach (var item in arr)
                    {
                        string lf = item["lyricsfile"]?.ToString();
                        string s = item["syncedLyrics"]?.ToString();
                        bool hasSynced = !string.IsNullOrWhiteSpace(s) || !string.IsNullOrWhiteSpace(lf);
                        if (!hasSynced) continue;

                        bool isRich = !string.IsNullOrWhiteSpace(lf) ||
                                      (!string.IsNullOrEmpty(s) && s.IndexOf('<') >= 0 && s.IndexOf('>') >= 0);

                        double itemDuration = item["duration"]?.Value<double>() ?? 0;
                        if (dur > 10 && itemDuration > 10)
                        {
                            double diff = Math.Abs(itemDuration - dur);
                            bool betterDiff = diff + 0.01 < bestSyncedDiff;
                            bool preferRichClose = isRich && !bestSyncedRich && diff <= Math.Min(3.0, bestSyncedDiff + 2.0);
                            if (bestSynced == null || betterDiff || preferRichClose)
                            {
                                bestSyncedDiff = diff;
                                bestSynced = item;
                                bestSyncedRich = isRich;
                            }
                        }
                        else if (bestSynced == null || (isRich && !bestSyncedRich && bestSyncedDiff >= 999))
                        {
                            bestSynced = item;
                            bestSyncedDiff = 999;
                            bestSyncedRich = isRich;
                        }
                    }

                    if (bestSynced != null)
                        return new string[] { bestSynced["syncedLyrics"]?.ToString(), bestSynced["plainLyrics"]?.ToString(), bestSynced["lyricsfile"]?.ToString() };

                    return new string[] { null, arr[0]["plainLyrics"]?.ToString(), arr[0]["lyricsfile"]?.ToString() };
                };

                // Lưu vào LRU cache
                Action<string, string, List<LyricLine>> cacheLyrics = (synced, plain, lines) =>
                {
                    if (_lyricsCache.ContainsKey(cacheKey))
                    {
                        _lyricsCacheOrder.Remove(cacheKey);
                    }
                    else if (_lyricsCacheOrder.Count >= MAX_LYRICS_CACHE)
                    {
                        string oldest = _lyricsCacheOrder[0];
                        _lyricsCacheOrder.RemoveAt(0);
                        _lyricsCache.Remove(oldest);
                    }
                    _lyricsCacheOrder.Add(cacheKey);
                    _lyricsCache[cacheKey] = new LyricsCacheEntry { Synced = synced, Plain = plain, Lines = lines };
                };

                // --- APPLE MUSIC LYRICS (TTML) ---
                AppleMusicLyricsResult amResult = null;
                List<LyricLine> amLineSyncedLines = null; // Apple Music chỉ có đồng bộ theo dòng → để dành, ưu tiên thử KuGou word-by-word trước
                int durSecs = 0;
                double knownDuration = KnownDurationSeconds(title);
                try
                {
                    // The Apple Music lyrics service only answers songs it has cached, and its cache is keyed by duration
                    // (±2 s): without the right duration it returns 401 and the word-by-word lyrics are lost
                    bool isLiveTrack = currentTrack != null && currentTrack.Title == title && currentTrack.IsLive;
                    if (knownDuration > 10) durSecs = (int)Math.Round(knownDuration);
                    else if (!isLiveTrack) // a livestream has no duration: waiting would only hold the loading bar for 6 s
                        durSecs = await WaitForTrackDurationAsync(currentTrack != null && currentTrack.Title == title ? currentTrack.VideoId : null, token);
                    if (token.IsCancellationRequested) return;

                    amResult = await YTMusicWP.Services.AppleMusicLyricsApi.GetLyricsResultAsync(cleanTitle, cleanArtist, durSecs);
                    if (token.IsCancellationRequested) return;
                    if (amResult == null)
                    {
                        // Its cache also keys the artist text: Apple joins several artists with ", " where YouTube Music
                        // shows "A & B" (a duet like "Stay" is only found as "The Kid LAROI, Justin Bieber")
                        var artists = SplitArtistNames(cleanArtist);
                        string appleArtists = string.Join(", ", artists);
                        if (artists.Count > 1 && !string.Equals(appleArtists, cleanArtist, StringComparison.OrdinalIgnoreCase))
                        {
                            amResult = await YTMusicWP.Services.AppleMusicLyricsApi.GetLyricsResultAsync(cleanTitle, appleArtists, durSecs);
                            if (token.IsCancellationRequested) return;
                        }
                    }
                    if (amResult == null && durSecs > 10)
                    {
                        // A list duration can be a few seconds off the cached one: try either side once
                        amResult = await YTMusicWP.Services.AppleMusicLyricsApi.GetLyricsResultAsync(cleanTitle, cleanArtist, durSecs + 3);
                        if (token.IsCancellationRequested) return;
                        if (amResult == null)
                            amResult = await YTMusicWP.Services.AppleMusicLyricsApi.GetLyricsResultAsync(cleanTitle, cleanArtist, durSecs - 3);
                    }
                    // The song changed while this request ran: its lyrics must not land on the new song
                    if (token.IsCancellationRequested) return;
                    if (amResult != null && (amResult.Lines != null || !string.IsNullOrWhiteSpace(amResult.SyncedLrc) || !string.IsNullOrWhiteSpace(amResult.PlainLyrics)))
                    {
                        syncedLyrics = amResult.SyncedLrc;
                        plainLyrics = amResult.PlainLyrics;
                        if (!string.IsNullOrWhiteSpace(syncedLyrics)) syncedLyrics += "\n[99:99.99] Lyrics provided by Apple Music";
                        if (!string.IsNullOrWhiteSpace(plainLyrics)) plainLyrics += "\n\nLyrics provided by Apple Music";
                        System.Diagnostics.Debug.WriteLine("Fetched lyrics from Apple Music (HasWordSync=" + amResult.HasWordSync + ")");

                        if (amResult.Lines != null && amResult.Lines.Count > 0)
                        {
                            var displayLines = new List<LyricLine>(amResult.Lines.Count + 2);
                            foreach (var l in amResult.Lines)
                            {
                                l.FontSize = l.IsInterlude ? (_lyricFontSize * InterludeFontScale) : _lyricFontSize;
                                displayLines.Add(l);
                            }
                            displayLines.Add(new LyricLine { Time = TimeSpan.FromHours(1), Text = "Lyrics provided by Apple Music", FontSize = _lyricFontSize * 0.65 });
                            displayLines.Add(new LyricLine { Time = TimeSpan.FromHours(2), Text = "", FontSize = _lyricFontSize });

                            if (amResult.HasWordSync)
                            {
                                cacheLyrics(syncedLyrics, plainLyrics, displayLines);
                                DisplayLoadedLyrics(displayLines);
                                LyricsLoadingBar.Visibility = Visibility.Collapsed;
                                return;
                            }
                            amLineSyncedLines = displayLines;
                        }
                    }
                }
                catch { }

                // --- KUGOU (KRC word-by-word) — khi Apple Music không có lyrics theo từ ---
                KuGouLyricsApi.Result kgResult = null;
                try
                {
                    kgResult = await KuGouLyricsApi.GetLyricsAsync(cleanTitle, cleanArtist, durSecs, token);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                token.ThrowIfCancellationRequested();

                if (kgResult != null && kgResult.HasWordSync)
                {
                    System.Diagnostics.Debug.WriteLine("Fetched word-synced lyrics from KuGou (KRC)");
                    string kgSynced = kgResult.Lrc + "\n[99:99.99] Lyrics provided by KuGou";
                    cacheLyrics(kgSynced, null, null);
                    ParseAndDisplaySyncedLyrics(kgSynced);
                    LyricsLoadingBar.Visibility = Visibility.Collapsed;
                    return;
                }

                if (amLineSyncedLines != null)
                {
                    cacheLyrics(syncedLyrics, plainLyrics, amLineSyncedLines);
                    DisplayLoadedLyrics(amLineSyncedLines);
                    LyricsLoadingBar.Visibility = Visibility.Collapsed;
                    return;
                }

                if (string.IsNullOrWhiteSpace(syncedLyrics) && string.IsNullOrWhiteSpace(plainLyrics))
                {
                // Fire search requests with cancellation support
                string url1 = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(cleanTitle) + "&artist_name=" + Uri.EscapeDataString(cleanArtist);
                string url2 = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(cleanTitle + " " + cleanArtist);
                var searchTask1 = SafeGetStringWithTokenAsync(_apiClient, url1, token);
                var searchTask2 = SafeGetStringWithTokenAsync(_apiClient, url2, token);

                // Quick duration poll (max 500ms) — in parallel with searches
                if (knownDuration > 10) trackDurationSec = knownDuration;
                else if (durSecs > 10) trackDurationSec = durSecs; // already waited for the real one above
                for (int attempt = 0; attempt < 5 && trackDurationSec <= 10; attempt++)
                {
                    try { trackDurationSec = _appMediaPlayer.NaturalDuration.TotalSeconds; } catch { }
                    if (trackDurationSec > 10) break;
                    await Task.Delay(100);
                    token.ThrowIfCancellationRequested();
                }

                // Fire /api/get with duration in parallel too
                Task<string> getTask = null;
                if (trackDurationSec > 10)
                {
                    string getUrl = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(cleanTitle)
                        + "&artist_name=" + Uri.EscapeDataString(cleanArtist)
                        + "&duration=" + ((int)Math.Round(trackDurationSec)).ToString();
                    getTask = SafeGetStringWithTokenAsync(_apiClient, getUrl, token);
                }

                string lrclibLyricsfile = null;

                // LAYER 0: /api/get with exact duration (best, fastest)
                if (getTask != null)
                {
                    try
                    {
                        var getResp = await getTask;
                        token.ThrowIfCancellationRequested();
                        if (!string.IsNullOrEmpty(getResp))
                        {
                            var getJson = JObject.Parse(getResp);
                            lrclibLyricsfile = getJson["lyricsfile"]?.ToString();
                            syncedLyrics = getJson["syncedLyrics"]?.ToString();
                            plainLyrics = getJson["plainLyrics"]?.ToString();
                            if (!string.IsNullOrWhiteSpace(syncedLyrics)) syncedLyrics += "\n[99:99.99] Lyrics provided by LRCLIB";
                            if (!string.IsNullOrWhiteSpace(plainLyrics)) plainLyrics += "\n\nLyrics provided by LRCLIB";
                        }
                    }
                    catch { }
                }

                // LAYER 1: Use search results (already running in parallel)
                if (string.IsNullOrWhiteSpace(syncedLyrics) && string.IsNullOrWhiteSpace(lrclibLyricsfile))
                {
                    try
                    {
                        var resp1 = await searchTask1;
                        token.ThrowIfCancellationRequested();
                        if (!string.IsNullOrEmpty(resp1))
                        {
                            var arr1 = JArray.Parse(resp1);
                            if (arr1.Count > 0)
                            {
                                var match1 = pickBestMatch(arr1, trackDurationSec);
                                if (!string.IsNullOrWhiteSpace(match1[2])) lrclibLyricsfile = match1[2];
                                // Plain-only matches used to become a "synced" text holding just the credit line
                                if (!string.IsNullOrWhiteSpace(match1[0])) syncedLyrics = match1[0] + "\n[99:99.99] Lyrics provided by LRCLIB";
                                if (!string.IsNullOrWhiteSpace(match1[1])) plainLyrics = match1[1] + "\n\nLyrics provided by LRCLIB";
                            }
                        }
                    }
                    catch { }

                    if (string.IsNullOrWhiteSpace(syncedLyrics) && string.IsNullOrWhiteSpace(lrclibLyricsfile))
                    {
                        try
                        {
                            var resp2 = await searchTask2;
                            token.ThrowIfCancellationRequested();
                            if (!string.IsNullOrEmpty(resp2))
                            {
                                var arr2 = JArray.Parse(resp2);
                                if (arr2.Count > 0)
                                {
                                    var match2 = pickBestMatch(arr2, trackDurationSec);
                                    if (!string.IsNullOrWhiteSpace(match2[2])) lrclibLyricsfile = match2[2];
                                    if (!string.IsNullOrWhiteSpace(match2[0])) syncedLyrics = match2[0] + "\n[99:99.99] Lyrics provided by LRCLIB";
                                    if (string.IsNullOrWhiteSpace(plainLyrics) && !string.IsNullOrWhiteSpace(match2[1])) plainLyrics = match2[1] + "\n\nLyrics provided by LRCLIB";
                                }
                            }
                        }
                        catch { }
                    }
                }

                if (!string.IsNullOrWhiteSpace(lrclibLyricsfile))
                {
                    List<ParsedLrcLine> lfParsed;
                    string lfPlain;
                    bool lfHasWords;
                    if (LrcParser.TryParseLyricsfile(lrclibLyricsfile, out lfParsed, out lfPlain, out lfHasWords))
                    {
                        if (lfParsed != null && lfParsed.Count > 0)
                        {
                            lfParsed = LrcParser.NormalizeAndInjectInterludes(lfParsed);
                            var lfDisplay = new List<LyricLine>(lfParsed.Count + 4);
                            for (int i = 0; i < lfParsed.Count; i++)
                            {
                                var p = lfParsed[i];
                                lfDisplay.Add(new LyricLine
                                {
                                    Time = p.Time,
                                    EndTime = p.EndTime,
                                    Text = p.Text,
                                    IsInterlude = p.IsInterlude,
                                    Words = p.Words,
                                    FontSize = p.IsInterlude ? (_lyricFontSize * InterludeFontScale) : _lyricFontSize
                                });
                            }
                            lfDisplay.Add(new LyricLine { Time = TimeSpan.FromHours(1), Text = "Lyrics provided by LRCLIB", FontSize = _lyricFontSize * 0.65 });
                            lfDisplay.Add(new LyricLine { Time = TimeSpan.FromHours(2), Text = "", FontSize = _lyricFontSize });
                            cacheLyrics(syncedLyrics, plainLyrics, lfDisplay);
                            DisplayLoadedLyrics(lfDisplay);
                            LyricsLoadingBar.Visibility = Visibility.Collapsed;
                            return;
                        }
                        if (string.IsNullOrWhiteSpace(plainLyrics) && !string.IsNullOrWhiteSpace(lfPlain))
                        {
                            plainLyrics = lfPlain + "\n\nLyrics provided by LRCLIB";
                        }
                    }
                }

                }
                token.ThrowIfCancellationRequested();

                // KuGou LRC theo dòng: mạnh ở nhạc châu Á, dùng khi LRCLIB không có bản đồng bộ
                if (string.IsNullOrWhiteSpace(syncedLyrics) && kgResult != null && !string.IsNullOrWhiteSpace(kgResult.Lrc))
                {
                    syncedLyrics = kgResult.Lrc + "\n[99:99.99] Lyrics provided by KuGou";
                }

                if (!string.IsNullOrWhiteSpace(syncedLyrics) || !string.IsNullOrWhiteSpace(plainLyrics))
                {
                    // Cache for later (LRU)
                    if (_lyricsCache.ContainsKey(cacheKey))
                    {
                        _lyricsCacheOrder.Remove(cacheKey);
                    }
                    else if (_lyricsCacheOrder.Count >= MAX_LYRICS_CACHE)
                    {
                        string oldest = _lyricsCacheOrder[0];
                        _lyricsCacheOrder.RemoveAt(0);
                        _lyricsCache.Remove(oldest);
                    }
                    _lyricsCacheOrder.Add(cacheKey);
                    _lyricsCache[cacheKey] = new LyricsCacheEntry { Synced = syncedLyrics, Plain = plainLyrics };

                    if (!string.IsNullOrWhiteSpace(syncedLyrics))
                    {
                        ParseAndDisplaySyncedLyrics(syncedLyrics);
                    }
                    else
                    {
                        LyricsFallbackText.Text = plainLyrics;
                        LyricsFallbackScrollViewer.Visibility = Visibility.Visible;
                        LyricsListView.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    // Fallback: try YouTube captions/subtitles
                    bool captionFound = false;
                    if (currentTrack != null && !string.IsNullOrEmpty(currentTrack.VideoId) && !currentTrack.VideoId.StartsWith("LOCAL:"))
                    {
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            var captionTracks = await InnerTubeClient.GetCaptionTracksAsync(currentTrack.VideoId);
                            if (captionTracks.Count > 0)
                            {
                                // Prefer user language, then English, then first available
                                var preferred = captionTracks.FirstOrDefault(c => c.LanguageCode == "vi")
                                    ?? captionTracks.FirstOrDefault(c => c.LanguageCode == "en")
                                    ?? captionTracks.FirstOrDefault(c => c.LanguageCode.StartsWith("en"))
                                    ?? captionTracks[0];

                                token.ThrowIfCancellationRequested();
                                var captionLines = await InnerTubeClient.FetchCaptionTextAsync(preferred.BaseUrl);
                                token.ThrowIfCancellationRequested();
                                if (captionLines.Count > 0)
                                {
                                    foreach (var cl in captionLines) currentLyrics.Add(cl);
                                    currentLyrics.Add(new LyricLine { Time = TimeSpan.FromHours(1), Text = "", FontSize = _lyricFontSize });
                                    captionFound = true;
                                    UpdateLyricsVisualState();
                                    System.Diagnostics.Debug.WriteLine("[Lyrics] Caption fallback: " + captionLines.Count + " lines (" + preferred.LanguageName + ")");
                                }
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    }

                    if (!captionFound)
                    {
                        LyricsFallbackText.Text = "Lyrics not found for this track.";
                        LyricsFallbackScrollViewer.Visibility = Visibility.Visible;
                        LyricsListView.Visibility = Visibility.Collapsed;
                        UpdateAppleMusicLyricStrip(TimeSpan.Zero, force: true);
                        UpdateLyricsOffsetUI();
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                LyricsFallbackText.Text = "Failed to load lyrics. Please check your connection.";
                LyricsFallbackScrollViewer.Visibility = Visibility.Visible;
                LyricsListView.Visibility = Visibility.Collapsed;
                UpdateAppleMusicLyricStrip(TimeSpan.Zero, force: true);
                UpdateLyricsOffsetUI();
            }
            finally
            {
                // A cancelled load leaves the bar to the load that replaced it (it would hide it mid-load)
                if (!token.IsCancellationRequested) LyricsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// The song's length from its list metadata ("3:45", "1:02:10"), 0 when unknown. Right after a song change the
        /// player still reports the previous song's duration, which made the lyrics lookups match the wrong version.
        /// </summary>
        private double KnownDurationSeconds(string title)
        {
            var track = currentTrack;
            if (track == null || track.Title != title || string.IsNullOrEmpty(track.Duration)) return 0;
            double total = 0;
            foreach (var part in track.Duration.Split(':'))
            {
                int n;
                if (!int.TryParse(part.Trim(), out n) || n < 0) return 0;
                total = total * 60 + n;
            }
            return total;
        }

        /// <summary>
        /// This song's duration in seconds as the player reports it, waiting (up to 6 s) until the player is really on it.
        /// Right after a song change the player still holds the previous song; the audio task records the new song's id in
        /// LocalSettings as it switches, sometimes before it has even resolved the new URL (old song still loaded, paused).
        /// So the id must match and the player must be playing (new source open). A player left paused (app reopened on a
        /// paused song) never plays: after the wait its duration is taken anyway. 0 if nothing usable comes.
        /// </summary>
        private async Task<int> WaitForTrackDurationAsync(string videoId, CancellationToken token)
        {
            const int attempts = 30;
            for (int attempt = 0; attempt <= attempts; attempt++)
            {
                try
                {
                    bool sameTrack = videoId == null;
                    if (!sameTrack)
                    {
                        object stored;
                        sameTrack = Windows.Storage.ApplicationData.Current.LocalSettings.Values.TryGetValue("CurrentVideoId", out stored)
                                    && string.Equals(stored as string, videoId, StringComparison.Ordinal);
                    }
                    if (sameTrack && _appMediaPlayer != null)
                    {
                        var state = _appMediaPlayer.CurrentState;
                        bool open = state == MediaPlayerState.Playing || state == MediaPlayerState.Buffering;
                        double seconds = _appMediaPlayer.NaturalDuration.TotalSeconds;
                        if (seconds > 10 && (open || attempt == attempts)) return (int)Math.Round(seconds);
                    }
                }
                catch { }
                if (attempt == attempts) break;
                try { await Task.Delay(200, token); }
                catch (OperationCanceledException) { return 0; }
            }
            return 0;
        }

        private void ParseAndDisplaySyncedLyrics(string syncedLyrics)
        {
            var normalized = LrcParser.ParseSyncedLrc(syncedLyrics);
            var parsedLines = new List<LyricLine>(normalized.Count + 2);
            for (int i = 0; i < normalized.Count; i++)
            {
                var p = normalized[i];
                double fSize = p.IsInterlude
                    ? (_lyricFontSize * InterludeFontScale)
                    : ((p.Text != null && p.Text.StartsWith("Lyrics provided by")) ? _lyricFontSize * 0.65 : _lyricFontSize);
                parsedLines.Add(new LyricLine
                {
                    Time = p.Time,
                    EndTime = p.EndTime,
                    Text = p.Text,
                    IsInterlude = p.IsInterlude,
                    Words = p.Words,
                    FontSize = fSize
                });
            }

            parsedLines.Add(new LyricLine { Time = TimeSpan.FromHours(1), Text = "", FontSize = _lyricFontSize });

            DisplayLoadedLyrics(parsedLines);
        }

        private void DisplayLoadedLyrics(List<LyricLine> lines)
        {
            _hasEverUpdatedAppleFocus = false;
            StopAllLyricsMotion();
            ResetAllLyricEffects();
            if (LyricsListView != null) LyricsListView.ItemsSource = null;
            if (FullscreenLyricsListView != null) FullscreenLyricsListView.ItemsSource = null;

            currentLyrics.Clear();
            _hasWordSyncedLyrics = false;
            ClearLitLines();
            if (lines != null)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    var l = lines[i];
                    // Lời bè "(Ah-ah, ah-ah)": nhận diện cho mọi nguồn lyrics, không chỉ TTML của Apple Music
                    if (!l.IsInterlude && !l.IsBackground && IsParenthesizedLine(l.Text))
                    {
                        l.IsBackground = true;
                        l.FontStyle = Windows.UI.Text.FontStyle.Italic;
                    }
                    if (!l.IsInterlude && l.HasWords)
                    {
                        _hasWordSyncedLyrics = true;
                    }
                    l.FontSize = GetLyricLineFontSize(l);
                    currentLyrics.Add(l);
                }
            }

            if (LyricsListView != null) LyricsListView.ItemsSource = currentLyrics;
            if (FullscreenLyricsListView != null) FullscreenLyricsListView.ItemsSource = currentLyrics;

            TimeSpan nowPos = TimeSpan.Zero;
            try { if (_appMediaPlayer != null) nowPos = _appMediaPlayer.Position; } catch { }
            TimeSpan effPos = ApplyLyricsOffset(nowPos);
            int curIdx = FindLyricIndexAt(effPos);
            if (curIdx >= 0 && curIdx < currentLyrics.Count) currentLyricIndex = curIdx;
            RefreshLitLines(effPos);
            UpdateLyricsVisualState();
            UpdateAppleMusicLyricsPadding();
            if (IsAppleMusicLyricsPageActive() && !_lyricsControlsAutoHidden)
            {
                EnsureLyricsInteractionHooks();
                ResetLyricsAutoHideTimer();
            }
            if (curIdx >= 0 && curIdx < currentLyrics.Count &&
                ((FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible) ||
                 (NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 1 && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible)))
            {
                ForceUpdateLyricUI();
            }
            UpdateAppleMusicLyricStrip(effPos, force: true);
            SyncCanvasIdleLyric();
            UpdateLyricsOffsetUI();
            UpdateWordTimerState();
        }

        private async void LyricsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var line = e.ClickedItem as LyricLine;
            if (line == null || line.Time >= TimeSpan.FromHours(1)) return;

            try
            {
                if (_appMediaPlayer == null || _appMediaPlayer.CurrentState == MediaPlayerState.Closed)
                    return;

                var mgr = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
                if (mgr.InRoom && !mgr.IsHost)
                {
                    // In Listen Together, only the host can control playback position
                    return;
                }

                int targetIndex = currentLyrics.IndexOf(line);
                if (targetIndex < 0 || targetIndex == currentLyricIndex) return;

                _lastLyricLineClickUtc = DateTime.UtcNow;
                _lastLyricsPointerTouchUtc = DateTime.MinValue;
                if (!_lyricsControlsAutoHidden) ResetLyricsAutoHideTimer();

                // Suppress timer ticks from reverting UI while IPC seek settles
                StopLyricsStagger();
                TimeSpan seekTarget = line.Time + TimeSpan.FromMilliseconds(_lyricsOffsetMs);
                if (seekTarget < TimeSpan.Zero) seekTarget = TimeSpan.Zero;
                _lastSeekTarget = seekTarget;
                _lastSeekTimestamp = DateTime.UtcNow;

                _appMediaPlayer.Position = seekTarget;
                if (_appMediaPlayer.CurrentState == MediaPlayerState.Paused)
                {
                    _appMediaPlayer.Play();
                    OnPlayPauseChangedAsHost(true);
                }
                OnSeekOccurredAsHost((long)seekTarget.TotalMilliseconds);

                // Immediate UI feedback for sliders & time
                double sec = seekTarget.TotalSeconds;
                if (MusicSlider != null) MusicSlider.Value = sec;
                if (AppleMusicSlider != null) AppleMusicSlider.Value = sec;
                if (MiniProgressBar != null) MiniProgressBar.Value = sec;

                string curText = seekTarget.ToString(@"m\:ss");
                if (CurrentTimeText != null) CurrentTimeText.Text = curText;
                if (AppleMusicCurrentTime != null) AppleMusicCurrentTime.Text = curText;

                double totalSec = 0;
                try { totalSec = _appMediaPlayer.NaturalDuration.TotalSeconds; } catch { }
                if (AppleMusicRemainingTime != null && totalSec > 0)
                {
                    var remain = Math.Max(0, totalSec - sec);
                    AppleMusicRemainingTime.Text = "-" + string.Format("{0}:{1:D2}", (int)remain / 60, (int)remain % 60);
                }

                // Immediately highlight the clicked lyric text
                int oldIndex = currentLyricIndex;
                currentLyricIndex = targetIndex;
                ResetWordInlines(oldIndex, false);
                UpdateLyricsVisualState(oldIndex);

                // Yield to allow the tap/pointer-up interaction on the ListView to fully finish,
                // so DirectManipulation doesn't abort the smooth scroll animation.
                await Task.Delay(30);
                if (currentLyricIndex != targetIndex) return;

                ForceUpdateLyricUI(oldIndex);
                UpdateActiveLineWordProgress(line.Time, false);
            }
            catch { }
        }
        private void LyricsListView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer == null) return;

            if (_isAppleMusicStyle)
            {
                var stScale = args.ItemContainer.RenderTransform as Windows.UI.Xaml.Media.ScaleTransform;
                if (stScale != null) args.ItemContainer.RenderTransform = null;

                var stTrans = args.ItemContainer.RenderTransform as Windows.UI.Xaml.Media.TranslateTransform;
                if (stTrans != null)
                {
                    DetachStaggerContainer(args.ItemContainer, stTrans);
                }
                args.ItemContainer.Opacity = 1.0;
            }
            else
            {
                // Spotify: scale + dim (every line sung right now stays full size)
                bool lit = IsLyricLineLit(args.ItemIndex);
                args.ItemContainer.Opacity = lit ? 1.0 : 0.5;
                double targetScale = lit ? 1.0 : 0.85;
                var st = EnsureLyricScale(args.ItemContainer, args.ItemIndex, targetScale);
                st.ScaleX = targetScale;
                st.ScaleY = targetScale;
            }

            SyncRecycledContainerVisibility(args);
            ReleaseLyricEffectsInContainer(args.ItemContainer, args.ItemIndex, false);

            // Dòng không có overlay đang sống → trả chữ gốc. Dòng đang hát do bộ quản lý overlay dựng ở tick kế tiếp.
            var sharpText = FindChildByName(args.ItemContainer, "LyricSharpText") as TextBlock;
            if (sharpText != null && !IsSharpInOverlay(sharpText, false) && sharpText.Inlines.Count > 0)
            {
                var line = args.Item as LyricLine;
                sharpText.Inlines.Clear();
                if (line != null) sharpText.Text = line.Text ?? "";
            }
        }

        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        // FULLSCREEN LYRICS
        // â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•â•
        private void ToggleFullscreenLyrics_Click(object sender, RoutedEventArgs e)
        {
            if (currentLyrics == null || currentLyrics.Count == 0)
            {
                ShowToast(Services.Loc.T("Toast_NoLyrics", "No lyrics available"));
                return;
            }

            // Set track info
            if (currentTrack != null)
            {
                FullscreenLyricsTitle.Text = currentTrack.Title;
                FullscreenLyricsArtist.Text = currentTrack.ChannelName;
            }

            // Copy gradient from Now Playing
            try
            {
                FullscreenLyricsGradientTop.Color = NowPlayingGradientTop.Color;
                if (FullscreenLyricsGradientMid != null && NowPlayingGradientMid != null)
                {
                    FullscreenLyricsGradientMid.Color = NowPlayingGradientMid.Color;
                }
            }
            catch { }

            // Bind same lyrics data
            FullscreenLyricsListView.ItemsSource = currentLyrics;

            // Show: fade in while settling from a slight zoom
            var lyricsT = Services.MotionHelper.EnsureTransform(FullscreenLyricsView);
            if (FullscreenLyricsView.Visibility != Visibility.Visible)
            {
                FullscreenLyricsView.Opacity = 0;
                lyricsT.ScaleX = 0.96;
                lyricsT.ScaleY = 0.96;
            }
            FullscreenLyricsView.Visibility = Visibility.Visible;
            if (SearchBox != null) SearchBox.IsTabStop = false;
            StopLyricsAutoHideTimer();
            UpdateStatusBarColor(true, animate: true, durationMs: 300);
            _fullscreenLyricsMotion.Animate(Services.MotionHelper.EnterMs + 50, Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut, () =>
            {
                // Set correct opacity on all containers after layout is ready
                _cachedFullscreenLyricsScrollViewer = null;
                FullscreenLyricsListView.UpdateLayout();
                for (int i = 0; i < currentLyrics.Count; i++)
                {
                    var container = FullscreenLyricsListView.ContainerFromIndex(i) as FrameworkElement;
                    if (container != null)
                        container.Opacity = IsLyricLineLit(i) ? 1.0 : 0.5;
                }
                // Center-scroll to current lyric
                if (currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
                {
                    FullscreenLyricsListView.ScrollIntoView(currentLyrics[currentLyricIndex]);
                    FullscreenLyricsListView.UpdateLayout();

                    if (_cachedFullscreenLyricsScrollViewer == null)
                        _cachedFullscreenLyricsScrollViewer = GetScrollViewer(FullscreenLyricsListView);
                    var activeContainer = FullscreenLyricsListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                    if (_cachedFullscreenLyricsScrollViewer != null && activeContainer != null &&
                        FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible)
                    {
                        try
                        {
                            var transform = activeContainer.TransformToVisual(_cachedFullscreenLyricsScrollViewer);
                            var lyricPos = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
                            double targetOff = _cachedFullscreenLyricsScrollViewer.VerticalOffset + lyricPos.Y
                                            - (_cachedFullscreenLyricsScrollViewer.ViewportHeight / 2.0)
                                            + (activeContainer.ActualHeight / 2.0);
                            _cachedFullscreenLyricsScrollViewer.ChangeView(null, targetOff, null, false);
                        }
                        catch { }
                    }
                    UpdateActiveLineWordProgress(_appMediaPlayer != null ? _appMediaPlayer.Position : TimeSpan.Zero, true);
                }
                UpdateWordTimerState();
            },
            Services.MotionHelper.To(FullscreenLyricsView, "Opacity", 1),
            Services.MotionHelper.To(lyricsT, "ScaleX", 1),
            Services.MotionHelper.To(lyricsT, "ScaleY", 1));
        }

        private void CloseFullscreenLyrics_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if ((DateTime.UtcNow - _lastLyricLineClickUtc).TotalMilliseconds < 250) return;

            var src = e != null ? e.OriginalSource as DependencyObject : null;
            for (int depth = 0; src != null && depth < 32; depth++)
            {
                var lvi = src as ListViewItem;
                if (lvi != null)
                {
                    var line = lvi.DataContext as LyricLine;
                    if (line != null && line.Time < TimeSpan.FromHours(1)) return;
                    break;
                }
                if (object.ReferenceEquals(src, FullscreenLyricsView)) break;
                src = VisualTreeHelper.GetParent(src);
            }

            bool npOpen = (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible);
            if (!npOpen)
            {
                UpdateStatusBarColor(false, animate: true, durationMs: 200);
            }

            // Fade out while easing back a touch; reopening mid-way reverses instead of hiding the new view
            var lyricsT = Services.MotionHelper.EnsureTransform(FullscreenLyricsView);
            _fullscreenLyricsMotion.Animate(Services.MotionHelper.ExitMs, Windows.UI.Xaml.Media.Animation.EasingMode.EaseIn, () =>
            {
                FullscreenLyricsView.Visibility = Visibility.Collapsed;
                lyricsT.TranslateY = 0; // it may have been pulled down to close (MainPage.Gestures)
                UpdateStatusBarColor(npOpen, animate: false);
                // Refresh regular lyrics containers to match current sync state
                RefreshRegularLyricsContainers();
                UpdateWordTimerState();
                UpdateLyricsAutoHideForCurrentTab();
                RestoreSearchBoxFocus();
            },
            Services.MotionHelper.To(FullscreenLyricsView, "Opacity", 0),
            Services.MotionHelper.To(lyricsT, "ScaleX", 0.98),
            Services.MotionHelper.To(lyricsT, "ScaleY", 0.98));
        }

        private readonly Services.MotionGroup _fullscreenLyricsMotion = new Services.MotionGroup();

        private static async Task<string> SafeGetStringWithTokenAsync(System.Net.Http.HttpClient client, string url, CancellationToken token)
        {
            try
            {
                using (var resp = await client.GetAsync(url, token))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    return await resp.Content.ReadAsStringAsync();
                }
            }
            catch { return null; }
        }

        private void UpdateLyricsVisualState(int oldIndex = -1)
        {
            if (currentLyrics == null || currentLyrics.Count == 0) return;

            // Dấu chấm dạo nhạc: chỉ hiện đúng lúc tới đoạn đó, còn lại thu gọn hẳn.
            // Phải ẩn cả ListViewItem (container) vì container mặc định vẫn giữ chiều cao khi nội dung bị ẩn.
            bool regularChanged = false, fsChanged = false;
            bool isFsOpen = FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible;
            for (int i = 0; i < currentLyrics.Count; i++)
            {
                if (currentLyrics[i].IsInterlude)
                {
                    var vis = (i == currentLyricIndex) ? Visibility.Visible : Visibility.Collapsed;
                    currentLyrics[i].LineVisibility = vis;
                    regularChanged |= SetLyricContainerVisibility(LyricsListView, i, vis);
                    if (isFsOpen) fsChanged |= SetLyricContainerVisibility(FullscreenLyricsListView, i, vis);
                }
            }
            // Tính lại layout ngay: auto-scroll căn giữa và phép đo vị trí từ/chấm ngay sau đó cần kích thước mới
            try
            {
                if (regularChanged && LyricsListView != null) LyricsListView.UpdateLayout();
                if (fsChanged && FullscreenLyricsListView != null && isFsOpen)
                    FullscreenLyricsListView.UpdateLayout();
            }
            catch { }

            if (_isAppleMusicStyle)
            {
                bool animateFocus = _hasEverUpdatedAppleFocus
                    && oldIndex >= 0 && currentLyricIndex >= 0
                    && Math.Abs(currentLyricIndex - oldIndex) <= 2;

                if (!animateFocus)
                {
                    StopLyricsFocusTransitions();
                }
                else
                {
                    _focusAnimStartUtc = DateTime.UtcNow;
                    _lastFocusStepUtc = DateTime.MinValue;
                }

                for (int i = 0; i < currentLyrics.Count; i++)
                {
                    double targetCoreOp;
                    double targetBlurOp;

                    if (currentLyricIndex < 0)
                    {
                        targetCoreOp = LineOpacity(currentLyrics[i], 0.50);
                        targetBlurOp = 0.0;
                    }
                    else if (IsLyricLineLit(i))
                    {
                        targetCoreOp = LineOpacity(currentLyrics[i], 1.0);
                        targetBlurOp = 0.0;
                    }
                    else
                    {
                        int dist = Math.Abs(i - currentLyricIndex);
                        bool isPast = i < currentLyricIndex;

                        if (dist == 1)
                        {
                            if (!isPast)
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.16);
                                targetBlurOp = 0.42;
                            }
                            else
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.12);
                                targetBlurOp = 0.32;
                            }
                        }
                        else if (dist == 2)
                        {
                            if (!isPast)
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.08);
                                targetBlurOp = 0.34;
                            }
                            else
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.06);
                                targetBlurOp = 0.23;
                            }
                        }
                        else
                        {
                            if (!isPast)
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.04);
                                targetBlurOp = 0.14;
                            }
                            else
                            {
                                targetCoreOp = LineOpacity(currentLyrics[i], 0.03);
                                targetBlurOp = 0.11;
                            }
                        }
                    }

                    if (!object.ReferenceEquals(currentLyrics[i].ColorBrush, _lyricActiveBrush))
                    {
                        currentLyrics[i].ColorBrush = _lyricActiveBrush;
                    }

                    if (animateFocus)
                    {
                        EnqueueFocusTransition(currentLyrics[i], targetCoreOp, targetBlurOp);
                    }
                    else
                    {
                        currentLyrics[i].Opacity = targetCoreOp;
                        currentLyrics[i].BlurOpacity = targetBlurOp;
                    }
                }

                _hasEverUpdatedAppleFocus = true;
                UpdateLyricsRenderHook();
            }
            else
            {
                StopLyricsFocusTransitions();
                _hasEverUpdatedAppleFocus = false;
                if (oldIndex >= 0 && Math.Abs(currentLyricIndex - oldIndex) == 1)
                {
                    if (oldIndex < currentLyrics.Count)
                    {
                        currentLyrics[oldIndex].BlurOpacity = 0.0;
                        currentLyrics[oldIndex].FarBlurOpacity = 0.0;
                        currentLyrics[oldIndex].Opacity = LineOpacity(currentLyrics[oldIndex], 1.0);
                        currentLyrics[oldIndex].ColorBrush = IsLyricLineLit(oldIndex) ? _lyricActiveBrush : _lyricInactiveBrush;
                    }
                    if (currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
                    {
                        currentLyrics[currentLyricIndex].BlurOpacity = 0.0;
                        currentLyrics[currentLyricIndex].FarBlurOpacity = 0.0;
                        currentLyrics[currentLyricIndex].Opacity = LineOpacity(currentLyrics[currentLyricIndex], 1.0);
                        currentLyrics[currentLyricIndex].ColorBrush = _lyricActiveBrush;
                    }
                    // Lines lit together with the current one, or that just stopped being lit
                    foreach (var list in new[] { _litLyricLines, _litLyricLinesPrev })
                    {
                        for (int n = 0; n < list.Count; n++)
                        {
                            int i = list[n];
                            if (i < currentLyrics.Count)
                                currentLyrics[i].ColorBrush = IsLyricLineLit(i) ? _lyricActiveBrush : _lyricInactiveBrush;
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < currentLyrics.Count; i++)
                    {
                        currentLyrics[i].BlurOpacity = 0.0;
                        currentLyrics[i].FarBlurOpacity = 0.0;
                        currentLyrics[i].Opacity = LineOpacity(currentLyrics[i], 1.0);
                        if (IsLyricLineLit(i))
                        {
                            currentLyrics[i].ColorBrush = _lyricActiveBrush;
                        }
                        else
                        {
                            currentLyrics[i].ColorBrush = _lyricInactiveBrush;
                        }
                    }
                }
            }
        }

        private void RefreshRegularLyricsContainers()
        {
            if (currentLyrics == null || currentLyrics.Count == 0) return;

            UpdateLyricsVisualState();

            if (_isAppleMusicStyle)
            {
                StopLyricsStagger();
                if (_lyricInSb != null) _lyricInSb.Stop();
                if (_lyricOutSb != null) _lyricOutSb.Stop();
                _lastInContainer = null;
                _lastInScale = null;
                _lastOutContainer = null;
                _lastOutScale = null;

                for (int i = 0; i < currentLyrics.Count; i++)
                {
                    var container = LyricsListView.ContainerFromIndex(i) as FrameworkElement;
                    if (container == null) continue;
                    if (container.RenderTransform is Windows.UI.Xaml.Media.ScaleTransform) container.RenderTransform = null;
                    var tt = container.RenderTransform as Windows.UI.Xaml.Media.TranslateTransform;
                    if (tt != null) tt.Y = 0;
                    container.Opacity = 1.0;
                }
            }
            else
            {
                for (int i = 0; i < currentLyrics.Count; i++)
                {
                    var container = LyricsListView.ContainerFromIndex(i) as FrameworkElement;
                    if (container == null) continue;
                    bool lit = IsLyricLineLit(i);
                    double scale = lit ? 1.0 : 0.85;
                    container.Opacity = lit ? 1.0 : 0.5;
                    var st = EnsureLyricScale(container, i, scale);
                    st.ScaleX = scale; st.ScaleY = scale;
                }
            }

            // Scroll to current lyric (center it)
            if (currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
            {
                LyricsListView.ScrollIntoView(currentLyrics[currentLyricIndex]);

                // Delay slightly to let layout update, then center-scroll
                LyricsListView.UpdateLayout();
                if (_cachedLyricsScrollViewer == null)
                    _cachedLyricsScrollViewer = GetScrollViewer(LyricsListView);
                var activeContainer = LyricsListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                if (_cachedLyricsScrollViewer != null && activeContainer != null)
                {
                    double targetOff = ComputeLyricScrollTargetOffset(_cachedLyricsScrollViewer, activeContainer, false);
                    MarkProgrammaticLyricsScroll(false);
                    _cachedLyricsScrollViewer.ChangeView(null, targetOff, null, false);
                }
                UpdateActiveLineWordProgress(ApplyLyricsOffset(_appMediaPlayer != null ? _appMediaPlayer.Position : TimeSpan.Zero), false);
            }

            for (int i = 0; i < currentLyrics.Count; i++)
            {
                if (IsLyricLineLit(i)) continue;
                var c = LyricsListView.ContainerFromIndex(i) as FrameworkElement;
                if (c != null)
                {
                    var st = FindChildByName(c, "LyricSharpText") as TextBlock;
                    // A line still animating its last words keeps its hidden runs under the word overlay
                    if (st != null && st.Inlines.Count > 0 && !IsSharpInOverlay(st, false))
                    {
                        st.Inlines.Clear();
                        st.Text = currentLyrics[i].Text ?? "";
                    }
                }
            }
        }

        private void FullscreenLyricsListView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.ItemContainer != null)
            {
                // Set all non-active lines to dim, lines being sung to bright
                args.ItemContainer.Opacity = IsLyricLineLit(args.ItemIndex) ? 1.0 : 0.5;

                SyncRecycledContainerVisibility(args);
                ReleaseLyricEffectsInContainer(args.ItemContainer, args.ItemIndex, true);

                var sharpText = FindChildByName(args.ItemContainer, "FullscreenLyricSharpText") as TextBlock;
                if (sharpText != null && !IsSharpInOverlay(sharpText, true) && sharpText.Inlines.Count > 0)
                {
                    var line = args.Item as LyricLine;
                    sharpText.Inlines.Clear();
                    if (line != null) sharpText.Text = line.Text ?? "";
                }
            }
        }

        // ── Word-by-Word Lyrics Synchronization Engine (SimpMusic v2.2.0 Parity) ──
        private bool _hasWordSyncedLyrics = false;

        public void UpdateWordTimerState()
        {
            bool isFs = FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible;
            bool isNpLyrics = NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                           && NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 1
                           && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;
            bool isAmMain = _isAppleMusicStyle && !isFs && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                         && (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0)
                         && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;

            bool isVisible = isFs || isNpLyrics || isAmMain;
            bool isPlaying = false;
            try
            {
                if (_appMediaPlayer != null)
                {
                    var st = _appMediaPlayer.CurrentState;
                    isPlaying = (st == MediaPlayerState.Playing || st == MediaPlayerState.Buffering || st == MediaPlayerState.Opening);
                }
            }
            catch { }

            if (isVisible && isPlaying && currentLyrics != null && currentLyrics.Count > 0)
            {
                if (_lyricsWordTimer == null)
                {
                    _lyricsWordTimer = new DispatcherTimer();
                    _lyricsWordTimer.Tick += LyricsWordTimer_Tick;
                }
                TimeSpan desiredInterval = (isFs || isNpLyrics || _hasWordSyncedLyrics)
                    ? TimeSpan.FromMilliseconds(60)
                    : TimeSpan.FromMilliseconds(120);
                if (_lyricsWordTimer.Interval != desiredInterval)
                {
                    _lyricsWordTimer.Interval = desiredInterval;
                }
                if (!_lyricsWordTimer.IsEnabled)
                {
                    InvalidateLyricsClock();
                    _lyricsWordTimer.Start();
                }
            }
            else
            {
                if (_lyricsWordTimer != null && _lyricsWordTimer.IsEnabled)
                {
                    _lyricsWordTimer.Stop();
                }
                if (!isAmMain)
                {
                    _stripWasVisibleOnScreen = false;
                }
            }
            UpdateLyricsRenderHook();
        }

        // The word timer ticks ~16x/s. Asking the background audio process for its state and position on every tick
        // cost two cross-process calls per tick (~33/s). The position is now read for real every 500 ms (and on every
        // tick while a seek settles) and advanced with a Stopwatch at the playback rate in between; pause/resume
        // arrive through CurrentStateChanged, which resets this clock and stops the timer.
        private readonly System.Diagnostics.Stopwatch _lyricsClock = new System.Diagnostics.Stopwatch();
        private TimeSpan _lyricsClockBase;
        private const int LyricsClockResyncMs = 500;

        private void InvalidateLyricsClock()
        {
            _lyricsClock.Reset();
        }

        private bool TryGetLyricsPosition(out TimeSpan pos)
        {
            pos = TimeSpan.Zero;
            bool resync = !_lyricsClock.IsRunning
                          || _lyricsClock.ElapsedMilliseconds >= LyricsClockResyncMs
                          || _lastSeekTimestamp != DateTime.MinValue;
            if (!resync)
            {
                double rate = _playbackSpeeds[_playbackSpeedIndex];
                pos = _lyricsClockBase + TimeSpan.FromTicks((long)(_lyricsClock.Elapsed.Ticks * rate));
                return true;
            }

            MediaPlayerState state;
            try
            {
                state = _appMediaPlayer.CurrentState;
                pos = _appMediaPlayer.Position;
            }
            catch
            {
                MarkPlayerDisconnected();
                _lyricsWordTimer.Stop();
                return false;
            }
            if (state != MediaPlayerState.Playing)
            {
                InvalidateLyricsClock();
                UpdateWordTimerState();
                return false;
            }
            _lyricsClockBase = pos;
            _lyricsClock.Reset();
            _lyricsClock.Start();
            UpdateLyricsRenderHook();
            return true;
        }

        private bool TryGetStripClockPosition(out TimeSpan pos)
        {
            if (_lyricsClock.IsRunning)
            {
                double rate = _playbackSpeeds[_playbackSpeedIndex];
                pos = _lyricsClockBase + TimeSpan.FromTicks((long)(_lyricsClock.Elapsed.Ticks * rate));
                return true;
            }
            pos = TimeSpan.Zero;
            return false;
        }

        private void LyricsWordTimer_Tick(object sender, object e)
        {
            try
            {
                if (_isSliderManipulating) return;
                if (_appMediaPlayer == null) return;
                if (_playerDisconnected)
                {
                    _lyricsWordTimer.Stop();
                    return;
                }
                TimeSpan pos;
                if (!TryGetLyricsPosition(out pos)) return;

                // Guard against stale position reads right after a seek
                if (_lastSeekTimestamp != DateTime.MinValue)
                {
                    if ((DateTime.UtcNow - _lastSeekTimestamp).TotalMilliseconds < 1500)
                    {
                        if (Math.Abs((pos - _lastSeekTarget).TotalSeconds) > 1.5)
                        {
                            return;
                        }
                        else
                        {
                            _lastSeekTimestamp = DateTime.MinValue;
                        }
                    }
                    else
                    {
                        _lastSeekTimestamp = DateTime.MinValue;
                    }
                }

                if (currentLyrics == null || currentLyrics.Count == 0) return;

                bool isFs = FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible;
                bool isNpLyrics = NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                               && NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 1
                               && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;
                bool isAmMain = _isAppleMusicStyle && !isFs && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                             && (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0)
                             && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;

                if (!isFs && !isNpLyrics && !isAmMain)
                {
                    UpdateWordTimerState();
                    return;
                }

                TimeSpan effPos = ApplyLyricsOffset(pos);
                int newIndex = FindLyricIndexAt(effPos);

                if (newIndex != currentLyricIndex && newIndex >= 0)
                {
                    int oldIndex = currentLyricIndex;
                    currentLyricIndex = newIndex;
                    RefreshLitLines(effPos);

                    if (isFs) ResetWordInlines(oldIndex, true);
                    if (isNpLyrics) ResetWordInlines(oldIndex, false);

                    if (isFs || isNpLyrics)
                    {
                        UpdateLyricsVisualState(oldIndex);
                        ForceUpdateLyricUI(oldIndex);

                        if (isFs) UpdateActiveLineWordProgress(effPos, true);
                        if (isNpLyrics) UpdateActiveLineWordProgress(effPos, false);
                    }
                    if (isAmMain)
                    {
                        UpdateAppleMusicLyricStrip(effPos);
                        SyncCanvasIdleLyric();
                    }
                }
                else if (currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
                {
                    // Same line followed, but an overlapping line (duet / background vocals) may have started or ended
                    if ((isFs || isNpLyrics) && RefreshLitLines(effPos)) ApplyLitLinesChange(isFs, isNpLyrics);
                    if (isFs) UpdateActiveLineWordProgress(effPos, true);
                    if (isNpLyrics) UpdateActiveLineWordProgress(effPos, false);
                    if (isAmMain) UpdateAppleMusicLyricStrip(effPos);
                }
                else if (isAmMain)
                {
                    UpdateAppleMusicLyricStrip(effPos);
                }
            }
            catch { }
        }

        private static List<string> SplitIntoGraphemes(string text, out int trailingSpaces)
        {
            trailingSpaces = 0;
            if (string.IsNullOrEmpty(text)) return new List<string>(0);

            string trimmed = text.TrimEnd(' ');
            trailingSpaces = text.Length - trimmed.Length;
            if (trimmed.Length == 0) return new List<string>(0);

            var list = new List<string>(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsHighSurrogate(trimmed[i]) && i + 1 < trimmed.Length && char.IsLowSurrogate(trimmed[i + 1]))
                {
                    list.Add(trimmed.Substring(i, 2));
                    i++;
                }
                else
                {
                    list.Add(trimmed[i].ToString());
                }
            }
            return list;
        }

        private void SetupWordInlines(TextBlock tb, LyricLine line, TimeSpan pos, List<LyricCharInfo> charList)
        {
            if (tb == null || line == null || line.Words == null || charList == null) return;
            tb.Text = "";
            tb.Inlines.Clear();
            charList.Clear();

            if (line.IsInterlude)
            {
                for (int i = 0; i < line.Words.Count; i++)
                {
                    var w = line.Words[i];
                    var run = new Run { Text = w.Text ?? "" };
                    if (pos >= w.EndTime) run.Foreground = _lyricDotPastBrush;
                    else if (pos >= w.StartTime) run.Foreground = _lyricDotActiveBrush;
                    else run.Foreground = _lyricDotPendingBrush;

                    tb.Inlines.Add(run);
                    charList.Add(new LyricCharInfo { StartTime = w.StartTime, EndTime = w.EndTime, WordIndex = i });
                }
                return;
            }

            for (int i = 0; i < line.Words.Count; i++)
            {
                var w = line.Words[i];
                string rawText = w.Text ?? "";
                if (rawText.Length == 0) continue;

                int lead = 0;
                while (lead < rawText.Length && char.IsWhiteSpace(rawText[lead])) lead++;
                if (lead > 0)
                {
                    var leadRun = new Run { Text = rawText.Substring(0, lead), Foreground = _lyricPendingBrush };
                    tb.Inlines.Add(leadRun);
                    charList.Add(new LyricCharInfo { StartTime = w.StartTime, EndTime = w.EndTime, WordIndex = i });
                    rawText = rawText.Substring(lead);
                    if (rawText.Length == 0) continue;
                }

                var run = new Run { Text = rawText };
                if (pos >= w.EndTime) run.Foreground = _lyricPastBrush;
                else if (pos >= w.StartTime) run.Foreground = _lyricSpotlightBrush;
                else run.Foreground = _lyricPendingBrush;

                tb.Inlines.Add(run);
                charList.Add(new LyricCharInfo { StartTime = w.StartTime, EndTime = w.EndTime, WordIndex = i });
            }
        }

        private void UpdateWordInlines(TextBlock tb, LyricLine line, TimeSpan pos, List<LyricCharInfo> charList)
        {
            if (tb == null || line == null || line.Words == null || charList == null) return;
            int count = tb.Inlines.Count;
            if (count != charList.Count || count == 0)
            {
                SetupWordInlines(tb, line, pos, charList);
                return;
            }

            if (line.IsInterlude)
            {
                for (int i = 0; i < count; i++)
                {
                    var run = tb.Inlines[i] as Run;
                    if (run == null) continue;
                    var info = charList[i];

                    Brush target;
                    if (pos >= info.EndTime) target = _lyricDotPastBrush;
                    else if (pos >= info.StartTime) target = _lyricDotActiveBrush;
                    else target = _lyricDotPendingBrush;

                    if (!object.ReferenceEquals(run.Foreground, target))
                    {
                        run.Foreground = target;
                    }
                }
                return;
            }

            int activeCharIndex = FindActiveCharIndex(charList, pos);

            for (int i = 0; i < count; i++)
            {
                var run = tb.Inlines[i] as Run;
                if (run == null) continue;
                var info = charList[i];

                Brush target;
                if (pos < info.StartTime)
                {
                    if (activeCharIndex >= 0 && i == activeCharIndex + 1)
                    {
                        target = _lyricFlareHeadBrush;
                    }
                    else
                    {
                        target = _lyricPendingBrush;
                    }
                }
                else if (pos < info.EndTime)
                {
                    target = _lyricSpotlightBrush;
                }
                else
                {
                    if (activeCharIndex >= 0 && i == activeCharIndex - 1)
                    {
                        target = _lyricFlareTailBrush;
                    }
                    else
                    {
                        target = _lyricPastBrush;
                    }
                }

                if (!object.ReferenceEquals(run.Foreground, target))
                {
                    run.Foreground = target;
                }
            }
        }

        /// <summary>
        /// Gọi khi dòng active đổi. Dòng cũ nếu còn chữ đang chạy thì để bộ quản lý overlay tự cho "về hưu"
        /// (mờ dần sau khi chữ cuối chạy xong); nếu không có overlay thì trả chữ gốc ngay.
        /// </summary>
        public void ResetWordInlines(int index, bool isFullscreen)
        {
            if (currentLyrics == null || index < 0 || index >= currentLyrics.Count) return;
            if (FindOverlay(isFullscreen ? _fsOverlays : _regularOverlays, index) != null) return;

            var targetListView = isFullscreen ? FullscreenLyricsListView : LyricsListView;
            if (targetListView == null) return;

            var container = targetListView.ContainerFromIndex(index) as FrameworkElement;
            if (container == null) return;

            string sharpName = isFullscreen ? "FullscreenLyricSharpText" : "LyricSharpText";
            var sharpText = FindChildByName(container, sharpName) as TextBlock;
            if (sharpText != null && sharpText.Inlines.Count > 0)
            {
                sharpText.Inlines.Clear();
                sharpText.Text = currentLyrics[index].Text ?? "";
            }
        }

        private static WordOverlayState FindOverlay(List<WordOverlayState> overlays, int lineIndex)
        {
            for (int i = 0; i < overlays.Count; i++)
            {
                if (overlays[i].LineIndex == lineIndex) return overlays[i];
            }
            return null;
        }

        /// <summary>Dòng còn cần hiệu ứng: từ lúc bắt đầu (sớm 0.2s) tới khi chữ cuối hát xong + phần lò xo.</summary>
        private static bool IsLineAnimating(LyricLine l, TimeSpan pos)
        {
            if (l == null || !l.HasWords) return false;
            TimeSpan end = TimeSpan.Zero;
            for (int i = 0; i < l.Words.Count; i++)
            {
                var w = l.Words[i];
                if (!string.IsNullOrEmpty(w.Text) && w.EndTime > end) end = w.EndTime;
            }
            if (end <= l.Time) end = l.EndTime > l.Time ? l.EndTime : l.Time + TimeSpan.FromSeconds(1);
            end += TimeSpan.FromMilliseconds(SpringTailMs + 80);
            return pos >= l.Time - TimeSpan.FromMilliseconds(200) && pos <= end;
        }

        /// <summary>
        /// Mỗi tick: quyết định các dòng đang "sống" (dòng hiện tại + dòng liền trước còn chạy nốt / hát chồng),
        /// dựng overlay cho dòng mới, cập nhật mọi overlay, và cho overlay hết sống mờ dần rồi gỡ.
        /// </summary>
        public void UpdateActiveLineWordProgress(TimeSpan pos, bool isFullscreen)
        {
            if (currentLyrics == null || currentLyrics.Count == 0) return;
            var targetListView = isFullscreen ? FullscreenLyricsListView : LyricsListView;
            if (targetListView == null) return;
            var overlays = isFullscreen ? _fsOverlays : _regularOverlays;
            string sharpName = isFullscreen ? "FullscreenLyricSharpText" : "LyricSharpText";

            // 1. Dòng đang sống: quanh dòng hiện tại cả hai phía (dòng bè nằm ngay dưới dòng chính có thể bắt đầu sau
            //    dòng kế tiếp, và song ca có thể chồng nhiều dòng)
            _liveLineScratch.Clear();
            int cur = currentLyricIndex;
            if (cur >= 0 && cur < currentLyrics.Count)
            {
                for (int i = Math.Max(0, cur - 3); i <= Math.Min(currentLyrics.Count - 1, cur + 2); i++)
                {
                    var l = currentLyrics[i];
                    if (!l.HasWords) continue;
                    if (i == cur || IsLineAnimating(l, pos)) _liveLineScratch.Add(i);
                }
            }

            // 2. Overlay hết sống / container đã bị recycle / đổi cỡ chữ → gỡ (mờ dần nếu vẫn đang hiển thị đúng dòng)
            for (int k = overlays.Count - 1; k >= 0; k--)
            {
                var ov = overlays[k];
                TextBlock sharpNow = null;
                var c = targetListView.ContainerFromIndex(ov.LineIndex) as FrameworkElement;
                if (c != null) sharpNow = FindChildByName(c, sharpName) as TextBlock;

                bool recycled = sharpNow == null || !object.ReferenceEquals(sharpNow, ov.Sharp);
                bool resized = !ov.Pending && ov.Sharp != null &&
                               (Math.Abs(ov.BuiltWidth - ov.Sharp.ActualWidth) > 0.5 || Math.Abs(ov.BuiltFontSize - ov.Sharp.FontSize) > 0.01);
                bool alive = _liveLineScratch.Contains(ov.LineIndex);
                if (!alive || recycled || resized)
                {
                    RetireWordOverlay(ov, alive == false && !recycled && !resized);
                    overlays.RemoveAt(k);
                }
            }

            // 3. Dựng overlay cho dòng sống chưa có, rồi cập nhật tất cả
            for (int n = 0; n < _liveLineScratch.Count; n++)
            {
                int idx = _liveLineScratch[n];
                var line = currentLyrics[idx];
                var ov = FindOverlay(overlays, idx);
                if (ov == null)
                {
                    var container = targetListView.ContainerFromIndex(idx) as FrameworkElement;
                    var sharp = container != null ? FindChildByName(container, sharpName) as TextBlock : null;
                    if (sharp == null) continue;
                    ov = new WordOverlayState { LineIndex = idx, Sharp = sharp, Pending = true };
                    SetupWordInlines(sharp, line, pos, ov.Chars); // vị trí từ chỉ đo được sau khi layout xong → tick sau
                    overlays.Add(ov);
                    continue;
                }

                if (ov.Pending)
                {
                    if (ov.Sharp.Inlines.Count != ov.Chars.Count)
                    {
                        SetupWordInlines(ov.Sharp, line, pos, ov.Chars);
                        continue;
                    }
                    if (TryBuildWordOverlay(ov, line))
                    {
                        ov.Pending = false;
                    }
                    else
                    {
                        UpdateWordInlines(ov.Sharp, line, pos, ov.Chars); // dự phòng: tô màu từng ký tự như cũ
                        continue;
                    }
                }
                UpdateWordOverlay(ov, pos);
            }
        }

        private static int FindActiveCharIndex(List<LyricCharInfo> charList, TimeSpan pos)
        {
            for (int i = 0; i < charList.Count; i++)
            {
                if (pos >= charList[i].StartTime && pos < charList[i].EndTime) return i;
            }
            return -1;
        }

        // ── Per-word overlay engine (Spicy Lyrics parity) ──

        private static readonly Windows.UI.Xaml.Media.Animation.CubicEase _wordEaseOut =
            new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        private static readonly Windows.UI.Xaml.Media.Animation.ElasticEase _wordSpring =
            new Windows.UI.Xaml.Media.Animation.ElasticEase { Oscillations = 1, Springiness = 6, EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut };

        private const double WordPeakScale = 1.045;       // Spicy: 1.05 ở 70% thời lượng từ
        private const double WordLiftFactor = 0.045;      // nhấc tối đa = 4.5% cỡ chữ (~1px ở cỡ 22)
        private const double DotRestScale = 0.75;         // Spicy: dấu chấm nghỉ ở 0.75 / 35%
        private const double DotRestOpacity = 0.35;
        private const double DotLiftFactor = 0.12;        // Spicy: dấu chấm nhấc -0.12em khi tới lượt
        private const double SpringTailMs = 320;          // phần "lò xo" sau khi từ hát xong

        private static Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames KeyFrames(
            DependencyObject target, string property, double v0, double t1, double v1, double t2, double v2,
            Windows.UI.Xaml.Media.Animation.EasingFunctionBase ease1, Windows.UI.Xaml.Media.Animation.EasingFunctionBase ease2)
        {
            var a = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame
            {
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero), Value = v0
            });
            a.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t1)), Value = v1, EasingFunction = ease1
            });
            a.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
            {
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t2)), Value = v2, EasingFunction = ease2
            });
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, target);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, property);
            return a;
        }

        private static Windows.UI.Xaml.Media.Animation.DoubleAnimation OffsetSweep(GradientStop stop, double from, double to, double durMs)
        {
            var a = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
            {
                From = from, To = to, Duration = TimeSpan.FromMilliseconds(durMs),
                EnableDependentAnimation = true // GradientStop.Offset là dependent animation
            };
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, stop);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, "Offset");
            return a;
        }

        private WordVisual CreateWordVisual(string text, TextBlock sharp, bool isDot, TimeSpan start, TimeSpan end)
        {
            double fs = sharp.FontSize;
            var tb = new TextBlock
            {
                Text = text,
                FontSize = fs,
                FontFamily = sharp.FontFamily,
                FontWeight = sharp.FontWeight,
                FontStyle = sharp.FontStyle,
                CharacterSpacing = sharp.CharacterSpacing,
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false
            };
            var ct = new CompositeTransform();
            tb.RenderTransform = ct;
            tb.RenderTransformOrigin = new Point(0.5, 0.6);

            var w = new WordVisual { Text = tb, Transform = ct, Start = start, End = end };
            double d = Math.Max(120, (end - start).TotalMilliseconds);
            double tail = d + SpringTailMs;
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard { FillBehavior = Windows.UI.Xaml.Media.Animation.FillBehavior.Stop };

            if (isDot)
            {
                tb.Foreground = _dotBrush;
                sb.Children.Add(KeyFrames(tb, "Opacity", DotRestOpacity, d * 0.6, 1.0, tail, 1.0, _wordEaseOut, _wordEaseOut));
                sb.Children.Add(KeyFrames(ct, "ScaleX", DotRestScale, d * 0.7, 1.05, tail, 1.0, _wordEaseOut, _wordSpring));
                sb.Children.Add(KeyFrames(ct, "ScaleY", DotRestScale, d * 0.7, 1.05, tail, 1.0, _wordEaseOut, _wordSpring));
                sb.Children.Add(KeyFrames(ct, "TranslateY", 0, d * 0.9, -fs * DotLiftFactor, tail, 0, _wordEaseOut, _wordEaseOut));
            }
            else
            {
                // Gradient quét trái → phải: trắng tới LitStop, mờ dần sang màu chờ trong 20% chiều rộng từ
                w.LitStop = new GradientStop { Color = Windows.UI.Colors.White, Offset = -0.2 };
                w.DimStop = new GradientStop { Color = _wordDimColor, Offset = 0.0 };
                var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
                brush.GradientStops.Add(w.LitStop);
                brush.GradientStops.Add(w.DimStop);
                tb.Foreground = brush;

                sb.Children.Add(OffsetSweep(w.LitStop, -0.2, 1.0, d));
                sb.Children.Add(OffsetSweep(w.DimStop, 0.0, 1.2, d));
                sb.Children.Add(KeyFrames(ct, "ScaleX", 1.0, d * 0.7, WordPeakScale, tail, 1.0, _wordEaseOut, _wordSpring));
                sb.Children.Add(KeyFrames(ct, "ScaleY", 1.0, d * 0.7, WordPeakScale, tail, 1.0, _wordEaseOut, _wordSpring));
                sb.Children.Add(KeyFrames(ct, "TranslateY", 0, d * 0.9, -fs * WordLiftFactor, tail, 0, _wordEaseOut, _wordEaseOut));
            }

            w.Anim = sb;
            ApplyWordState(w, 0, isDot);
            return w;
        }

        /// <summary>Đặt giá trị tĩnh (local) của một từ. Storyboard dùng FillBehavior.Stop nên khi kết thúc sẽ về đúng giá trị này.</summary>
        private static void ApplyWordState(WordVisual w, int state, bool isDot)
        {
            bool sung = state == 2;
            w.Transform.TranslateY = 0;
            if (isDot)
            {
                w.Text.Opacity = sung ? 1.0 : DotRestOpacity;
                w.Transform.ScaleX = sung ? 1.0 : DotRestScale;
                w.Transform.ScaleY = sung ? 1.0 : DotRestScale;
            }
            else
            {
                w.Transform.ScaleX = 1.0;
                w.Transform.ScaleY = 1.0;
                w.LitStop.Offset = sung ? 1.0 : -0.2;
                w.DimStop.Offset = sung ? 1.2 : 0.0;
            }
        }

        private bool TryBuildWordOverlay(WordOverlayState ov, LyricLine line)
        {
            Canvas layer = null;
            var sharp = ov.Sharp;
            try
            {
                if (sharp == null) return false;
                var panel = sharp.Parent as Panel;
                if (panel != null)
                {
                    for (int c = 0; c < panel.Children.Count && layer == null; c++) layer = panel.Children[c] as Canvas;
                }
                if (layer == null || sharp.ActualWidth <= 0 || layer.ActualWidth <= 0) return false; // chưa layout (vd dòng vừa hiện lại)
                StopLayerRetire(layer); // Canvas này có thể đang mờ dần overlay của dòng cũ (container tái sử dụng)

                var chars = ov.Chars;
                var inlines = sharp.Inlines;
                if (inlines.Count == 0 || inlines.Count != chars.Count) return false;

                var toLayer = sharp.TransformToVisual(layer);
                bool isDot = line.IsInterlude;
                double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;

                int i = 0;
                while (i < chars.Count)
                {
                    int word = chars[i].WordIndex;
                    int j = i;
                    var sbText = new System.Text.StringBuilder();
                    while (j < chars.Count && chars[j].WordIndex == word)
                    {
                        var r = inlines[j] as Run;
                        if (r != null) sbText.Append(r.Text);
                        j++;
                    }

                    string text = sbText.ToString().Trim();
                    int k = i;
                    while (k < j && string.IsNullOrWhiteSpace((inlines[k] as Run) != null ? ((Run)inlines[k]).Text : null)) k++;
                    if (text.Length > 0 && k < j)
                    {
                        var rc = ((Run)inlines[k]).ContentStart.GetCharacterRect(LogicalDirection.Forward);
                        if (rc.IsEmpty || rc.Height <= 0)
                        {
                            ClearPartialOverlay(ov, layer);
                            return false; // chưa layout xong → thử lại tick sau
                        }
                        var p = toLayer.TransformPoint(new Point(rc.X, rc.Y));
                        var wv = CreateWordVisual(text, sharp, isDot, chars[i].StartTime, chars[j - 1].EndTime);
                        Canvas.SetLeft(wv.Text, p.X);
                        Canvas.SetTop(wv.Text, p.Y);
                        layer.Children.Add(wv.Text);
                        ov.Words.Add(wv);

                        if (isDot)
                        {
                            wv.Text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X + wv.Text.DesiredSize.Width);
                            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y + rc.Height);
                        }
                    }
                    i = j;
                }
                if (ov.Words.Count == 0)
                {
                    ClearPartialOverlay(ov, layer);
                    return false;
                }

                // Lớp chữ gốc giữ nguyên layout nhưng ẩn đi, chỉ lớp phủ hiển thị
                for (int r = 0; r < inlines.Count; r++)
                {
                    var run = inlines[r] as Run;
                    if (run != null) run.Foreground = _wordHiddenBrush;
                }

                ov.Layer = layer;
                ov.IsInterlude = isDot;
                ov.BuiltWidth = sharp.ActualWidth;
                ov.BuiltFontSize = sharp.FontSize;
                ov.LineEnd = line.EndTime > line.Time ? line.EndTime : chars[chars.Count - 1].EndTime;
                ov.GroupExitStarted = false;
                layer.Opacity = LineOpacity(line, 1.0);

                if (isDot && layer.ActualWidth > 0 && layer.ActualHeight > 0)
                {
                    // Cuối đoạn dạo nhạc: cả nhóm chấm phồng nhẹ rồi thu về 0 và mờ đi (Spicy DotGroup)
                    var lct = layer.RenderTransform as CompositeTransform;
                    if (lct == null)
                    {
                        lct = new CompositeTransform();
                        layer.RenderTransform = lct;
                    }
                    layer.RenderTransformOrigin = new Point(
                        Math.Max(0, Math.Min(1, (minX + maxX) / 2 / layer.ActualWidth)),
                        Math.Max(0, Math.Min(1, (minY + maxY) / 2 / layer.ActualHeight)));
                    var exit = new Windows.UI.Xaml.Media.Animation.Storyboard(); // HoldEnd: giữ ẩn tới khi đổi dòng
                    exit.Children.Add(KeyFrames(lct, "ScaleX", 1.0, 110, 1.12, 400, 0.0, _wordEaseOut, _wordEaseOut));
                    exit.Children.Add(KeyFrames(lct, "ScaleY", 1.0, 110, 1.12, 400, 0.0, _wordEaseOut, _wordEaseOut));
                    exit.Children.Add(KeyFrames(layer, "Opacity", layer.Opacity, 150, layer.Opacity, 400, 0.0, _wordEaseOut, _wordEaseOut));
                    ov.GroupExit = exit;
                }
                return true;
            }
            catch
            {
                ClearPartialOverlay(ov, layer);
                return false;
            }
        }

        /// <summary>Hoàn tác phần overlay dựng dở (đo thất bại) nhưng giữ trạng thái chờ để thử lại ở tick sau.</summary>
        private static void ClearPartialOverlay(WordOverlayState ov, Canvas layer)
        {
            if (layer != null) layer.Children.Clear();
            ov.Words.Clear();
            if (ov.GroupExit != null)
            {
                try { ov.GroupExit.Stop(); } catch { }
                ov.GroupExit = null;
            }
        }

        private void UpdateWordOverlay(WordOverlayState ov, TimeSpan pos)
        {
            for (int i = 0; i < ov.Words.Count; i++)
            {
                var w = ov.Words[i];
                int state = pos < w.Start ? 0 : (pos < w.End ? 1 : 2);
                if (state == w.State) continue;
                int prev = w.State;
                w.State = state;

                // Bắt đầu hát — kể cả khi từ quá ngắn bị lọt giữa 2 tick (0 → 2 trong < 250ms)
                bool startAnim = state == 1 || (state == 2 && prev == 0 && (pos - w.End).TotalMilliseconds < 250);
                if (startAnim)
                {
                    w.Anim.Stop();
                    ApplyWordState(w, 2, ov.IsInterlude);
                    w.Anim.Begin();
                    var elapsed = pos - w.Start;
                    if (elapsed.TotalMilliseconds > 30) w.Anim.Seek(elapsed); // vào giữa từ (seek / vừa mở lyrics)
                }
                else if (state == 2)
                {
                    if (prev != 1)
                    {
                        w.Anim.Stop();
                        ApplyWordState(w, 2, ov.IsInterlude); // tua qua: hiện trạng thái đã hát ngay
                    }
                    // prev == 1: để animation tự chạy nốt phần lò xo
                }
                else
                {
                    w.Anim.Stop();
                    ApplyWordState(w, 0, ov.IsInterlude); // tua ngược
                }
            }

            if (ov.IsInterlude && ov.GroupExit != null && !ov.GroupExitStarted &&
                ov.LineEnd > TimeSpan.Zero && pos >= ov.LineEnd - TimeSpan.FromMilliseconds(400))
            {
                ov.GroupExitStarted = true;
                ov.GroupExit.Begin();
            }
        }

        /// <summary>Gỡ overlay ngay lập tức (đổi bài, container bị recycle, đo lại vị trí).</summary>
        private void TeardownWordOverlay(WordOverlayState ov, Canvas layerOverride = null)
        {
            if (ov.GroupExit != null)
            {
                try { ov.GroupExit.Stop(); } catch { }
                ov.GroupExit = null;
            }
            for (int i = 0; i < ov.Words.Count; i++)
            {
                try { ov.Words[i].Anim.Stop(); } catch { }
            }

            var layer = layerOverride ?? ov.Layer;
            if (layer != null)
            {
                StopLayerRetire(layer);
                layer.Children.Clear();
                layer.Opacity = 1.0;
                var lct = layer.RenderTransform as CompositeTransform;
                if (lct != null) { lct.ScaleX = 1.0; lct.ScaleY = 1.0; }
            }

            RestoreSharpText(ov);
            ov.Words.Clear();
            ov.Chars.Clear();
            ov.LineIndex = -1;
            ov.Sharp = null;
            ov.Layer = null;
            ov.Pending = false;
            ov.GroupExitStarted = false;
        }

        /// <summary>
        /// Dòng đã chạy xong hiệu ứng: trả chữ gốc (đang ở trạng thái mờ của dòng không active) ở dưới,
        /// còn lớp phủ sáng phía trên mờ dần → chuyển mượt thay vì tắt phụt.
        /// </summary>
        private void RetireWordOverlay(WordOverlayState ov, bool fade)
        {
            var layer = ov.Layer;
            if (!fade || ov.Pending || layer == null || layer.Children.Count == 0 || ov.GroupExitStarted)
            {
                TeardownWordOverlay(ov); // dấu chấm đã tự thu lại/biến mất, hoặc không cần mờ dần
                return;
            }

            for (int i = 0; i < ov.Words.Count; i++)
            {
                try { ov.Words[i].Anim.Stop(); } catch { }
            }
            if (ov.GroupExit != null)
            {
                try { ov.GroupExit.Stop(); } catch { }
                ov.GroupExit = null;
            }
            RestoreSharpText(ov);

            StopLayerRetire(layer);
            var fadeOut = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = 0.0, Duration = TimeSpan.FromMilliseconds(RetireFadeMs), EasingFunction = _wordEaseOut
            };
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeOut, layer);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeOut, "Opacity");
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard();
            sb.Children.Add(fadeOut);
            sb.Completed += (s, e) =>
            {
                Windows.UI.Xaml.Media.Animation.Storyboard current;
                if (_retiringLayers.TryGetValue(layer, out current) && object.ReferenceEquals(current, sb))
                {
                    _retiringLayers.Remove(layer);
                    try { sb.Stop(); } catch { }
                    layer.Children.Clear();
                    layer.Opacity = 1.0;
                }
            };
            _retiringLayers[layer] = sb;
            sb.Begin();

            ov.Words.Clear();
            ov.Chars.Clear();
            ov.LineIndex = -1;
            ov.Sharp = null;
            ov.Layer = null;
            ov.GroupExitStarted = false;
        }

        /// <summary>Nếu Canvas đang mờ dần overlay cũ → dừng ngay và dọn sạch (để dựng overlay mới lên).</summary>
        private void StopLayerRetire(Canvas layer)
        {
            Windows.UI.Xaml.Media.Animation.Storyboard sb;
            if (layer != null && _retiringLayers.TryGetValue(layer, out sb))
            {
                _retiringLayers.Remove(layer);
                try { sb.Stop(); } catch { }
                layer.Children.Clear();
                layer.Opacity = 1.0;
            }
        }

        /// <summary>Trả lại chữ gốc cho TextBlock của dòng (các run đang bị ẩn / tô màu dự phòng).</summary>
        private static void RestoreSharpText(WordOverlayState ov)
        {
            if (ov.Sharp == null || ov.LineIndex < 0) return;
            try
            {
                var bound = ov.Sharp.DataContext as LyricLine;
                ov.Sharp.Inlines.Clear();
                ov.Sharp.Text = bound != null ? (bound.Text ?? "") : "";
            }
            catch { }
        }

        private bool IsSharpInOverlay(TextBlock sharp, bool isFullscreen)
        {
            var overlays = isFullscreen ? _fsOverlays : _regularOverlays;
            for (int i = 0; i < overlays.Count; i++)
            {
                if (object.ReferenceEquals(overlays[i].Sharp, sharp)) return true;
            }
            return false;
        }

        private static bool SetLyricContainerVisibility(ListViewBase lv, int index, Visibility vis)
        {
            if (lv == null) return false;
            var container = lv.ContainerFromIndex(index) as UIElement;
            if (container == null || container.Visibility == vis) return false;
            container.Visibility = vis;
            return true;
        }

        /// <summary>Container được recycle: đồng bộ lại trạng thái ẩn/hiện theo dòng mới (tránh dòng thường bị "kẹt" ẩn).</summary>
        private static void SyncRecycledContainerVisibility(ContainerContentChangingEventArgs args)
        {
            var line = args.Item as LyricLine;
            var vis = line != null ? line.LineVisibility : Visibility.Visible;
            if (args.ItemContainer.Visibility != vis) args.ItemContainer.Visibility = vis;
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
        {
            var cur = child;
            for (int depth = 0; cur != null && depth < 32; depth++)
            {
                if (object.ReferenceEquals(cur, ancestor)) return true;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        /// <summary>Container bị recycle sang dòng khác → gỡ lớp phủ để không "dính" từ của dòng cũ.</summary>
        private void ReleaseLyricEffectsInContainer(FrameworkElement container, int itemIndex, bool isFullscreen)
        {
            if (container == null) return;
            var overlays = isFullscreen ? _fsOverlays : _regularOverlays;
            for (int k = overlays.Count - 1; k >= 0; k--)
            {
                var ov = overlays[k];
                if (ov.Sharp != null && itemIndex != ov.LineIndex && IsDescendantOf(ov.Sharp, container))
                {
                    TeardownWordOverlay(ov);
                    overlays.RemoveAt(k);
                }
            }

            var layer = FindChildByName(container, isFullscreen ? "FullscreenLyricWordLayer" : "LyricWordLayer") as Canvas;
            if (layer == null) return;
            for (int k = 0; k < overlays.Count; k++)
            {
                if (object.ReferenceEquals(overlays[k].Layer, layer)) return; // đang dùng bởi overlay còn sống
            }
            StopLayerRetire(layer);
            if (layer.Children.Count > 0)
            {
                layer.Children.Clear();
                layer.Opacity = 1.0;
            }
        }

        private void ResetAllLyricEffects()
        {
            foreach (var overlays in new[] { _regularOverlays, _fsOverlays })
            {
                for (int k = 0; k < overlays.Count; k++) TeardownWordOverlay(overlays[k]);
                overlays.Clear();
            }
            foreach (var kv in new List<KeyValuePair<Canvas, Windows.UI.Xaml.Media.Animation.Storyboard>>(_retiringLayers))
            {
                try { kv.Value.Stop(); } catch { }
                kv.Key.Children.Clear();
                kv.Key.Opacity = 1.0;
            }
            _retiringLayers.Clear();
        }

        // ── Several lines sung at once (duets, background vocals under their line) ──
        // currentLyricIndex is the line the view follows (scroll, mini lyric). Lines that started earlier and are still
        // being sung stay lit with it: _litLyricLines holds them (never currentLyricIndex itself).
        private List<int> _litLyricLines = new List<int>(4);
        private List<int> _litLyricLinesPrev = new List<int>(4);
        private static readonly TimeSpan LyricLeadTime = TimeSpan.FromSeconds(0.2);
        // A line ending within this of the next one's start is a hand-over, not a duet: it is not kept lit
        private static readonly TimeSpan LitOverlapGrace = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// The line to follow at <paramref name="pos"/>: the last one that has started (0.2 s early). Lines are not strictly
        /// ordered by start time any more (a background line sits under its line even when the next line starts first),
        /// so the whole list is scanned instead of stopping at the first line not started.
        /// </summary>
        private int FindLyricIndexAt(TimeSpan pos)
        {
            int idx = -1;
            var early = pos + LyricLeadTime;
            for (int i = 0; i < currentLyrics.Count; i++)
            {
                if (currentLyrics[i].Time <= early) idx = i;
            }
            return idx;
        }

        private bool IsLyricLineLit(int index)
        {
            return index >= 0 && (index == currentLyricIndex || _litLyricLines.Contains(index));
        }

        /// <summary>Recomputes the lines lit besides the current one. True when the set changed (old set kept in _litLyricLinesPrev).</summary>
        private bool RefreshLitLines(TimeSpan pos)
        {
            var next = _litLyricLinesPrev;
            next.Clear();
            int cur = currentLyricIndex;
            if (currentLyrics != null && cur >= 0 && cur < currentLyrics.Count)
            {
                var early = pos + LyricLeadTime;
                for (int i = Math.Max(0, cur - 3); i <= Math.Min(currentLyrics.Count - 1, cur + 3); i++)
                {
                    if (i == cur) continue;
                    var l = currentLyrics[i];
                    if (l.IsInterlude) continue;
                    var end = l.SungEnd;
                    if (end > TimeSpan.Zero && l.Time <= early && pos < end - LitOverlapGrace) next.Add(i);
                }
            }

            bool changed = next.Count != _litLyricLines.Count;
            for (int i = 0; !changed && i < next.Count; i++) changed = next[i] != _litLyricLines[i];
            // Swap: _litLyricLines = new set, _litLyricLinesPrev = old set (for the callers that animate the difference)
            _litLyricLinesPrev = _litLyricLines;
            _litLyricLines = next;
            return changed;
        }

        private void ClearLitLines()
        {
            _litLyricLines.Clear();
            _litLyricLinesPrev.Clear();
        }

        /// <summary>
        /// The lit set changed while the current line stayed: repaint the lines that joined or left it (bound opacity /
        /// colour for both views, plus the container scale of the Spotify style and the container fade of fullscreen).
        /// </summary>
        private void ApplyLitLinesChange(bool isFullscreen, bool isRegular)
        {
            UpdateLyricsVisualState(currentLyricIndex);
            foreach (var list in new[] { _litLyricLines, _litLyricLinesPrev })
            {
                for (int n = 0; n < list.Count; n++)
                {
                    int i = list[n];
                    if (i == currentLyricIndex || i >= currentLyrics.Count) continue;
                    bool lit = IsLyricLineLit(i);
                    if (isFullscreen && FullscreenLyricsListView != null)
                    {
                        var fc = FullscreenLyricsListView.ContainerFromIndex(i) as FrameworkElement;
                        if (fc != null) AnimateOpacity(fc, lit ? 1.0 : 0.5);
                    }
                    if (isRegular && !_isAppleMusicStyle && LyricsListView != null)
                    {
                        var c = LyricsListView.ContainerFromIndex(i) as FrameworkElement;
                        if (c != null) AnimateLyricContainer(c, i, lit ? 1.0 : 0.85, lit ? 1.0 : 0.5);
                    }
                }
            }
        }

        /// <summary>Spotify style: eases a line container to a scale / opacity (independent animations, own storyboard).</summary>
        private void AnimateLyricContainer(FrameworkElement container, int index, double scale, double opacity)
        {
            var st = EnsureLyricScale(container, index, container.RenderTransform is ScaleTransform ? ((ScaleTransform)container.RenderTransform).ScaleX : scale);
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard();
            foreach (var t in new[] { new { Target = (DependencyObject)st, Prop = "ScaleX", To = scale },
                                      new { Target = (DependencyObject)st, Prop = "ScaleY", To = scale },
                                      new { Target = (DependencyObject)container, Prop = "Opacity", To = opacity } })
            {
                var a = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
                {
                    To = t.To, Duration = TimeSpan.FromMilliseconds(400), EasingFunction = _wordEaseOut
                };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(a, t.Target);
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(a, t.Prop);
                sb.Children.Add(a);
            }
            sb.Begin();
        }

        /// <summary>
        /// Spotify style: the container's ScaleTransform (created at <paramref name="initialScale"/> if missing), anchored on
        /// the side the line is drawn on — a right-aligned duet line scales around its right edge. Recycled containers
        /// keep their transform, so the origin is set every time.
        /// </summary>
        private ScaleTransform EnsureLyricScale(FrameworkElement container, int index, double initialScale)
        {
            var st = container.RenderTransform as ScaleTransform;
            if (st == null)
            {
                st = new ScaleTransform { ScaleX = initialScale, ScaleY = initialScale };
                container.RenderTransform = st;
            }
            bool right = currentLyrics != null && index >= 0 && index < currentLyrics.Count && currentLyrics[index].IsOppositeSide;
            container.RenderTransformOrigin = new Point(right ? 1 : 0, 0.5);
            return st;
        }

        /// <summary>The line the mini lyric (player page) shows: a background line never replaces the line it belongs to.</summary>
        private int MiniLyricIndex()
        {
            int cur = currentLyricIndex;
            if (cur < 0 || cur >= currentLyrics.Count || !currentLyrics[cur].IsBackground) return cur;
            for (int n = _litLyricLines.Count - 1; n >= 0; n--)
            {
                int i = _litLyricLines[n];
                if (i < currentLyrics.Count && !currentLyrics[i].IsBackground) return i;
            }
            return cur;
        }

        // ── Background vocals (lời bè) ──

        // Cỡ chữ dòng dấu chấm dạo nhạc so với lyric thường (glyph "•" vốn nhỏ nên cần phóng to hơn chữ)
        private const double InterludeFontScale = 1.7;

        private const double BackgroundVocalOpacityFactor = 0.72;

        private static double LineOpacity(LyricLine l, double value)
        {
            return l.IsBackground ? value * BackgroundVocalOpacityFactor : value;
        }

        private double GetLyricLineFontSize(LyricLine l)
        {
            if (l.IsInterlude) return _lyricFontSize * InterludeFontScale;
            if (l.Time >= TimeSpan.FromHours(1) && !string.IsNullOrEmpty(l.Text)) return _lyricFontSize * 0.65; // dòng ghi công nguồn lyrics
            if (l.IsBackground) return _lyricFontSize * 0.82;
            return _lyricFontSize;
        }

        /// <summary>True khi CẢ dòng nằm trong một cặp ngoặc, vd "(Ah-ah, ah-ah)" — không tính "(Ah) I love you (yeah)".</summary>
        private static bool IsParenthesizedLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            string t = text.Trim();
            if (t.Length < 3 || t[0] != '(' || t[t.Length - 1] != ')') return false;
            int depth = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (t[i] == '(') depth++;
                else if (t[i] == ')')
                {
                    depth--;
                    if (depth == 0 && i < t.Length - 1) return false;
                }
            }
            return depth == 0;
        }

        // ── Quick Lyrics Timing Offset (+/- 100 ms, Reset) ──

        private const int LyricsOffsetStepMs = 100;
        private const int LyricsOffsetMaxMs = 30000;
        private int _lyricsOffsetMs = 0;
        private bool _lyricsOffsetLoaded = false;

        private void EnsureLyricsOffsetLoaded()
        {
            if (_lyricsOffsetLoaded) return;
            _lyricsOffsetLoaded = true;
            try
            {
                object raw;
                if (Windows.Storage.ApplicationData.Current.LocalSettings.Values.TryGetValue("LyricsOffsetMs", out raw))
                {
                    int v = Convert.ToInt32(raw);
                    if (v >= -LyricsOffsetMaxMs && v <= LyricsOffsetMaxMs)
                        _lyricsOffsetMs = v;
                }
            }
            catch { }
        }

        private TimeSpan ApplyLyricsOffset(TimeSpan rawPos)
        {
            EnsureLyricsOffsetLoaded();
            if (_lyricsOffsetMs == 0) return rawPos;
            TimeSpan adjusted = rawPos - TimeSpan.FromMilliseconds(_lyricsOffsetMs);
            return adjusted > TimeSpan.Zero ? adjusted : TimeSpan.Zero;
        }

        private void UpdateLyricsOffsetUI()
        {
            EnsureLyricsOffsetLoaded();
            bool hasTimed = currentLyrics != null && currentLyrics.Count > 0
                         && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;

            if (LyricsOffsetFloatingRow != null)
                LyricsOffsetFloatingRow.Visibility = hasTimed ? Visibility.Visible : Visibility.Collapsed;
            if (!hasTimed && LyricsOffsetPill != null)
                LyricsOffsetPill.Visibility = Visibility.Collapsed;

            if (LyricsOffsetValueText != null)
            {
                string signed = _lyricsOffsetMs > 0 ? ("+" + _lyricsOffsetMs.ToString()) : _lyricsOffsetMs.ToString();
                LyricsOffsetValueText.Text = Services.Loc.F("Lyrics_OffsetMsFormat", "{0} ms", signed);
            }
            if (LyricsOffsetResetBtn != null)
            {
                LyricsOffsetResetBtn.Visibility = _lyricsOffsetMs != 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void SetLyricsOffsetMs(int newOffsetMs)
        {
            if (newOffsetMs < -LyricsOffsetMaxMs) newOffsetMs = -LyricsOffsetMaxMs;
            if (newOffsetMs > LyricsOffsetMaxMs) newOffsetMs = LyricsOffsetMaxMs;
            _lyricsOffsetLoaded = true;
            _lyricsOffsetMs = newOffsetMs;
            try
            {
                Windows.Storage.ApplicationData.Current.LocalSettings.Values["LyricsOffsetMs"] = newOffsetMs;
            }
            catch { }

            UpdateLyricsOffsetUI();

            if (currentLyrics != null && currentLyrics.Count > 0)
            {
                StopLyricsStagger();
                TimeSpan rawPos = TimeSpan.Zero;
                try { if (_appMediaPlayer != null) rawPos = _appMediaPlayer.Position; } catch { }
                TimeSpan effPos = ApplyLyricsOffset(rawPos);
                int newIdx = FindLyricIndexAt(effPos);
                if (newIdx != currentLyricIndex)
                {
                    int oldIdx = currentLyricIndex;
                    currentLyricIndex = newIdx;
                    if (oldIdx >= 0) ResetWordInlines(oldIdx, false);
                    RefreshLitLines(effPos);
                    if (newIdx >= 0) ForceUpdateLyricUI(oldIdx);
                    else UpdateLyricsVisualState(oldIdx);
                }
                else
                {
                    UpdateActiveLineWordProgress(effPos, false);
                    UpdateAppleMusicLyricStrip(effPos, force: true);
                    SyncCanvasIdleLyric();
                }
            }
        }

        private void ToggleLyricsOffsetPill_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            if (LyricsOffsetPill == null) return;
            UpdateLyricsOffsetUI();
            LyricsOffsetPill.Visibility = LyricsOffsetPill.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void LyricsOffsetMinus_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            EnsureLyricsOffsetLoaded();
            SetLyricsOffsetMs(_lyricsOffsetMs - LyricsOffsetStepMs);
        }

        private void LyricsOffsetPlus_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            EnsureLyricsOffsetLoaded();
            SetLyricsOffsetMs(_lyricsOffsetMs + LyricsOffsetStepMs);
        }

        private void LyricsOffsetReset_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            SetLyricsOffsetMs(0);
        }

        // ── Apple Music Lyric Strip (MAIN Player, above seek bar) ──

        private enum StripKind { None, Waiting, Sung }

        private sealed class StripWordSpan
        {
            public TimeSpan Start;
            public TimeSpan End;
            public double LeftPx;
            public double RightPx;
        }

        private static readonly SolidColorBrush _stripBrightBrush = new SolidColorBrush(Colors.White);
        private static readonly SolidColorBrush _stripUnsungBrush = new SolidColorBrush(Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF));

        private StripKind _stripKind = StripKind.None;
        private int _stripLastIndex = -99;
        private string _stripLastText = null;
        private string _stripRenderedText = "";
        private bool _stripHasWords = false;
        private bool _stripWasVisibleOnScreen = false;
        private double _stripMeasuredWidth = 0;
        private double _stripLastClipW = -1.0;
        private readonly List<StripWordSpan> _stripWordSpans = new List<StripWordSpan>(16);
        private TextBlock _stripMeasureTb;
        private Windows.UI.Xaml.Media.Animation.Storyboard _stripMarqueeSb;
        private Windows.UI.Xaml.Media.Animation.Storyboard _stripTransitionSb;
        private int _stripTransitionGen = 0;
        private RectangleGeometry _stripLitClip;
        private RectangleGeometry _stripOutLitClip;

        private bool IsAppleMusicMainStripVisible()
        {
            return _isAppleMusicStyle
                && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                && (FullscreenLyricsView == null || FullscreenLyricsView.Visibility != Visibility.Visible)
                && (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0);
        }

        private bool IsStripFrameSweepActive()
        {
            return !Services.MemoryHelper.IsLowMemoryDevice
                && _stripKind == StripKind.Sung
                && _stripHasWords
                && _stripWordSpans.Count > 0
                && !_isSliderManipulating
                && _lyricsWordTimer != null && _lyricsWordTimer.IsEnabled
                && IsAppleMusicMainStripVisible();
        }

        private double MeasureStripTextWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0.0;
            if (_stripMeasureTb == null)
            {
                _stripMeasureTb = new TextBlock
                {
                    FontSize = AppleMusicLyricStripBaseText != null ? AppleMusicLyricStripBaseText.FontSize : 14,
                    FontWeight = AppleMusicLyricStripBaseText != null ? AppleMusicLyricStripBaseText.FontWeight : Windows.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.NoWrap
                };
                if (AppleMusicLyricStripBaseText != null && AppleMusicLyricStripBaseText.FontFamily != null)
                {
                    _stripMeasureTb.FontFamily = AppleMusicLyricStripBaseText.FontFamily;
                }
            }
            _stripMeasureTb.Text = text;
            _stripMeasureTb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return _stripMeasureTb.DesiredSize.Width;
        }

        private void EnsureStripHostClip()
        {
            if (AppleMusicLyricStripClipHost == null || AppleMusicLyricStripClipHost.Clip != null) return;
            double w = AppleMusicLyricStripClipHost.ActualWidth;
            double h = AppleMusicLyricStripClipHost.ActualHeight > 0 ? AppleMusicLyricStripClipHost.ActualHeight : 22.0;
            if (w > 0)
            {
                AppleMusicLyricStripClipHost.Clip = new RectangleGeometry
                {
                    Rect = new Rect(0, -4, w, h + 8)
                };
            }
        }

        private void AppleMusicLyricStrip_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (NowPlayingPivot == null || currentLyrics == null || currentLyrics.Count == 0) return;
            if (LyricsListView == null || LyricsListView.Visibility != Visibility.Visible) return;
            NowPlayingPivot.SelectedIndex = 1;
        }

        private void AppleMusicLyricStripClipHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (AppleMusicLyricStripClipHost == null) return;
            AppleMusicLyricStripClipHost.Clip = new RectangleGeometry
            {
                Rect = new Rect(0, -4, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height + 8))
            };
        }

        private void AppleMusicLyricStripCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // Viewport clipping is handled by AppleMusicLyricStripClipHost so vertical slide transitions fade cleanly
        }

        private void StopAppleMusicLyricStripMarquee()
        {
            if (_stripMarqueeSb != null)
            {
                try { _stripMarqueeSb.Stop(); } catch { }
                _stripMarqueeSb = null;
            }
            if (AppleMusicLyricStripTranslate != null)
            {
                AppleMusicLyricStripTranslate.X = 0;
            }
        }

        private void StopAppleMusicLyricStripTransition()
        {
            _stripTransitionGen++;
            if (_stripTransitionSb != null)
            {
                try { _stripTransitionSb.Stop(); } catch { }
                _stripTransitionSb = null;
            }
            if (AppleMusicLyricStripOutLayer != null)
            {
                AppleMusicLyricStripOutLayer.Visibility = Visibility.Collapsed;
                AppleMusicLyricStripOutLayer.Opacity = 0;
            }
            if (AppleMusicLyricStripOutY != null) AppleMusicLyricStripOutY.Y = 0;
            if (AppleMusicLyricStripOutX != null) AppleMusicLyricStripOutX.X = 0;
            if (AppleMusicLyricStripOutDots != null) AppleMusicLyricStripOutDots.Visibility = Visibility.Collapsed;
            if (AppleMusicLyricStripOutCanvas != null) AppleMusicLyricStripOutCanvas.Visibility = Visibility.Collapsed;
            if (AppleMusicLyricStripOutBaseText != null) AppleMusicLyricStripOutBaseText.Text = "";
            if (AppleMusicLyricStripOutLitText != null)
            {
                AppleMusicLyricStripOutLitText.Text = "";
                AppleMusicLyricStripOutLitText.Clip = null;
                AppleMusicLyricStripOutLitText.Visibility = Visibility.Collapsed;
            }
            if (AppleMusicLyricStripActiveLayer != null) AppleMusicLyricStripActiveLayer.Opacity = 1;
            if (AppleMusicLyricStripActiveY != null) AppleMusicLyricStripActiveY.Y = 0;
        }

        private static Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames CreateStripKeyFrameAnim(
            DependencyObject target, string property, double fromVal, double toVal, double durationMs)
        {
            var anim = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame
            {
                Value = fromVal,
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero)
            });
            anim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.SplineDoubleKeyFrame
            {
                Value = toVal,
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)),
                KeySpline = new Windows.UI.Xaml.Media.Animation.KeySpline
                {
                    ControlPoint1 = new Point(0.4, 0.0),
                    ControlPoint2 = new Point(0.2, 1.0)
                }
            });
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, target);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, property);
            return anim;
        }

        private void StartAppleMusicLyricStripTransition(
            StripKind outKind, string outText, bool outHadWords,
            double outStartOpacity, double outStartY, double outMarqueeX, Rect? outLitClipRect,
            bool hasIncoming)
        {
            if (AppleMusicLyricStripActiveLayer == null || AppleMusicLyricStripActiveY == null) return;

            _stripTransitionGen++;
            int gen = _stripTransitionGen;
            if (_stripTransitionSb != null)
            {
                try { _stripTransitionSb.Stop(); } catch { }
                _stripTransitionSb = null;
            }

            double hostH = (AppleMusicLyricStripClipHost != null && AppleMusicLyricStripClipHost.ActualHeight > 0)
                ? AppleMusicLyricStripClipHost.ActualHeight
                : 22.0;
            double slidePx = Services.LyricsMotionMath.ComputeStripSlideOffsetPx(hostH);
            if (slidePx <= 0.0) slidePx = 7.7;

            bool hasOutgoing = false;
            if (AppleMusicLyricStripOutLayer != null && AppleMusicLyricStripOutY != null)
            {
                if (outKind == StripKind.Waiting && outStartOpacity > 0.01)
                {
                    hasOutgoing = true;
                    if (AppleMusicLyricStripOutDots != null) AppleMusicLyricStripOutDots.Visibility = Visibility.Visible;
                    if (AppleMusicLyricStripOutCanvas != null) AppleMusicLyricStripOutCanvas.Visibility = Visibility.Collapsed;
                }
                else if (outKind == StripKind.Sung && !string.IsNullOrEmpty(outText) && outStartOpacity > 0.01)
                {
                    hasOutgoing = true;
                    if (AppleMusicLyricStripOutDots != null) AppleMusicLyricStripOutDots.Visibility = Visibility.Collapsed;
                    if (AppleMusicLyricStripOutCanvas != null) AppleMusicLyricStripOutCanvas.Visibility = Visibility.Visible;
                    if (AppleMusicLyricStripOutX != null) AppleMusicLyricStripOutX.X = outMarqueeX;
                    if (AppleMusicLyricStripOutBaseText != null)
                    {
                        AppleMusicLyricStripOutBaseText.Foreground = outHadWords ? _stripUnsungBrush : _stripBrightBrush;
                        AppleMusicLyricStripOutBaseText.Text = outText;
                    }
                    if (AppleMusicLyricStripOutLitText != null)
                    {
                        if (outHadWords && outLitClipRect.HasValue)
                        {
                            if (_stripOutLitClip == null) _stripOutLitClip = new RectangleGeometry();
                            _stripOutLitClip.Rect = outLitClipRect.Value;
                            AppleMusicLyricStripOutLitText.Clip = _stripOutLitClip;
                            AppleMusicLyricStripOutLitText.Foreground = _stripBrightBrush;
                            AppleMusicLyricStripOutLitText.Text = outText;
                            AppleMusicLyricStripOutLitText.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            AppleMusicLyricStripOutLitText.Text = "";
                            AppleMusicLyricStripOutLitText.Clip = null;
                            AppleMusicLyricStripOutLitText.Visibility = Visibility.Collapsed;
                        }
                    }
                }
            }

            if (!hasOutgoing && !hasIncoming)
            {
                StopAppleMusicLyricStripTransition();
                return;
            }

            double durMs = Services.LyricsMotionMath.StripLineChangeMs;
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard();

            if (hasOutgoing)
            {
                AppleMusicLyricStripOutLayer.Opacity = outStartOpacity;
                AppleMusicLyricStripOutY.Y = outStartY;
                AppleMusicLyricStripOutLayer.Visibility = Visibility.Visible;
                sb.Children.Add(CreateStripKeyFrameAnim(AppleMusicLyricStripOutLayer, "Opacity", outStartOpacity, 0.0, durMs));
                sb.Children.Add(CreateStripKeyFrameAnim(AppleMusicLyricStripOutY, "Y", outStartY, -slidePx, durMs));
            }
            else if (AppleMusicLyricStripOutLayer != null)
            {
                AppleMusicLyricStripOutLayer.Visibility = Visibility.Collapsed;
                AppleMusicLyricStripOutLayer.Opacity = 0;
            }

            if (hasIncoming)
            {
                AppleMusicLyricStripActiveLayer.Opacity = 0.0;
                AppleMusicLyricStripActiveY.Y = slidePx;
                sb.Children.Add(CreateStripKeyFrameAnim(AppleMusicLyricStripActiveLayer, "Opacity", 0.0, 1.0, durMs));
                sb.Children.Add(CreateStripKeyFrameAnim(AppleMusicLyricStripActiveY, "Y", slidePx, 0.0, durMs));
            }
            else
            {
                AppleMusicLyricStripActiveLayer.Opacity = 1.0;
                AppleMusicLyricStripActiveY.Y = 0.0;
            }

            sb.Completed += (s, e) =>
            {
                if (gen != _stripTransitionGen) return;
                _stripTransitionSb = null;
                if (AppleMusicLyricStripOutLayer != null)
                {
                    AppleMusicLyricStripOutLayer.Visibility = Visibility.Collapsed;
                    AppleMusicLyricStripOutLayer.Opacity = 0;
                }
                if (AppleMusicLyricStripOutY != null) AppleMusicLyricStripOutY.Y = 0;
                if (AppleMusicLyricStripOutX != null) AppleMusicLyricStripOutX.X = 0;
                if (AppleMusicLyricStripOutDots != null) AppleMusicLyricStripOutDots.Visibility = Visibility.Collapsed;
                if (AppleMusicLyricStripOutCanvas != null) AppleMusicLyricStripOutCanvas.Visibility = Visibility.Collapsed;
                if (AppleMusicLyricStripOutBaseText != null) AppleMusicLyricStripOutBaseText.Text = "";
                if (AppleMusicLyricStripOutLitText != null)
                {
                    AppleMusicLyricStripOutLitText.Text = "";
                    AppleMusicLyricStripOutLitText.Clip = null;
                    AppleMusicLyricStripOutLitText.Visibility = Visibility.Collapsed;
                }
                if (AppleMusicLyricStripActiveLayer != null) AppleMusicLyricStripActiveLayer.Opacity = 1.0;
                if (AppleMusicLyricStripActiveY != null) AppleMusicLyricStripActiveY.Y = 0.0;
                try { sb.Stop(); } catch { }
            };

            _stripTransitionSb = sb;
            sb.Begin();
        }

        private void StartAppleMusicLyricStripMarqueeIfNeeded()
        {
            if (_stripMarqueeSb != null || AppleMusicLyricStripCanvas == null || AppleMusicLyricStripTranslate == null) return;
            if (_stripMeasuredWidth <= 0 && AppleMusicLyricStripBaseText != null)
            {
                AppleMusicLyricStripBaseText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _stripMeasuredWidth = AppleMusicLyricStripBaseText.DesiredSize.Width;
            }
            double canvasW = AppleMusicLyricStripCanvas.ActualWidth;
            if (canvasW <= 0 && AppleMusicBottomCluster != null && AppleMusicBottomCluster.ActualWidth > 0)
                canvasW = Math.Max(0, AppleMusicBottomCluster.ActualWidth - 40);

            if (_stripMeasuredWidth > canvasW && canvasW > 0)
            {
                double overflow = _stripMeasuredWidth - canvasW + 16;
                double durationSec = Math.Max(2.0, overflow / 34.0);
                var move = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
                move.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                {
                    Value = 0,
                    KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.2))
                });
                move.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                {
                    Value = -overflow,
                    KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.2 + durationSec))
                });
                move.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                {
                    Value = -overflow,
                    KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.5 + durationSec))
                });
                move.RepeatBehavior = Windows.UI.Xaml.Media.Animation.RepeatBehavior.Forever;
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(move, AppleMusicLyricStripTranslate);
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(move, "X");
                _stripMarqueeSb = new Windows.UI.Xaml.Media.Animation.Storyboard();
                _stripMarqueeSb.Children.Add(move);
                _stripMarqueeSb.Begin();
            }
        }

        private int ResolveStripLyricIndex()
        {
            if (currentLyrics == null || currentLyrics.Count == 0) return -1;
            int idx = MiniLyricIndex();
            if (idx < 0) return -1;
            if (idx >= currentLyrics.Count) idx = currentLyrics.Count - 1;
            while (idx >= 0 && currentLyrics[idx].Time >= TimeSpan.FromHours(1))
            {
                idx--;
            }
            return idx;
        }

        private void UpdateAppleMusicLyricStrip(TimeSpan effPos, bool force = false)
        {
            if (!_isAppleMusicStyle || AppleMusicLyricStripBorder == null) return;

            bool hasSynced = currentLyrics != null && currentLyrics.Count > 0
                          && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible;

            StripKind newKind;
            int newIdx;
            string rawLineText = "";
            LyricLine line = null;

            if (!hasSynced)
            {
                newKind = StripKind.None;
                newIdx = -99;
            }
            else
            {
                newIdx = ResolveStripLyricIndex();
                if (newIdx < 0 || currentLyrics[newIdx].IsInterlude)
                {
                    newKind = StripKind.Waiting;
                    newIdx = -2;
                }
                else
                {
                    newKind = StripKind.Sung;
                    line = currentLyrics[newIdx];
                    rawLineText = line.Text ?? "";
                }
            }

            bool isVisible = IsAppleMusicMainStripVisible();
            bool contentChanged = (newKind != _stripKind)
                               || (newKind == StripKind.Sung && (newIdx != _stripLastIndex || !string.Equals(_stripLastText, rawLineText, StringComparison.Ordinal)));

            if (!isVisible)
            {
                _stripWasVisibleOnScreen = false;
                StopAppleMusicLyricStripTransition();
                StopAppleMusicLyricStripMarquee();
                if (contentChanged || force)
                {
                    ApplyStripContentImmediate(newKind, newIdx, rawLineText, line, effPos);
                }
                UpdateLyricsRenderHook();
                return;
            }

            EnsureStripHostClip();
            bool canAnimate = _stripWasVisibleOnScreen;
            _stripWasVisibleOnScreen = true;

            if (!contentChanged)
            {
                if (force)
                {
                    if (_stripTransitionSb == null)
                    {
                        if (AppleMusicLyricStripActiveLayer != null) AppleMusicLyricStripActiveLayer.Opacity = 1.0;
                        if (AppleMusicLyricStripActiveY != null) AppleMusicLyricStripActiveY.Y = 0.0;
                    }
                    if (_stripKind == StripKind.Sung)
                    {
                        StartAppleMusicLyricStripMarqueeIfNeeded();
                    }
                }
                if (_stripKind == StripKind.Sung && _stripHasWords && _stripWordSpans.Count > 0)
                {
                    UpdateAppleMusicLyricStripSweep(effPos);
                }
                return;
            }

            // Capture outgoing visual snapshot before mutating active slot
            StripKind outKind = _stripKind;
            string outText = _stripRenderedText;
            bool outHadWords = _stripHasWords;
            double outStartOpacity = AppleMusicLyricStripActiveLayer != null ? AppleMusicLyricStripActiveLayer.Opacity : 1.0;
            double outStartY = AppleMusicLyricStripActiveY != null ? AppleMusicLyricStripActiveY.Y : 0.0;
            double outMarqueeX = AppleMusicLyricStripTranslate != null ? AppleMusicLyricStripTranslate.X : 0.0;
            Rect? outLitClipRect = (outHadWords && _stripLitClip != null) ? (Rect?)_stripLitClip.Rect : null;

            StopAppleMusicLyricStripMarquee();
            ApplyStripContentImmediate(newKind, newIdx, rawLineText, line, effPos);

            if (canAnimate && (outKind != StripKind.None || newKind != StripKind.None))
            {
                StartAppleMusicLyricStripTransition(
                    outKind, outText, outHadWords,
                    outStartOpacity, outStartY, outMarqueeX, outLitClipRect,
                    newKind != StripKind.None);
            }
            else
            {
                StopAppleMusicLyricStripTransition();
            }

            if (newKind == StripKind.Sung)
            {
                StartAppleMusicLyricStripMarqueeIfNeeded();
            }
            UpdateLyricsRenderHook();
        }

        private void ApplyStripContentImmediate(StripKind newKind, int newIdx, string rawLineText, LyricLine line, TimeSpan effPos)
        {
            _stripKind = newKind;
            _stripLastIndex = newIdx;
            _stripLastText = rawLineText;
            _stripWordSpans.Clear();
            _stripLastClipW = -1.0;

            if (newKind == StripKind.None)
            {
                _stripRenderedText = "";
                _stripHasWords = false;
                _stripMeasuredWidth = 0;
                if (AppleMusicWaitingDots != null) AppleMusicWaitingDots.Visibility = Visibility.Collapsed;
                if (AppleMusicLyricStripCanvas != null) AppleMusicLyricStripCanvas.Visibility = Visibility.Visible;
                if (AppleMusicLyricStripBaseText != null) AppleMusicLyricStripBaseText.Text = "";
                if (AppleMusicLyricStripLitText != null)
                {
                    AppleMusicLyricStripLitText.Text = "";
                    AppleMusicLyricStripLitText.Clip = null;
                    AppleMusicLyricStripLitText.Visibility = Visibility.Collapsed;
                }
                return;
            }

            if (newKind == StripKind.Waiting)
            {
                _stripRenderedText = "";
                _stripHasWords = false;
                _stripMeasuredWidth = 0;
                if (AppleMusicLyricStripBaseText != null) AppleMusicLyricStripBaseText.Text = "";
                if (AppleMusicLyricStripLitText != null)
                {
                    AppleMusicLyricStripLitText.Text = "";
                    AppleMusicLyricStripLitText.Clip = null;
                    AppleMusicLyricStripLitText.Visibility = Visibility.Collapsed;
                }
                if (AppleMusicLyricStripCanvas != null) AppleMusicLyricStripCanvas.Visibility = Visibility.Collapsed;
                if (AppleMusicWaitingDots != null) AppleMusicWaitingDots.Visibility = Visibility.Visible;
                return;
            }

            _stripHasWords = line != null && line.HasWords && line.Words != null && line.Words.Count > 0;
            if (AppleMusicWaitingDots != null) AppleMusicWaitingDots.Visibility = Visibility.Collapsed;
            if (AppleMusicLyricStripCanvas != null) AppleMusicLyricStripCanvas.Visibility = Visibility.Visible;

            if (_stripHasWords)
            {
                var sb = new System.Text.StringBuilder();
                double prevRightPx = 0.0;
                for (int i = 0; i < line.Words.Count; i++)
                {
                    var w = line.Words[i];
                    string wt = w.Text ?? "";
                    sb.Append(wt);

                    string wTrim = wt.Trim();
                    double leftPx = prevRightPx;
                    double rightPx = prevRightPx;
                    if (wTrim.Length > 0)
                    {
                        string prefixTrimmed = sb.ToString().TrimEnd();
                        rightPx = MeasureStripTextWidth(prefixTrimmed);
                        if (rightPx < prevRightPx) rightPx = prevRightPx;
                        double wordW = MeasureStripTextWidth(wTrim);
                        leftPx = rightPx - wordW;
                        if (leftPx < prevRightPx && i > 0)
                        {
                            // Preserve monotonic left across whitespace; allow tiny kerning adjustments only when seamless
                            if (wt.Length > 0 && wt[0] == ' ') leftPx = prevRightPx;
                        }
                        if (leftPx < 0.0) leftPx = 0.0;
                        if (leftPx > rightPx) leftPx = rightPx;
                        prevRightPx = rightPx;
                    }

                    TimeSpan ws = w.StartTime;
                    TimeSpan we;
                    if (w.EndTime > ws)
                    {
                        we = w.EndTime;
                    }
                    else if (i < line.Words.Count - 1)
                    {
                        we = line.Words[i + 1].StartTime;
                    }
                    else if (line.EndTime > ws && line.EndTime < TimeSpan.FromHours(1))
                    {
                        we = line.EndTime;
                    }
                    else
                    {
                        we = ws + TimeSpan.FromMilliseconds(Services.LyricsMotionMath.StripLastWordFallbackMs);
                    }
                    if (we <= ws) we = ws + TimeSpan.FromMilliseconds(150);

                    _stripWordSpans.Add(new StripWordSpan
                    {
                        Start = ws,
                        End = we,
                        LeftPx = leftPx,
                        RightPx = rightPx
                    });
                }

                string joinedText = sb.ToString();
                _stripRenderedText = joinedText;
                _stripMeasuredWidth = MeasureStripTextWidth(joinedText.TrimEnd());
                if (AppleMusicLyricStripBaseText != null)
                {
                    AppleMusicLyricStripBaseText.Foreground = _stripUnsungBrush;
                    AppleMusicLyricStripBaseText.Text = joinedText;
                    AppleMusicLyricStripBaseText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    if (AppleMusicLyricStripBaseText.DesiredSize.Width > _stripMeasuredWidth)
                        _stripMeasuredWidth = AppleMusicLyricStripBaseText.DesiredSize.Width;
                }
                if (AppleMusicLyricStripLitText != null)
                {
                    AppleMusicLyricStripLitText.Foreground = _stripBrightBrush;
                    AppleMusicLyricStripLitText.Text = joinedText;
                    AppleMusicLyricStripLitText.Visibility = Visibility.Visible;
                }
                UpdateAppleMusicLyricStripSweep(effPos);
            }
            else
            {
                _stripRenderedText = rawLineText;
                if (AppleMusicLyricStripBaseText != null)
                {
                    AppleMusicLyricStripBaseText.Foreground = _stripBrightBrush;
                    AppleMusicLyricStripBaseText.Text = rawLineText;
                    AppleMusicLyricStripBaseText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    _stripMeasuredWidth = AppleMusicLyricStripBaseText.DesiredSize.Width;
                }
                else
                {
                    _stripMeasuredWidth = 0;
                }
                if (AppleMusicLyricStripLitText != null)
                {
                    AppleMusicLyricStripLitText.Text = "";
                    AppleMusicLyricStripLitText.Clip = null;
                    AppleMusicLyricStripLitText.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void UpdateAppleMusicLyricStripSweep(TimeSpan effPos)
        {
            if (AppleMusicLyricStripLitText == null || AppleMusicLyricStripBaseText == null) return;
            double width = AppleMusicLyricStripBaseText.ActualWidth > 0 ? AppleMusicLyricStripBaseText.ActualWidth : _stripMeasuredWidth;
            if (width <= 0) return;

            int activeIdx = -1;
            for (int i = 0; i < _stripWordSpans.Count; i++)
            {
                if (_stripWordSpans[i].Start <= effPos) activeIdx = i;
                else break;
            }

            double rawPx;
            if (activeIdx < 0)
            {
                rawPx = 0.0;
            }
            else
            {
                var cur = _stripWordSpans[activeIdx];
                double durMs = (cur.End - cur.Start).TotalMilliseconds;
                double elapsedMs = (effPos - cur.Start).TotalMilliseconds;
                rawPx = Services.LyricsMotionMath.ComputeStripWordSweepPx(cur.LeftPx, cur.RightPx, elapsedMs, durMs);
            }

            double scale = (_stripMeasuredWidth > 0 && width > 0) ? (width / _stripMeasuredWidth) : 1.0;
            double clipW = Math.Min(width, Math.Max(0.0, rawPx * scale));
            if (_stripLitClip != null && Math.Abs(clipW - _stripLastClipW) < 0.2) return;
            _stripLastClipW = clipW;

            if (_stripLitClip == null)
            {
                _stripLitClip = new RectangleGeometry();
                AppleMusicLyricStripLitText.Clip = _stripLitClip;
            }
            _stripLitClip.Rect = new Rect(0, 0, clipW, 32);
        }

        // ── Apple Music Spring Scroll, Per-Row Stagger & 400 ms Focus Transitions (SimpMusic Parity) ──

        private sealed class StaggerRowState
        {
            public FrameworkElement Container;
            public TranslateTransform Transform;
        }

        private sealed class FocusLineTransition
        {
            public LyricLine Line;
            public double FromOp, ToOp;
            public double FromBlur, ToBlur;
        }

        private readonly List<StaggerRowState> _staggerRows = new List<StaggerRowState>(16);
        private readonly List<FocusLineTransition> _focusTransitions = new List<FocusLineTransition>(12);
        private bool _lyricsRenderHooked = false;
        private bool _hasEverUpdatedAppleFocus = false;
        private DateTime _focusAnimStartUtc = DateTime.MinValue;
        private DateTime _lastFocusStepUtc = DateTime.MinValue;

        private bool _staggerActive = false;
        private bool _inProgrammaticScrollTick = false;
        private Windows.UI.Xaml.Media.Animation.Storyboard _staggerStoryboard;
        private ScrollViewer _staggerScrollViewer;
        private ScrollViewer _staggerPanelOwner;
        private TranslateTransform _staggerPanelTransform;
        private double _staggerPanelBaseOffset = 0.0;
        private DateTime _staggerStartUtc = DateTime.MinValue;
        private const double StaggerMaxScrollDelta = 600.0;
        private static readonly double[] _springKeyTimesMs = new double[] { 0.0, 32.0, 68.0, 108.0, 152.0, 200.0, 255.0, 320.0, 395.0, 480.0, 575.0, 680.0 };

        private void UpdateLyricsRenderHook()
        {
            bool need = _focusTransitions.Count > 0 || IsStripFrameSweepActive();
            if (need && !_lyricsRenderHooked)
            {
                _lyricsRenderHooked = true;
                CompositionTarget.Rendering += OnLyricsFrameRendering;
            }
            else if (!need && _lyricsRenderHooked)
            {
                _lyricsRenderHooked = false;
                CompositionTarget.Rendering -= OnLyricsFrameRendering;
            }
        }

        private void StopLyricsFocusTransitions()
        {
            _focusTransitions.Clear();
            UpdateLyricsRenderHook();
        }

        private void StopAllLyricsMotion()
        {
            StopLyricsStagger();
            StopLyricsFocusTransitions();
        }

        private void EnqueueFocusTransition(LyricLine line, double toOp, double toBlur)
        {
            if (line == null) return;
            for (int i = _focusTransitions.Count - 1; i >= 0; i--)
            {
                if (object.ReferenceEquals(_focusTransitions[i].Line, line))
                {
                    _focusTransitions.RemoveAt(i);
                    break;
                }
            }

            if (Math.Abs(line.Opacity - toOp) <= 0.0005 &&
                Math.Abs(line.BlurOpacity - toBlur) <= 0.0005)
            {
                return;
            }

            _focusTransitions.Add(new FocusLineTransition
            {
                Line = line,
                FromOp = line.Opacity,
                ToOp = toOp,
                FromBlur = line.BlurOpacity,
                ToBlur = toBlur
            });
        }

        private void DetachStaggerContainer(FrameworkElement container, TranslateTransform tt)
        {
            for (int i = _staggerRows.Count - 1; i >= 0; i--)
            {
                var row = _staggerRows[i];
                if (object.ReferenceEquals(row.Container, container) ||
                    (tt != null && object.ReferenceEquals(row.Transform, tt)))
                {
                    _staggerRows.RemoveAt(i);
                }
            }
            if (container != null && container.RenderTransform is TranslateTransform)
            {
                container.RenderTransform = null;
            }
            else if (tt != null && tt.Y != 0)
            {
                try { tt.Y = 0; } catch { }
            }
        }

        private void StopLyricsStagger()
        {
            CommitAndStopLyricsStagger(commitPendingScroll: false);
        }

        private void CommitAndStopLyricsStagger(bool commitPendingScroll)
        {
            var sb = _staggerStoryboard;
            var panelTt = _staggerPanelTransform;
            var sv = _staggerScrollViewer;
            double curPanelY = 0.0;
            if (panelTt != null)
            {
                try { curPanelY = panelTt.Y; } catch { }
            }

            _staggerActive = false;
            _inProgrammaticScrollTick = false;
            _staggerStoryboard = null;
            _staggerScrollViewer = null;

            if (commitPendingScroll && sv != null && Math.Abs(curPanelY) > 0.25)
            {
                double commitOff = Math.Max(0.0, Math.Min(_staggerPanelBaseOffset - curPanelY, sv.ScrollableHeight));
                _inProgrammaticScrollTick = true;
                MarkProgrammaticLyricsScroll(false);
                try { sv.ChangeView(null, commitOff, null, true); } catch { }
                _inProgrammaticScrollTick = false;
            }

            if (sb != null)
            {
                try { sb.Stop(); } catch { }
            }
            if (panelTt != null)
            {
                try { panelTt.Y = 0; } catch { }
            }
            for (int i = 0; i < _staggerRows.Count; i++)
            {
                try
                {
                    if (_staggerRows[i].Transform != null) _staggerRows[i].Transform.Y = 0;
                }
                catch { }
            }
            _staggerRows.Clear();
        }

        private static ItemsPresenter FindItemsPresenter(DependencyObject root)
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var ip = child as ItemsPresenter;
                if (ip != null) return ip;
                var nested = FindItemsPresenter(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private TranslateTransform EnsureStaggerPanelTransform(ScrollViewer sv)
        {
            if (sv == null) return null;
            if (_staggerPanelTransform != null && _staggerPanelOwner != null && object.ReferenceEquals(_staggerPanelOwner, sv))
            {
                return _staggerPanelTransform;
            }
            var ip = (sv.Content as ItemsPresenter) ?? FindItemsPresenter(sv);
            if (ip == null) return null;
            var tt = ip.RenderTransform as TranslateTransform;
            if (tt == null)
            {
                tt = new TranslateTransform();
                ip.RenderTransform = tt;
            }
            _staggerPanelOwner = sv;
            _staggerPanelTransform = tt;
            return tt;
        }

        private double ComputeStaggerDelayMs(int oldIndex, int newIndex, int targetRow)
        {
            if (targetRow <= oldIndex) return 0.0;
            double delayMs = 0.0;
            double stepMs = Services.LyricsMotionMath.StaggerStepMs;
            for (int r = oldIndex; r < targetRow; r++)
            {
                if (currentLyrics != null && r >= 0 && r < currentLyrics.Count && currentLyrics[r].LineVisibility != Visibility.Visible)
                    continue;
                delayMs += stepMs;
                if (r >= newIndex) stepMs /= 1.05;
            }
            return delayMs;
        }

        private void ScrollLyricLineIntoView(ListViewBase listView, ScrollViewer scrollViewer, FrameworkElement activeContainer,
            int oldIndex, int newIndex, bool wasContainerRealized, bool isFullscreen)
        {
            if (listView == null || scrollViewer == null || activeContainer == null)
            {
                StopLyricsStagger();
                return;
            }

            if (!isFullscreen && _isAppleMusicStyle && wasContainerRealized && oldIndex >= 0)
            {
                var panelTt = EnsureStaggerPanelTransform(scrollViewer);
                if (panelTt != null)
                {
                    double curPanelY = 0.0;
                    double activeCurRowY = 0.0;
                    Dictionary<FrameworkElement, double> liveRowOffsets = null;
                    if (_staggerActive)
                    {
                        try { curPanelY = panelTt.Y; } catch { }
                        if (_staggerRows.Count > 0)
                        {
                            liveRowOffsets = new Dictionary<FrameworkElement, double>(_staggerRows.Count);
                            for (int i = 0; i < _staggerRows.Count; i++)
                            {
                                var r = _staggerRows[i];
                                if (r.Container != null && r.Transform != null)
                                {
                                    double y = 0.0;
                                    try { y = r.Transform.Y; } catch { }
                                    if (Math.Abs(y) > 0.25) liveRowOffsets[r.Container] = y;
                                    if (object.ReferenceEquals(r.Container, activeContainer)) activeCurRowY = y;
                                }
                            }
                        }
                    }

                    if (Math.Abs(curPanelY) >= 220.0)
                    {
                        CommitAndStopLyricsStagger(commitPendingScroll: true);
                        double flushedTarget = ComputeLyricScrollTargetOffset(scrollViewer, activeContainer, false);
                        MarkProgrammaticLyricsScroll(false);
                        scrollViewer.ChangeView(null, flushedTarget, null, false);
                        return;
                    }

                    double baseOff = _staggerActive ? _staggerPanelBaseOffset : scrollViewer.VerticalOffset;
                    double naturalTargetOff = baseOff;
                    try
                    {
                        var transform = activeContainer.TransformToVisual(scrollViewer);
                        var lyricPos = transform.TransformPoint(new Point(0, 0));
                        double naturalLyricY = lyricPos.Y - curPanelY - activeCurRowY;
                        double desiredTop = Math.Min(scrollViewer.ViewportHeight * 0.25, _lyricFontSize * 1.30 + 24.0);
                        naturalTargetOff = Math.Max(0.0, Math.Min(baseOff + naturalLyricY - desiredTop, scrollViewer.ScrollableHeight));
                    }
                    catch
                    {
                        CommitAndStopLyricsStagger(commitPendingScroll: true);
                        return;
                    }

                    double panelTargetY = baseOff - naturalTargetOff;
                    double stepDelta = curPanelY - panelTargetY;

                    if (Math.Abs(stepDelta) <= 1.0 && !_staggerActive)
                    {
                        if (newIndex != oldIndex + 1) StopLyricsStagger();
                        return;
                    }

                    if (Math.Abs(stepDelta) > StaggerMaxScrollDelta)
                    {
                        CommitAndStopLyricsStagger(commitPendingScroll: true);
                        double jumpTarget = ComputeLyricScrollTargetOffset(scrollViewer, activeContainer, false);
                        MarkProgrammaticLyricsScroll(false);
                        scrollViewer.ChangeView(null, jumpTarget, null, !wasContainerRealized);
                        return;
                    }

                    bool enableRowLag = newIndex > oldIndex && (newIndex - oldIndex) <= 2 && stepDelta > 1.0;
                    StartAppleMusicGpuPanelSpringAndStagger(
                        listView, scrollViewer, panelTt,
                        oldIndex, newIndex, baseOff,
                        curPanelY, panelTargetY, stepDelta,
                        liveRowOffsets, enableRowLag);
                    return;
                }
            }

            CommitAndStopLyricsStagger(commitPendingScroll: true);
            double targetOff = ComputeLyricScrollTargetOffset(scrollViewer, activeContainer, isFullscreen);
            double startOff = scrollViewer.VerticalOffset;
            if (Math.Abs(targetOff - startOff) <= 1.0) return;

            MarkProgrammaticLyricsScroll(isFullscreen);
            scrollViewer.ChangeView(null, targetOff, null, !wasContainerRealized);
        }

        private void StartAppleMusicGpuPanelSpringAndStagger(
            ListViewBase listView, ScrollViewer scrollViewer, TranslateTransform panelTt,
            int oldIndex, int newIndex, double baseOffset,
            double curPanelY, double panelTargetY, double stepDelta,
            Dictionary<FrameworkElement, double> liveRowOffsets, bool enableRowLag)
        {
            var prevSb = _staggerStoryboard;
            _staggerStoryboard = null;
            if (prevSb != null)
            {
                try { prevSb.Stop(); } catch { }
            }
            for (int i = 0; i < _staggerRows.Count; i++)
            {
                try
                {
                    if (_staggerRows[i].Transform != null) _staggerRows[i].Transform.Y = 0;
                }
                catch { }
            }
            _staggerRows.Clear();

            if (currentLyrics == null || newIndex >= currentLyrics.Count)
            {
                _staggerActive = false;
                try { panelTt.Y = 0; } catch { }
                return;
            }

            panelTt.Y = curPanelY;
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard();

            // 1. Panel spring animation (0 -> -scrollDelta) on GPU compositor, zero per-frame ChangeView
            var panelAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
            panelAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame
            {
                KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero),
                Value = curPanelY
            });
            double panelSpan = panelTargetY - curPanelY;
            for (int k = 1; k < _springKeyTimesMs.Length; k++)
            {
                double tMs = _springKeyTimesMs[k];
                double val = curPanelY + panelSpan * Services.LyricsMotionMath.SpringProgress(tMs);
                panelAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                {
                    KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(tMs)),
                    Value = val
                });
            }
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(panelAnim, panelTt);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(panelAnim, "Y");
            sb.Children.Add(panelAnim);

            // 2. Smoothly settle outgoing line back to 0 if an interrupted stagger left an in-flight Y offset
            if (liveRowOffsets != null && oldIndex >= 0 && oldIndex < currentLyrics.Count)
            {
                var oldContainer = listView.ContainerFromIndex(oldIndex) as FrameworkElement;
                double oldCurY;
                if (oldContainer != null && liveRowOffsets.TryGetValue(oldContainer, out oldCurY) && Math.Abs(oldCurY) > 0.25)
                {
                    var oldTt = oldContainer.RenderTransform as TranslateTransform;
                    if (oldTt == null)
                    {
                        oldTt = new TranslateTransform();
                        oldContainer.RenderTransform = oldTt;
                    }
                    oldTt.Y = oldCurY;
                    var settleAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
                    settleAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame
                    {
                        KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero),
                        Value = oldCurY
                    });
                    for (int s = 1; s <= 4; s++)
                    {
                        double tMs = s * 55.0;
                        double v = oldCurY * (1.0 - Services.LyricsMotionMath.EaseOutCubic(tMs / 220.0));
                        settleAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                        {
                            KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(tMs)),
                            Value = v
                        });
                    }
                    Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(settleAnim, oldTt);
                    Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(settleAnim, "Y");
                    sb.Children.Add(settleAnim);
                    _staggerRows.Add(new StaggerRowState { Container = oldContainer, Transform = oldTt });
                }
            }

            // 3. Per-row staggered spring lag (ComputeRowLagPx) on the exact same Storyboard clock
            if (enableRowLag)
            {
                int scanLimit = Math.Min(currentLyrics.Count - 1, newIndex + 12);
                for (int r = oldIndex + 1; r <= scanLimit; r++)
                {
                    if (currentLyrics[r].LineVisibility != Visibility.Visible) continue;

                    var container = listView.ContainerFromIndex(r) as FrameworkElement;
                    if (container == null) continue;

                    double delayMs = ComputeStaggerDelayMs(oldIndex, newIndex, r);
                    if (delayMs <= 0.5) continue;

                    var tt = container.RenderTransform as TranslateTransform;
                    if (tt == null)
                    {
                        tt = new TranslateTransform();
                        container.RenderTransform = tt;
                    }

                    double curRowY = 0.0;
                    if (liveRowOffsets != null) liveRowOffsets.TryGetValue(container, out curRowY);
                    tt.Y = curRowY;

                    var rowAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames();
                    rowAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame
                    {
                        KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero),
                        Value = curRowY
                    });

                    for (int k = 1; k < _springKeyTimesMs.Length; k++)
                    {
                        double tMs = _springKeyTimesMs[k];
                        double lag = Services.LyricsMotionMath.ComputeRowLagPx(stepDelta, tMs, delayMs);
                        if (Math.Abs(curRowY) > 0.25 && tMs < 220.0)
                        {
                            lag += curRowY * (1.0 - Services.LyricsMotionMath.EaseOutCubic(tMs / 220.0));
                        }
                        rowAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                        {
                            KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(tMs)),
                            Value = lag
                        });
                    }

                    double tailStart = Services.LyricsMotionMath.SpringSettleMs;
                    double[] tailFracs = new double[] { 0.35, 0.70, 1.0 };
                    for (int f = 0; f < tailFracs.Length; f++)
                    {
                        double tMs = tailStart + delayMs * tailFracs[f];
                        double lag = (f == tailFracs.Length - 1) ? 0.0 : Services.LyricsMotionMath.ComputeRowLagPx(stepDelta, tMs, delayMs);
                        rowAnim.KeyFrames.Add(new Windows.UI.Xaml.Media.Animation.LinearDoubleKeyFrame
                        {
                            KeyTime = Windows.UI.Xaml.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(tMs)),
                            Value = lag
                        });
                    }

                    Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(rowAnim, tt);
                    Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(rowAnim, "Y");
                    sb.Children.Add(rowAnim);
                    _staggerRows.Add(new StaggerRowState { Container = container, Transform = tt });
                }
            }

            sb.Completed += (s, e) =>
            {
                if (!object.ReferenceEquals(_staggerStoryboard, sb)) return;
                CommitAndStopLyricsStagger(commitPendingScroll: true);
            };

            _staggerStoryboard = sb;
            _staggerScrollViewer = scrollViewer;
            _staggerPanelBaseOffset = baseOffset;
            _staggerActive = true;
            _staggerStartUtc = DateTime.UtcNow;
            UpdateLyricsRenderHook();
            sb.Begin();
        }

        private void OnLyricsFrameRendering(object sender, object e)
        {
            var nowUtc = DateTime.UtcNow;

            // 1. 400 ms smooth focus fade (opacity + dispersion blur), coalesced at ~30fps to cut INPC churn
            if (_focusTransitions.Count > 0)
            {
                double focusElapsed = Math.Max(0.0, (nowUtc - _focusAnimStartUtc).TotalMilliseconds);
                double t = focusElapsed / Services.LyricsMotionMath.FocusTransitionMs;
                if (t >= 1.0)
                {
                    for (int i = 0; i < _focusTransitions.Count; i++)
                    {
                        var tr = _focusTransitions[i];
                        tr.Line.Opacity = tr.ToOp;
                        tr.Line.BlurOpacity = tr.ToBlur;
                    }
                    _focusTransitions.Clear();
                    _lastFocusStepUtc = nowUtc;
                }
                else if (_lastFocusStepUtc == DateTime.MinValue || (nowUtc - _lastFocusStepUtc).TotalMilliseconds >= 30.0)
                {
                    _lastFocusStepUtc = nowUtc;
                    double eased = Services.LyricsMotionMath.EaseOutCubic(t);
                    for (int i = 0; i < _focusTransitions.Count; i++)
                    {
                        var tr = _focusTransitions[i];
                        tr.Line.Opacity = Services.LyricsMotionMath.Lerp(tr.FromOp, tr.ToOp, eased);
                        tr.Line.BlurOpacity = Services.LyricsMotionMath.Lerp(tr.FromBlur, tr.ToBlur, eased);
                    }
                }
            }

            // 2. 60fps Apple Music Lyric Strip word-sweep on non-low-memory devices
            if (IsStripFrameSweepActive())
            {
                TimeSpan stripPos;
                if (TryGetStripClockPosition(out stripPos))
                {
                    UpdateAppleMusicLyricStripSweep(ApplyLyricsOffset(stripPos));
                }
            }

            UpdateLyricsRenderHook();
        }

        // ── Apple Music Lyrics Positioning & Auto-Hide Controls ──

        private const int LyricsControlsAutoHideMs = 5500;
        private readonly Services.MotionGroup _lyricsControlsMotion = new Services.MotionGroup();
        private DispatcherTimer _lyricsAutoHideTimer;
        private bool _lyricsControlsAutoHidden = false;
        private bool _lyricsTouchHooksAttached = false;
        private ScrollViewer _hookedLyricsScrollViewer;
        private DateTime _lastAutoLyricsScrollUtc = DateTime.MinValue;
        private DateTime _lastLyricsPointerTouchUtc = DateTime.MinValue;
        private DateTime _lastLyricLineClickUtc = DateTime.MinValue;

        private void MarkProgrammaticLyricsScroll(bool isFullscreen)
        {
            if (!isFullscreen) _lastAutoLyricsScrollUtc = DateTime.UtcNow;
        }

        private double ComputeLyricScrollTargetOffset(ScrollViewer scrollViewer, FrameworkElement activeContainer, bool isFullscreen)
        {
            double targetOff = scrollViewer.VerticalOffset;
            try
            {
                var transform = activeContainer.TransformToVisual(scrollViewer);
                var lyricPos = transform.TransformPoint(new Point(0, 0));
                if (!isFullscreen && _isAppleMusicStyle)
                {
                    // Anchor active line near the top while leaving ~1 physical row of the previous line visible
                    double desiredTop = Math.Min(scrollViewer.ViewportHeight * 0.25, _lyricFontSize * 1.30 + 24.0);
                    targetOff = scrollViewer.VerticalOffset + lyricPos.Y - desiredTop;
                }
                else
                {
                    targetOff = scrollViewer.VerticalOffset + lyricPos.Y
                              - (scrollViewer.ViewportHeight / 2.0)
                              + (activeContainer.ActualHeight / 2.0);
                }
            }
            catch { }
            return Math.Max(0, Math.Min(targetOff, scrollViewer.ScrollableHeight));
        }

        private bool UpdateAppleMusicLyricsPadding()
        {
            if (LyricsListView == null) return false;
            double bottomPad = 70.0;
            if (_isAppleMusicStyle)
            {
                double h = LyricsListView.ActualHeight;
                if (h <= 0) h = 480.0;
                bottomPad = Math.Max(70.0, Math.Round(h * 0.72));
            }
            var cur = LyricsListView.Padding;
            if (Math.Abs(cur.Bottom - bottomPad) > 2.0 || Math.Abs(cur.Top - 10.0) > 1.0)
            {
                LyricsListView.Padding = new Thickness(0, 10, 0, bottomPad);
                return true;
            }
            return false;
        }

        private void LyricsListView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            MarkProgrammaticLyricsScroll(false);
            EnsureLyricsInteractionHooks();
            bool padChanged = UpdateAppleMusicLyricsPadding();
            if (padChanged && _isAppleMusicStyle &&
                NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 1 &&
                currentLyrics != null && currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
            {
                var sv = _cachedLyricsScrollViewer ?? GetScrollViewer(LyricsListView);
                if (sv != null)
                {
                    _cachedLyricsScrollViewer = sv;
                    LyricsListView.UpdateLayout();
                    var activeContainer = LyricsListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                    if (activeContainer != null)
                    {
                        double targetOff = ComputeLyricScrollTargetOffset(sv, activeContainer, false);
                        if (Math.Abs(targetOff - sv.VerticalOffset) > 4.0)
                        {
                            MarkProgrammaticLyricsScroll(false);
                            sv.ChangeView(null, targetOff, null, true);
                        }
                    }
                }
            }
        }

        private bool IsAppleMusicLyricsPageActive()
        {
            return _isAppleMusicStyle
                && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible
                && NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 1
                && (FullscreenLyricsView == null || FullscreenLyricsView.Visibility != Visibility.Visible)
                && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible
                && currentLyrics != null && currentLyrics.Count > 0;
        }

        private void EnsureLyricsInteractionHooks()
        {
            if (!_lyricsTouchHooksAttached)
            {
                _lyricsTouchHooksAttached = true;
                var ctrlHandler = new Windows.UI.Xaml.Input.PointerEventHandler(LyricsControls_PointerPressed);
                if (AppleMusicBottomCluster != null)
                    AppleMusicBottomCluster.AddHandler(UIElement.PointerPressedEvent, ctrlHandler, true);
                if (LyricsFloatingButtonsPanel != null)
                    LyricsFloatingButtonsPanel.AddHandler(UIElement.PointerPressedEvent, ctrlHandler, true);
                if (AppleMusicLyricsHeader != null)
                    AppleMusicLyricsHeader.AddHandler(UIElement.PointerPressedEvent, ctrlHandler, true);
                if (LyricsListView != null)
                    LyricsListView.AddHandler(UIElement.PointerPressedEvent, new Windows.UI.Xaml.Input.PointerEventHandler(LyricsListView_PointerPressedWake), true);
            }

            if (LyricsListView != null)
            {
                var sv = _cachedLyricsScrollViewer ?? GetScrollViewer(LyricsListView);
                if (sv != null && !object.ReferenceEquals(sv, _hookedLyricsScrollViewer))
                {
                    if (_hookedLyricsScrollViewer != null)
                        _hookedLyricsScrollViewer.ViewChanged -= LyricsScrollViewer_ViewChanged;
                    _hookedLyricsScrollViewer = sv;
                    sv.ViewChanged += LyricsScrollViewer_ViewChanged;
                }
            }
        }

        private void EnsureLyricsAutoHideTimer()
        {
            if (_lyricsAutoHideTimer == null)
            {
                _lyricsAutoHideTimer = new DispatcherTimer();
                _lyricsAutoHideTimer.Interval = TimeSpan.FromMilliseconds(LyricsControlsAutoHideMs);
                _lyricsAutoHideTimer.Tick += LyricsAutoHideTimer_Tick;
            }
        }

        private void StopLyricsAutoHideTimer()
        {
            if (_lyricsAutoHideTimer != null && _lyricsAutoHideTimer.IsEnabled)
                _lyricsAutoHideTimer.Stop();
        }

        private void ResetLyricsAutoHideTimer()
        {
            if (!IsAppleMusicLyricsPageActive())
            {
                StopLyricsAutoHideTimer();
                return;
            }
            EnsureLyricsAutoHideTimer();
            _lyricsAutoHideTimer.Stop();
            _lyricsAutoHideTimer.Start();
        }

        private void UpdateLyricsAutoHideForCurrentTab()
        {
            EnsureLyricsInteractionHooks();
            if (IsAppleMusicLyricsPageActive())
            {
                ShowLyricsControls(animate: false);
                ResetLyricsAutoHideTimer();
            }
            else
            {
                ResetLyricsAutoHideToVisible(stopTimer: true);
            }
        }

        private void ResetLyricsAutoHideToVisible(bool stopTimer)
        {
            if (stopTimer) StopLyricsAutoHideTimer();
            _lyricsControlsAutoHidden = false;
            _lyricsControlsMotion.Cancel();

            if (AppleMusicBottomCluster != null)
            {
                AppleMusicBottomCluster.Visibility = _isAppleMusicStyle ? Visibility.Visible : Visibility.Collapsed;
                AppleMusicBottomCluster.Opacity = 1.0;
            }
            if (AppleMusicBottomClusterTranslate != null)
                AppleMusicBottomClusterTranslate.Y = 0;

            if (LyricsFloatingButtonsPanel != null)
            {
                LyricsFloatingButtonsPanel.Visibility = Visibility.Visible;
                LyricsFloatingButtonsPanel.Opacity = 1.0;
            }
        }

        private void ShowLyricsControls(bool animate)
        {
            if (!_lyricsControlsAutoHidden && !_lyricsControlsMotion.IsRunning &&
                AppleMusicBottomCluster != null && AppleMusicBottomCluster.Visibility == Visibility.Visible &&
                LyricsFloatingButtonsPanel != null && LyricsFloatingButtonsPanel.Visibility == Visibility.Visible)
            {
                return;
            }

            _lyricsControlsAutoHidden = false;
            if (!animate)
            {
                ResetLyricsAutoHideToVisible(stopTimer: false);
                return;
            }

            if (AppleMusicBottomCluster != null)
            {
                if (AppleMusicBottomCluster.Visibility != Visibility.Visible)
                {
                    MarkProgrammaticLyricsScroll(false);
                    AppleMusicBottomCluster.Opacity = 0;
                    if (AppleMusicBottomClusterTranslate != null) AppleMusicBottomClusterTranslate.Y = 24;
                    AppleMusicBottomCluster.Visibility = Visibility.Visible;
                }
            }
            if (LyricsFloatingButtonsPanel != null && LyricsFloatingButtonsPanel.Visibility != Visibility.Visible)
            {
                LyricsFloatingButtonsPanel.Opacity = 0;
                LyricsFloatingButtonsPanel.Visibility = Visibility.Visible;
            }

            var props = new List<Services.MotionProp>(3);
            if (AppleMusicBottomCluster != null)
                props.Add(Services.MotionHelper.To(AppleMusicBottomCluster, "Opacity", 1.0));
            if (AppleMusicBottomClusterTranslate != null)
                props.Add(Services.MotionHelper.To(AppleMusicBottomClusterTranslate, "Y", 0.0));
            if (LyricsFloatingButtonsPanel != null)
                props.Add(Services.MotionHelper.To(LyricsFloatingButtonsPanel, "Opacity", 1.0));

            if (props.Count > 0)
            {
                _lyricsControlsMotion.Animate(200, Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut, null, props.ToArray());
            }
        }

        private void HideLyricsControls()
        {
            if (!IsAppleMusicLyricsPageActive())
            {
                ResetLyricsAutoHideToVisible(stopTimer: true);
                return;
            }
            if (_lyricsControlsAutoHidden) return;

            _lyricsControlsAutoHidden = true;
            var props = new List<Services.MotionProp>(3);
            if (AppleMusicBottomCluster != null)
                props.Add(Services.MotionHelper.To(AppleMusicBottomCluster, "Opacity", 0.0));
            if (AppleMusicBottomClusterTranslate != null)
                props.Add(Services.MotionHelper.To(AppleMusicBottomClusterTranslate, "Y", 24.0));
            if (LyricsFloatingButtonsPanel != null)
                props.Add(Services.MotionHelper.To(LyricsFloatingButtonsPanel, "Opacity", 0.0));

            if (props.Count == 0) return;

            _lyricsControlsMotion.Animate(240, Windows.UI.Xaml.Media.Animation.EasingMode.EaseIn, () =>
            {
                if (!_lyricsControlsAutoHidden || !IsAppleMusicLyricsPageActive()) return;
                MarkProgrammaticLyricsScroll(false);

                // Ensure collapsing focused controls does not eject focus to underlying SearchBox and pop up the SIP keyboard
                if (SearchBox != null) SearchBox.IsTabStop = false;
                try
                {
                    var focused = Windows.UI.Xaml.Input.FocusManager.GetFocusedElement() as DependencyObject;
                    if (focused != null && (IsDescendantOf(focused, AppleMusicBottomCluster) || IsDescendantOf(focused, LyricsFloatingButtonsPanel)))
                    {
                        if (LyricsListView != null && LyricsListView.Visibility == Visibility.Visible)
                        {
                            LyricsListView.Focus(FocusState.Programmatic);
                        }
                    }
                }
                catch { }

                if (AppleMusicBottomCluster != null) AppleMusicBottomCluster.Visibility = Visibility.Collapsed;
                if (LyricsFloatingButtonsPanel != null) LyricsFloatingButtonsPanel.Visibility = Visibility.Collapsed;
            }, props.ToArray());
        }

        private void LyricsAutoHideTimer_Tick(object sender, object e)
        {
            StopLyricsAutoHideTimer();
            if (_isSliderManipulating || !IsAppleMusicLyricsPageActive())
            {
                if (_isSliderManipulating && IsAppleMusicLyricsPageActive()) ResetLyricsAutoHideTimer();
                return;
            }
            HideLyricsControls();
        }

        private void NotifyLyricsControlsInteraction()
        {
            if (!IsAppleMusicLyricsPageActive()) return;
            ShowLyricsControls(animate: true);
            ResetLyricsAutoHideTimer();
        }

        private void LyricsControls_PointerPressed(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!IsAppleMusicLyricsPageActive()) return;
            if (_lyricsControlsAutoHidden) ShowLyricsControls(animate: true);
            ResetLyricsAutoHideTimer();
        }

        private void LyricsListView_PointerPressedWake(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            _lastLyricsPointerTouchUtc = DateTime.UtcNow;
            if (_staggerActive)
            {
                CommitAndStopLyricsStagger(commitPendingScroll: true);
            }
            if (IsAppleMusicLyricsPageActive() && !_lyricsControlsAutoHidden)
            {
                ResetLyricsAutoHideTimer();
            }
        }

        private void LyricsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_inProgrammaticScrollTick) return;
            if (!IsAppleMusicLyricsPageActive()) return;
            bool recentProgrammatic = (DateTime.UtcNow - _lastAutoLyricsScrollUtc).TotalMilliseconds < 700;
            bool userTouched = _staggerActive
                ? (_lastLyricsPointerTouchUtc > _staggerStartUtc)
                : ((DateTime.UtcNow - _lastLyricsPointerTouchUtc).TotalMilliseconds < 1200);
            if (recentProgrammatic && !userTouched) return;

            CommitAndStopLyricsStagger(commitPendingScroll: true);
            NotifyLyricsControlsInteraction();
        }

        private void LyricsPageGrid_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (!IsAppleMusicLyricsPageActive()) return;
            if ((DateTime.UtcNow - _lastLyricLineClickUtc).TotalMilliseconds < 250) return;

            // Ignore taps directly inside a clickable lyric item row (let ItemClick seek cleanly)
            var src = e.OriginalSource as DependencyObject;
            for (int depth = 0; src != null && depth < 32; depth++)
            {
                if (object.ReferenceEquals(src, LyricsFloatingButtonsPanel)) return;
                var lvi = src as ListViewItem;
                if (lvi != null)
                {
                    var line = lvi.DataContext as LyricLine;
                    if (line != null && line.Time < TimeSpan.FromHours(1)) return;
                    break;
                }
                if (object.ReferenceEquals(src, AppleMusicLyricsPageGrid)) break;
                src = VisualTreeHelper.GetParent(src);
            }

            if (_lyricsControlsAutoHidden)
            {
                ShowLyricsControls(animate: true);
                ResetLyricsAutoHideTimer();
            }
            else
            {
                StopLyricsAutoHideTimer();
                HideLyricsControls();
            }
        }

    }
}





