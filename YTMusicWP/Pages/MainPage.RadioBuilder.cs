using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI.Xaml;
using YTMusicWP.Controls;
using YTMusicWP.Services;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        private int _radioBuilderSeq;

        public void OpenRadioBuilderView()
        {
            if (RadioBuilderPanel == null) return;
            CloseTabOverlays();
            MotionHelper.ShowPage(RadioBuilderPanel);
            LoadRadioBuilderAsync();
        }

        public void CloseRadioBuilderView()
        {
            _radioBuilderSeq++;
            if (RadioBuilderPanel == null) return;
            MotionHelper.HidePage(RadioBuilderPanel, () => RadioBuilderPanel.Clear());
        }

        private void HandleRadioBuilderBack()
        {
            if (RadioBuilderPanel == null) return;
            if (RadioBuilderPanel.IsTuningStep)
            {
                RadioBuilderPanel.ShowSeedsStep();
                return;
            }
            CloseRadioBuilderView();
        }

        private async void LoadRadioBuilderAsync()
        {
            int seq = ++_radioBuilderSeq;
            RadioBuilderPanel.ShowLoading();
            try
            {
                List<RadioSeed> localSongs = await CollectLocalRadioSongSeedsAsync();
                if (seq != _radioBuilderSeq || RadioBuilderPanel.Visibility != Visibility.Visible) return;

                RadioBuilderPageData page = await InnerTubeClient.GetRadioBuilderAsync(localSongs, 5);
                if (seq != _radioBuilderSeq || RadioBuilderPanel.Visibility != Visibility.Visible) return;

                if (page == null || page.Seeds == null || page.Seeds.Count == 0)
                {
                    RadioBuilderPanel.ShowError();
                    return;
                }

                RadioBuilderPanel.LoadPage(page);
            }
            catch
            {
                if (seq == _radioBuilderSeq && RadioBuilderPanel != null && RadioBuilderPanel.Visibility == Visibility.Visible)
                {
                    RadioBuilderPanel.ShowError();
                }
            }
        }

        private async Task<List<RadioSeed>> CollectLocalRadioSongSeedsAsync()
        {
            var result = new List<RadioSeed>();
            var seenTokens = new HashSet<string>(StringComparer.Ordinal);
            var thumbsByVideoId = new Dictionary<string, string>(StringComparer.Ordinal);

            if (historyTracks != null)
            {
                for (int i = 0; i < historyTracks.Count; i++)
                {
                    var t = historyTracks[i];
                    if (t == null || string.IsNullOrEmpty(t.VideoId) || string.IsNullOrEmpty(t.ThumbnailUrl)) continue;
                    if (!thumbsByVideoId.ContainsKey(t.VideoId))
                    {
                        thumbsByVideoId[t.VideoId] = t.ThumbnailUrl;
                    }
                }
            }

            List<StatsEntry> topSongs = await LoadTopPlayedSongsAsync();
            if (topSongs != null)
            {
                for (int i = 0; i < topSongs.Count && result.Count < 24; i++)
                {
                    var entry = topSongs[i];
                    if (entry == null) continue;
                    string token = RadioBuilderRules.FormatSongSeedToken(entry.VideoId);
                    if (string.IsNullOrEmpty(token) || !seenTokens.Add(token)) continue;

                    string thumb;
                    if (!thumbsByVideoId.TryGetValue(entry.VideoId, out thumb) || string.IsNullOrEmpty(thumb))
                    {
                        thumb = "https://i.ytimg.com/vi/" + entry.VideoId + "/mqdefault.jpg";
                    }

                    result.Add(new RadioSeed
                    {
                        Kind = RadioSeedKind.Song,
                        Title = entry.Title ?? string.Empty,
                        Subtitle = entry.Artist ?? string.Empty,
                        ThumbnailUrl = thumb,
                        Token = token
                    });
                }
            }

            if (historyTracks != null)
            {
                for (int i = 0; i < historyTracks.Count && result.Count < 24; i++)
                {
                    var t = historyTracks[i];
                    if (t == null) continue;
                    string token = RadioBuilderRules.FormatSongSeedToken(t.VideoId);
                    if (string.IsNullOrEmpty(token) || !seenTokens.Add(token)) continue;

                    string thumb = !string.IsNullOrEmpty(t.ThumbnailUrl)
                        ? t.ThumbnailUrl
                        : "https://i.ytimg.com/vi/" + t.VideoId + "/mqdefault.jpg";

                    result.Add(new RadioSeed
                    {
                        Kind = RadioSeedKind.Song,
                        Title = t.Title ?? string.Empty,
                        Subtitle = t.ChannelName ?? string.Empty,
                        ThumbnailUrl = thumb,
                        Token = token
                    });
                }
            }

            return result;
        }

        private static async Task<List<StatsEntry>> LoadTopPlayedSongsAsync()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(ListeningStatsCalculator.LogFileName);
                    IList<string> lines = await FileIO.ReadLinesAsync(file);
                    return await Task.Run(() =>
                    {
                        List<PlayRecord> plays = ListeningStatsCalculator.Parse(lines);
                        ListeningSummary summary = ListeningStatsCalculator.Summarize(plays, DateTime.MinValue, DateTime.MaxValue, 32);
                        return summary.TopSongs;
                    });
                }
                catch (System.IO.FileNotFoundException)
                {
                    return null;
                }
                catch
                {
                    if (attempt == 0) await Task.Delay(150);
                }
            }
            return null;
        }

        private void RadioBuilder_BackRequested(object sender, EventArgs e)
        {
            CloseRadioBuilderView();
        }

        private void RadioBuilder_RetryRequested(object sender, EventArgs e)
        {
            LoadRadioBuilderAsync();
        }

        private void RadioBuilder_RadioDoneRequested(object sender, RadioCreatedEventArgs e)
        {
            if (e == null || string.IsNullOrEmpty(e.RadioPlaylistId)) return;
            _radioBuilderSeq++;
            if (RadioBuilderPanel != null)
            {
                MotionHelper.HideNow(RadioBuilderPanel);
                RadioBuilderPanel.Clear();
            }
            OpenYouTubePlaylist(e.RadioPlaylistId, e.Title, e.CoverUrl);
        }
    }
}
