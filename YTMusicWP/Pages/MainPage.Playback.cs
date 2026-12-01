using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Graphics.Imaging;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        private static int FindTrackIndex(IEnumerable<YouTubeTrack> list, YouTubeTrack track)
        {
            if (list == null || track == null) return -1;
            int index = 0;
            // First pass: reference equality
            foreach (var item in list)
            {
                if (object.ReferenceEquals(item, track)) return index;
                index++;
            }
            // Second pass: VideoId equality
            if (!string.IsNullOrEmpty(track.VideoId))
            {
                index = 0;
                foreach (var item in list)
                {
                    if (item != null && item.VideoId == track.VideoId)
                        return index;
                    index++;
                }
            }
            return -1;
        }

        private static bool ContainsTrack(IEnumerable<YouTubeTrack> list, YouTubeTrack track)
        {
            return FindTrackIndex(list, track) >= 0;
        }

        private int _playTrackSequence = 0;

        // [FIX #2] Chỉnh khung cover Now Playing (Spotify style) theo ĐÚNG tỉ lệ ảnh thật khi ảnh load xong,
        // để ảnh bìa vuông 1:1 không bị khung landscape (UniformToFill) cắt trên/dưới — và video 16:9 cũng không bị cắt rìa.
        // Fit tỉ lệ thật vào khung tối đa 360x300; vì khung khớp tỉ lệ ảnh nên UniformToFill không cắt, không viền đen.
        private void SizeNowPlayingCover(Windows.UI.Xaml.Media.Imaging.BitmapImage bmp)
        {
            try
            {
                if (bmp == null) return;
                int pw = bmp.PixelWidth, ph = bmp.PixelHeight;
                if (pw <= 0 || ph <= 0) return;
                double aspect = (double)pw / ph;
                const double maxW = 360.0, maxH = 300.0;
                double boxW = maxW, boxH = maxW / aspect;
                if (boxH > maxH) { boxH = maxH; boxW = maxH * aspect; }
                if (BigCoverRectangle != null) { BigCoverRectangle.Width = boxW; BigCoverRectangle.Height = boxH; }
                if (BigCoverShadow != null) { BigCoverShadow.Width = Math.Max(0, boxW - 10); BigCoverShadow.Height = Math.Max(0, boxH - 10); }
                if (MiniCoverRectangle != null) MiniCoverRectangle.Width = (aspect > 1.3) ? 82 : 46;
                SyncArtworkVideoToCover();
            }
            catch { }
        }

        // [FIX #4] Artwork Apple Music trước đây cao cứng 480: trên WVGA (399x666 epx) vùng phía trên hàng điều khiển
        // chỉ ~358px nên khung bị layout-clip mất đúng phần đáy chứa fade (mất blend), còn ảnh rộng 479 trong khung 399
        // bị xén 2 bên. Giờ khung = bề ngang màn, cao = min(bề ngang, vùng Row0+Row1) → fade luôn nằm trong vùng thấy được.
        private void NowPlayingContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            LayoutAppleMusicArtwork();
        }

        private void LayoutAppleMusicArtwork()
        {
            try
            {
                if (AppleMusicArtworkGrid == null || AppleMusicArtwork == null) return;
                var parent = AppleMusicArtworkGrid.Parent as Grid;
                if (parent == null || parent.RowDefinitions.Count < 2) return;
                double w = parent.ActualWidth;
                double slot = parent.RowDefinitions[0].ActualHeight + parent.RowDefinitions[1].ActualHeight;
                if (w <= 0 || slot <= 0) return;

                double h = Math.Floor(Math.Min(w, slot));
                AppleMusicArtwork.Height = h;
                if (double.IsNaN(AppleMusicArtwork.Width) || Math.Abs(AppleMusicArtwork.Width - w) > 1) AppleMusicArtwork.Width = w;

                // Preserve 3:4 portrait animated artwork container height while still cover stays square
                bool portraitVideoActive = _artworkVideo != null && _artworkVideo.Parent == AppleMusicArtworkGrid &&
                    _artworkVideo.NaturalVideoHeight > _artworkVideo.NaturalVideoWidth && _artworkVideo.NaturalVideoWidth > 0;
                if (portraitVideoActive)
                {
                    double totalH = parent.ActualHeight > 0 ? parent.ActualHeight : slot;
                    double maxTallH = Math.Floor(totalH * 0.75);
                    double idealTallH = Math.Floor(w * ((double)_artworkVideo.NaturalVideoHeight / _artworkVideo.NaturalVideoWidth));
                    if (maxTallH > 0) idealTallH = Math.Min(idealTallH, maxTallH);
                    double tallH = Math.Max(h, idealTallH);
                    Grid.SetRowSpan(AppleMusicArtworkGrid, 3);
                    if (double.IsNaN(AppleMusicArtworkGrid.Height) || Math.Abs(AppleMusicArtworkGrid.Height - tallH) > 1)
                    {
                        AppleMusicArtworkGrid.Height = tallH;
                        SizeArtworkVideo();
                    }
                    var clipT = AppleMusicArtworkGrid.Clip;
                    if (clipT == null || Math.Abs(clipT.Rect.Width - w) > 0.5 || Math.Abs(clipT.Rect.Height - tallH) > 0.5)
                        AppleMusicArtworkGrid.Clip = new Windows.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, w, tallH) };
                    return;
                }

                if (Grid.GetRowSpan(AppleMusicArtworkGrid) != 2) Grid.SetRowSpan(AppleMusicArtworkGrid, 2);
                if (double.IsNaN(AppleMusicArtworkGrid.Height) || Math.Abs(AppleMusicArtworkGrid.Height - h) > 1)
                {
                    AppleMusicArtworkGrid.Height = h;
                    SyncArtworkVideoToCover();
                }
                // Runs every second from the position timer: only replace the clip when the size really changed
                var clip = AppleMusicArtworkGrid.Clip;
                if (clip == null || Math.Abs(clip.Rect.Width - w) > 0.5 || Math.Abs(clip.Rect.Height - h) > 0.5)
                    AppleMusicArtworkGrid.Clip = new Windows.UI.Xaml.Media.RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, w, h) };
            }
            catch { }
        }

        // Pixel size and fade height of the faded still artwork (Apple Music style); the animated artwork's fade follows them
        private static int AppleMusicFadeSize { get { return Services.MemoryHelper.IsLowMemoryDevice ? 360 : 480; } }
        private static int AppleMusicFadeHeight { get { return Services.MemoryHelper.IsLowMemoryDevice ? 135 : 180; } }

        private int GetArtworkFadeEndY(int targetFadeSize)
        {
            try
            {
                double w = 0;
                double slot = 0;
                if (AppleMusicArtworkGrid != null)
                {
                    var parent = AppleMusicArtworkGrid.Parent as Grid;
                    if (parent != null && parent.RowDefinitions.Count >= 2)
                    {
                        w = parent.ActualWidth;
                        slot = parent.RowDefinitions[0].ActualHeight + parent.RowDefinitions[1].ActualHeight;
                    }
                }
                if (w <= 0 || slot <= 0)
                {
                    try
                    {
                        var bounds = Windows.UI.Xaml.Window.Current.Bounds;
                        if (bounds.Width > 0 && bounds.Height > 0)
                        {
                            w = bounds.Width;
                            slot = Math.Max(0, bounds.Height - 306);
                        }
                    }
                    catch { }
                }
                if (w > 0 && slot > 0 && slot < w)
                {
                    // On screens where available vertical slot is shorter than screen width (e.g. WVGA 360 < 399):
                    // The 1:1 image scales to width w, so the visible portion in the slot is (slot / w) of the height.
                    // End the fade 8px before the visible cutoff line so opacity is guaranteed 0 at the boundary.
                    int visibleLimit = (int)Math.Floor(targetFadeSize * (slot / w)) - 8;
                    return Math.Max(targetFadeSize / 2, visibleLimit);
                }
            }
            catch { }
            if (Services.MemoryHelper.IsLowMemoryDevice)
            {
                return (int)(targetFadeSize * 0.88) - 8;
            }
            return targetFadeSize;
        }


        private async void PlayTrack(YouTubeTrack track, IEnumerable<YouTubeTrack> customQueue = null, double startPosition = 0)
        {
            try
            {
                if (track == null || string.IsNullOrEmpty(track.VideoId)) return;
                if (track.VideoId.StartsWith("CHANNEL:"))
                {
                    OpenArtistProfile(track.VideoId.Substring(8), track.Title ?? track.ChannelName, true);
                    return;
                }
                if (track.VideoId == "LIKED_MUSIC")
                {
                    OpenLikedSongsView();
                    return;
                }
                if (track.VideoId == "LM" || track.VideoId == "VLLM")
                {
                    OpenYouTubePlaylist("LM", track.Title ?? "Liked Music", track.ThumbnailUrl);
                    return;
                }
                if (track.VideoId.StartsWith("PLAYLIST:"))
                {
                    OpenYouTubePlaylist(track.VideoId.Substring(9), track.Title, track.ThumbnailUrl);
                    return;
                }
                if (track.VideoId.StartsWith("ALBUM:"))
                {
                    OpenYouTubePlaylist(track.VideoId.Substring(6), track.Title, track.ThumbnailUrl);
                    return;
                }

                // Offline: keep the current song playing instead of pausing it for a song that cannot load
                if (!track.VideoId.StartsWith("LOCAL:") && !IsInternetAvailable()) { ShowToast(Services.Loc.T("Toast_NoInternetConnection", "No Internet connection")); return; }

                EnsureBackgroundPlayer();
                int mySeq = ++_playTrackSequence;

                try { _appMediaPlayer.Pause(); } catch { }
                SetPositionTimerRunning(true); // in case a state change was missed (audio task reconnect)

                currentTrack = track;
                if (CommentsSheetDialog != null) CommentsSheetDialog.NotifyTrackChanged(track);
                UpdateAnimatedArtwork();
                _lastLiveCheck = DateTime.MinValue;
                _isCurrentLiveCached = false;
            MiniTitle.Text = track.Title; BigTitle.Text = track.Title;
            // Start marquee only if NowPlaying is already open (otherwise it starts when panel opens)
            if (NowPlayingView.Visibility == Visibility.Visible)
            {
                var ignored2 = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
            }
            MiniArtist.Text = track.ChannelName; BigArtist.Text = track.ChannelName;
            SetPlayPauseIcon(true);
            NowPlayingMenuDialog.MenuTitle.Text = track.Title;
            NowPlayingMenuDialog.MenuArtist.Text = track.ChannelName;

            if (!string.IsNullOrEmpty(track.ThumbnailUrl))
            {
                // [OPT-M3] Dùng chung 1 BitmapImage cho BigCover + MenuCover (cùng src, cùng DecodePixelWidth)
                var bigBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                bigBmp.DecodePixelWidth = Services.MemoryHelper.IsLowMemoryDevice ? 320 : 480;
                bigBmp.ImageOpened += (s, args) => SizeNowPlayingCover(bigBmp);
                bigBmp.UriSource = new Uri(GetNowPlayingThumbnail(track.ThumbnailUrl), UriKind.Absolute);
                BigCoverImage.ImageSource  = bigBmp;
                AlbumArtEntranceStoryboard.Begin();
                NowPlayingMenuDialog.MenuCoverImage.ImageSource = bigBmp;

                var miniBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                miniBmp.DecodePixelWidth = 100;
                miniBmp.UriSource = new Uri(GetSquareThumbnail(track.ThumbnailUrl), UriKind.Absolute);
                MiniCoverImage.ImageSource = miniBmp;
            }

            bool isFav = favoriteTracks.Any(t => t.VideoId == track.VideoId);
            try { ApplicationData.Current.LocalSettings.Values["CurrentTrackIsFavorite"] = isFav; } catch { }
            UpdateHeartButtonsUI(isFav);

            var ignored = UpdateLyricsAsync(track.Title, track.ChannelName);
            UpdateNowPlayingGradient(track.Title, track.ChannelName, track.ThumbnailUrl);
            if (_isAppleMusicStyle)
            {
                UpdateAppleMusicCompactHeaders();
            }

            YTMusicWP.Services.TileService.UpdateNowPlayingWithQueue(track.Title, track.ChannelName, track.ThumbnailUrl, null);

            // BUG FIX: Xác định activeList nguồn phát chuẩn xác.
            // Ưu tiên customQueue và các view người dùng đang trực tiếp xem (Playlist, Artist),
            // dời các danh sách thu gọn (homeHistoryCarousel, quickGrid) xuống cuối cùng để tránh lỗi lặp 3-4 bài.
            ObservableCollection<YouTubeTrack> activeList = null;
            ObservableCollection<YouTubeTrack> homeSectionList;
            bool isFromPlaylistView = false;

            if (customQueue != null && customQueue.Any())
            {
                activeList = customQueue as ObservableCollection<YouTubeTrack> ?? new ObservableCollection<YouTubeTrack>(customQueue);
            }
            else if (PlaylistDetailsView != null && PlaylistDetailsView.Visibility == Visibility.Visible && PlaylistSongsList != null && PlaylistSongsList.ItemsSource != null && ContainsTrack(PlaylistSongsList.ItemsSource as IEnumerable<YouTubeTrack>, track))
            {
                var playlistItems = PlaylistSongsList.ItemsSource as ObservableCollection<YouTubeTrack>;
                activeList = playlistItems ?? new ObservableCollection<YouTubeTrack>((IEnumerable<YouTubeTrack>)PlaylistSongsList.ItemsSource);
                isFromPlaylistView = true;
            }
            else if (ArtistProfileView != null && ArtistProfileView.Visibility == Visibility.Visible && ArtistSongsList != null && ArtistSongsList.ItemsSource != null && ContainsTrack(ArtistSongsList.ItemsSource as IEnumerable<YouTubeTrack>, track))
            {
                var artistList = ArtistSongsList.ItemsSource as ObservableCollection<YouTubeTrack>;
                activeList = artistList ?? new ObservableCollection<YouTubeTrack>((IEnumerable<YouTubeTrack>)ArtistSongsList.ItemsSource);
            }
            else if (_currentViewingPlaylist != null && ContainsTrack(_currentViewingPlaylist.Tracks, track))
            {
                activeList = _currentViewingPlaylist.Tracks;
                isFromPlaylistView = true;
            }
            else if (ContainsTrack(searchResults, track))
            {
                activeList = searchResults;
            }
            else if (ContainsTrack(favoriteTracks, track))
            {
                activeList = favoriteTracks;
            }
            else if (ContainsTrack(downloadedTracks, track))
            {
                activeList = downloadedTracks;
            }
            else if (ContainsTrack(podcastTracks, track))
            {
                activeList = podcastTracks;
            }
            else if (ContainsTrack(audiobookTracks, track))
            {
                activeList = audiobookTracks;
            }
            // Only claims the song when a Home section holds it: once Home had loaded, this branch used to be taken for
            // every song, so the queue / history lists below were never reached and the queue collapsed to one song
            else if ((homeSectionList = FindHomeSectionQueue(track)) != null)
            {
                activeList = homeSectionList;
            }
            else if (ContainsTrack(currentQueueTracks, track))
            {
                activeList = currentQueueTracks;
            }
            else if (ContainsTrack(historyTracks, track))
            {
                activeList = historyTracks;
            }
            else if (ContainsTrack(homeHistoryCarouselTracks, track))
            {
                activeList = homeHistoryCarouselTracks;
            }
            else if (ContainsTrack(historyQuickGridTracks, track))
            {
                activeList = historyQuickGridTracks;
            }

            if (activeList == null)
            {
                activeList = homeTracks;
            }

            // SAFETY FALLBACK: Prevents IndexOutOfRangeException if track is not in activeList
            if (activeList == null || !ContainsTrack(activeList, track))
            {
                activeList = new ObservableCollection<YouTubeTrack> { track };
            }

            // Resolve URL cho bài hiện tại từ foreground (HttpClient mạnh hơn AudioTask)
            string resolvedUrl = "";
            string resolvedQuality = "";
            if (!track.VideoId.StartsWith("LOCAL:"))
            {
                SetCurrentTrackQuality(track.VideoId, track.IsLive ? "LIVE" : "");
                try
                {
                    resolvedUrl = await InnerTubeClient.ResolveStreamUrlAsync(track.VideoId, track.IsLive) ?? "";
                    if (InnerTubeClient.LastResolvedQualityVideoId == track.VideoId)
                    {
                        resolvedQuality = InnerTubeClient.LastResolvedQualityLabel ?? "";
                    }
                }
                catch { resolvedUrl = ""; }
            }
            else
            {
                resolvedQuality = InferLocalAudioQuality(track.VideoId);
            }

            if (mySeq != _playTrackSequence || currentTrack != track) return;
            SetCurrentTrackQuality(track.VideoId, resolvedQuality);

            // Update history only once this tap is still the active selection
            var existingHistory = historyTracks.FirstOrDefault(t => t.VideoId == track.VideoId);
            if (existingHistory != null) historyTracks.Remove(existingHistory);
            historyTracks.Insert(0, track);
            if (historyTracks.Count > 50) historyTracks.RemoveAt(historyTracks.Count - 1);
            var ignoredHistory = YTMusicWP.Services.DatabaseHelper.AddOrUpdateHistoryAsync(track);
            RefreshHomeHistorySections();

            // BUG FIX: Luôn tính lại trackIdx ngay trước khi cắt slice để tránh sai lệch index khi activeList (như historyTracks) bị thay đổi vị trí do cập nhật lịch sử phát
            int trackIdx = FindTrackIndex(activeList, track);
            if (trackIdx < 0)
            {
                activeList = new ObservableCollection<YouTubeTrack> { track };
                trackIdx = 0;
            }

            // OPTIMIZATION: Giới hạn mảng gửi sang BackgroundTask để tránh lỗi IPC Payload quá tải (RAM 512MB)
            int maxItems = 100;
            int half = maxItems / 2;
            int sliceStart = Math.Max(0, trackIdx - half);
            int sliceEnd = Math.Min(activeList.Count - 1, trackIdx + half);
            int count = sliceEnd - sliceStart + 1;
            int relativeStartIndex = trackIdx - sliceStart;
            if (relativeStartIndex < 0) relativeStartIndex = 0;

            string[] urls = new string[count];
            string[] titles = new string[count];
            string[] artists = new string[count];
            string[] videoIds = new string[count];
            string[] thumbnails = new string[count];

            if (activeList != currentQueueTracks)
            {
                QueueListView.ItemsSource = null;
                currentQueueTracks.Clear();
                for (int i = 0; i < activeList.Count; i++) currentQueueTracks.Add(activeList[i]);
                QueueListView.ItemsSource = currentQueueTracks;
            }

            for (int i = 0; i < count; i++)
            {
                var t = activeList[sliceStart + i];
                if (i == relativeStartIndex && !string.IsNullOrEmpty(resolvedUrl))
                    urls[i] = resolvedUrl; 
                else
                    urls[i] = t.VideoId.StartsWith("LOCAL:")
                        ? "ms-appdata:///local/" + t.VideoId.Substring(6)
                        : ""; 
                titles[i] = t.Title ?? "";
                artists[i] = t.ChannelName ?? "";
                videoIds[i] = t.VideoId ?? "";
                thumbnails[i] = t.ThumbnailUrl ?? "";
            }

            // Update Live Tile with upcoming queue
            YTMusicWP.Services.TileService.UpdateNowPlayingWithQueue(track.Title, track.ChannelName, track.ThumbnailUrl, activeList.Skip(trackIdx + 1));

            var message = new ValueSet {
                { "UpdatePlaylist", "" }, { "Urls", urls }, { "Titles", titles }, { "Artists", artists },
                { "VideoIds", videoIds }, { "Thumbnails", thumbnails }, { "StartIndex", relativeStartIndex }, { "FastUrl", urls[relativeStartIndex] }
            };
            if (!string.IsNullOrEmpty(resolvedQuality))
            {
                message.Add("Quality", resolvedQuality);
            }
            // SABR được dùng cho CẢ live lẫn VOD, nên KHÔNG suy ra live chỉ vì có tiền tố "SABR:".
            // Chỉ đánh dấu live khi track.IsLive, hoặc URL chứa dấu hiệu live thật (live=1 / live/1) —
            // dấu hiệu này xuất hiện trong serverAbrUrl của live nhưng không có ở SABR của bài thường.
            if (track.IsLive || (!string.IsNullOrEmpty(resolvedUrl) && Services.FormatSelector.IsLiveStreamUrl(resolvedUrl)))
            {
                message.Add("IsLive", true);
            }
            if (startPosition > 0)
            {
                message.Add("StartPosition", startPosition);
            }
                try { BackgroundMediaPlayer.SendMessageToBackground(message); } catch { }

                _activeQueueSourcePlaylistId = isFromPlaylistView ? _currentViewingYtPlaylistId : null;
                StartPlaybackTrackingSession(track, _activeQueueSourcePlaylistId, true);
                OnTrackStartedAsHost(track);
                UpdateQueueActiveState();
                TriggerAutoplayIfNearingEndAsync(track);
            }
            catch { }
        }

        /// <summary>A copy of the tracks of the first Home section holding <paramref name="track"/>, or null.</summary>
        private ObservableCollection<YouTubeTrack> FindHomeSectionQueue(YouTubeTrack track)
        {
            if (HomeDynamicSections == null) return null;
            var sections = HomeDynamicSections.ItemsSource as IEnumerable<InnerTubeClient.HomeSection>;
            if (sections == null) return null;
            var found = sections.FirstOrDefault(s => s != null && ContainsTrack(s.Tracks, track));
            return found != null ? new ObservableCollection<YouTubeTrack>(found.Tracks) : null;
        }

        private void SyncQueueToBackground(bool playImmediate = false)
        {
            if (currentQueueTracks.Count == 0) return;
            EnsureBackgroundPlayer();
            
            // Tìm currentIndex thực sự trong mảng UI
            int actualCurrentIndex = -1;
            if (currentTrack != null) {
                for (int i = 0; i < currentQueueTracks.Count; i++) {
                    if (currentQueueTracks[i].VideoId == currentTrack.VideoId) { actualCurrentIndex = i; break; }
                }
            }
            if (actualCurrentIndex == -1) actualCurrentIndex = 0;

            int maxItems = 100;
            int half = maxItems / 2;
            int sliceStart = Math.Max(0, actualCurrentIndex - half);
            int sliceEnd = Math.Min(currentQueueTracks.Count - 1, actualCurrentIndex + half);
            int count = sliceEnd - sliceStart + 1;
            int relativeStartIndex = actualCurrentIndex - sliceStart;

            string[] urls = new string[count];
            string[] titles = new string[count];
            string[] artists = new string[count];
            string[] videoIds = new string[count];
            string[] thumbnails = new string[count];

            for (int i = 0; i < count; i++)
            {
                var t = currentQueueTracks[sliceStart + i];
                urls[i] = t.VideoId.StartsWith("LOCAL:")
                    ? "ms-appdata:///local/" + t.VideoId.Substring(6)
                    : "";
                titles[i] = t.Title ?? "";
                artists[i] = t.ChannelName ?? "";
                videoIds[i] = t.VideoId ?? "";
                thumbnails[i] = t.ThumbnailUrl ?? "";
            }

            var message = new ValueSet {
                { playImmediate ? "UpdatePlaylist" : "UpdateQueueOnly", "" },
                { "Urls", urls },
                { "Titles", titles },
                { "Artists", artists },
                { "VideoIds", videoIds },
                { "Thumbnails", thumbnails }
            };

            if (playImmediate)
            {
                message.Add("StartIndex", relativeStartIndex);
            }
            else
            {
                message.Add("CurrentIndex", relativeStartIndex);
            }

            try { BackgroundMediaPlayer.SendMessageToBackground(message); } catch { }

            if (currentTrack != null)
            {
                YTMusicWP.Services.TileService.UpdateNowPlayingWithQueue(currentTrack.Title, currentTrack.ChannelName, currentTrack.ThumbnailUrl, currentQueueTracks.Skip(actualCurrentIndex + 1));
            }
        }

        public void UpdateQueueActiveState()
        {
            if (currentQueueTracks == null) return;
            string currentVid = currentTrack?.VideoId;
            for (int i = 0; i < currentQueueTracks.Count; i++)
            {
                var item = currentQueueTracks[i];
                item.IsPlaying = (!string.IsNullOrEmpty(currentVid) && item.VideoId == currentVid);
            }
            if (QueueCountText != null)
            {
                QueueCountText.Text = currentQueueTracks.Count > 0 ? "(" + currentQueueTracks.Count + ")" : "";
            }
        }

        private bool _isFetchingAutoplay = false;

        private async void TriggerAutoplayIfNearingEndAsync(YouTubeTrack track)
        {
            if (track == null || string.IsNullOrEmpty(track.VideoId) || track.VideoId.StartsWith("LOCAL:")) return;
            if (_isFetchingAutoplay) return;

            var settings = ApplicationData.Current.LocalSettings.Values;
            bool autoplay = settings.ContainsKey("Autoplay") ? (bool)settings["Autoplay"] : true;
            if (!autoplay) return;

            int idx = -1;
            for (int i = 0; i < currentQueueTracks.Count; i++)
            {
                if (currentQueueTracks[i].VideoId == track.VideoId)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < currentQueueTracks.Count - 2) return;

            _isFetchingAutoplay = true;
            try
            {
                var radioTracks = await InnerTubeClient.GetRadioTracksAsync(track.VideoId);
                if (radioTracks == null || radioTracks.Count == 0)
                {
                    radioTracks = await InnerTubeClient.SearchAsync(track.Title + " " + track.ChannelName, 20);
                }

                if (radioTracks != null && radioTracks.Count > 0)
                {
                    int added = 0;
                    foreach (var item in radioTracks)
                    {
                        if (item.VideoId.StartsWith("CHANNEL:") || item.VideoId.StartsWith("PLAYLIST:")) continue;
                        if (!currentQueueTracks.Any(t => t.VideoId == item.VideoId))
                        {
                            currentQueueTracks.Add(item);
                            added++;
                            if (added >= 15) break;
                        }
                    }

                    if (added > 0)
                    {
                        // [OPT-C3] Cap queue size to prevent unbounded memory growth on 512MB RAM devices
                        const int MAX_QUEUE_ITEMS = 200;
                        if (currentQueueTracks.Count > MAX_QUEUE_ITEMS)
                        {
                            int currentIdx = currentTrack != null ? currentQueueTracks.IndexOf(currentTrack) : -1;
                            // Keep at least 20 past tracks behind current track for back-button, trim older ones from beginning
                            int removeCount = currentQueueTracks.Count - MAX_QUEUE_ITEMS;
                            int maxSafeRemove = currentIdx > 20 ? currentIdx - 20 : 0;
                            int toRemove = Math.Min(removeCount, maxSafeRemove);
                            for (int r = 0; r < toRemove; r++)
                            {
                                currentQueueTracks.RemoveAt(0);
                            }
                        }

                        UpdateQueueActiveState();
                        SyncQueueToBackground(false);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[Autoplay] Failed to fetch radio tracks: " + ex.Message);
            }
            finally
            {
                _isFetchingAutoplay = false;
            }
        }

        private void UpdateShuffleUI(bool isShuff)
        {
            if (ShuffleIcon != null)
                ShuffleIcon.Foreground = isShuff ? _greenBrush : _whiteBrush;
            if (ShuffleDot != null)
                ShuffleDot.Visibility = isShuff ? Visibility.Visible : Visibility.Collapsed;
            if (AppleMusicShuffleIcon != null || AppleMusicShufflePill != null)
                UpdateAppleMusicQueuePillsUI();
        }

        private void UpdateHeartButtonsUI(bool isFav)
        {
            if (BigHeartBtn != null)
            {
                BigHeartBtn.Content = isFav ? "♥" : "♡";
                BigHeartBtn.Foreground = isFav ? _greenBrush : _whiteBrush;
            }
            if (AppleMusicMainHeartBtn != null)
            {
                AppleMusicMainHeartBtn.Content = isFav ? "★" : "☆";
                AppleMusicMainHeartBtn.Foreground = _whiteBrush;
            }
            if (AppleMusicLyricsHeartBtn != null)
            {
                AppleMusicLyricsHeartBtn.Content = isFav ? "★" : "☆";
                AppleMusicLyricsHeartBtn.Foreground = _whiteBrush;
            }
            if (AppleMusicQueueHeartBtn != null)
            {
                AppleMusicQueueHeartBtn.Content = isFav ? "★" : "☆";
                AppleMusicQueueHeartBtn.Foreground = _whiteBrush;
            }
        }

        private async Task ApplyFavoriteStateAsync(string vid, bool desired, string title = null, string artist = null, string thumb = null)
        {
            if (string.IsNullOrEmpty(vid)) return;

            if (!Dispatcher.HasThreadAccess)
            {
                var tcs = new TaskCompletionSource<bool>();
                var ignoredDisp = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                {
                    try
                    {
                        await ApplyFavoriteStateAsync(vid, desired, title, artist, thumb);
                        tcs.TrySetResult(true);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                });
                await tcs.Task;
                return;
            }

            var existing = favoriteTracks.FirstOrDefault(t => t.VideoId == vid);
            bool isCurrentlyFav = (existing != null);

            if (desired == isCurrentlyFav)
            {
                if (currentTrack != null && currentTrack.VideoId == vid)
                {
                    UpdateHeartButtonsUI(desired);
                    try { ApplicationData.Current.LocalSettings.Values["CurrentTrackIsFavorite"] = desired; } catch { }
                }
                return;
            }

            if (!desired)
            {
                if (existing != null)
                {
                    favoriteTracks.Remove(existing);
                }
                var _ = YTMusicWP.Services.DatabaseHelper.RemoveFavoriteAsync(vid);
            }
            else
            {
                YouTubeTrack trackToAdd = existing;
                if (trackToAdd == null)
                {
                    if (currentTrack != null && currentTrack.VideoId == vid)
                    {
                        trackToAdd = currentTrack;
                    }
                    else
                    {
                        trackToAdd = new YouTubeTrack
                        {
                            VideoId = vid,
                            Title = title ?? "",
                            ChannelName = artist ?? "",
                            ThumbnailUrl = thumb ?? ""
                        };
                    }
                }
                favoriteTracks.Insert(0, trackToAdd);
                var _ = YTMusicWP.Services.DatabaseHelper.AddFavoriteAsync(trackToAdd);
            }

            SaveFavoritesAsync();

            if (currentTrack != null && currentTrack.VideoId == vid)
            {
                UpdateHeartButtonsUI(desired);
                try { ApplicationData.Current.LocalSettings.Values["CurrentTrackIsFavorite"] = desired; } catch { }
            }

            // Sync to YouTube (skip LOCAL tracks and non-authenticated sessions)
            try
            {
                string token = await GetAccessTokenAsync();
                bool hasAuth = !string.IsNullOrEmpty(token) || InnerTubeClient.HasCookieAuth;
                if (hasAuth && !vid.StartsWith("LOCAL:"))
                {
                    string rating = desired ? "like" : "none";
                    await RateVideoAsync(vid, rating);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ApplyFavoriteState] RateVideo error: " + ex.Message);
            }
        }

        private async void HeartButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var track = currentTrack;
                if (track == null || string.IsNullOrEmpty(track.VideoId)) return;

                bool isCurrentlyFav = favoriteTracks.Any(t => t.VideoId == track.VideoId);
                await ApplyFavoriteStateAsync(track.VideoId, !isCurrentlyFav, track.Title, track.ChannelName, track.ThumbnailUrl);
            }
            catch { }
        }

        private void ShuffleButton_Click(object sender, RoutedEventArgs e)
        {
            var settings = ApplicationData.Current.LocalSettings;
            bool newState = !(settings.Values.ContainsKey("ShuffleMode") ? (bool)settings.Values["ShuffleMode"] : false);
            settings.Values["ShuffleMode"] = newState;
            UpdateShuffleUI(newState);
        }

        private void RepeatButton_Click(object sender, RoutedEventArgs e)
        {
            var settings = ApplicationData.Current.LocalSettings;
            int newMode = (settings.Values.ContainsKey("RepeatMode") ? (int)settings.Values["RepeatMode"] : 0) + 1;
            if (newMode > 2) newMode = 0;
            settings.Values["RepeatMode"] = newMode;
            UpdateRepeatUI(newMode);
        }

        private void UpdateRepeatUI(int mode)
        {
            if (mode == 0) { RepeatIcon.Glyph = "\uE1CD"; RepeatIcon.Foreground = _whiteBrush; RepeatDot.Visibility = Visibility.Collapsed; }
            else if (mode == 1) { RepeatIcon.Glyph = "\uE1CD"; RepeatIcon.Foreground = _greenBrush; RepeatDot.Visibility = Visibility.Visible; }
            else if (mode == 2) { RepeatIcon.Glyph = "\uE1CC"; RepeatIcon.Foreground = _greenBrush; RepeatDot.Visibility = Visibility.Visible; }

            if (AppleMusicRepeatIcon != null || AppleMusicRepeatPill != null)
                UpdateAppleMusicQueuePillsUI();
        }

        public async Task ProcessPendingActionsAndSyncModesAsync()
        {
            try
            {
                var settings = ApplicationData.Current.LocalSettings;

                // 1. Đồng bộ ShuffleMode
                if (settings.Values.ContainsKey("ShuffleMode"))
                {
                    bool isShuff = Convert.ToBoolean(settings.Values["ShuffleMode"]);
                    UpdateShuffleUI(isShuff);
                }

                // 2. Đồng bộ RepeatMode
                if (settings.Values.ContainsKey("RepeatMode"))
                {
                    int rep = Convert.ToInt32(settings.Values["RepeatMode"]);
                    UpdateRepeatUI(rep);
                }

                // 3. Xử lý Pending Favorite từ màn hình khoá / OLMP
                if (settings.Values.ContainsKey("PendingFavoriteVideoId"))
                {
                    string pVid = settings.Values["PendingFavoriteVideoId"] as string;
                    if (!string.IsNullOrEmpty(pVid))
                    {
                        bool pState = settings.Values.ContainsKey("PendingFavoriteState") && Convert.ToBoolean(settings.Values["PendingFavoriteState"]);
                        string pTitle = settings.Values.ContainsKey("PendingFavoriteTitle") ? settings.Values["PendingFavoriteTitle"] as string : "";
                        string pArtist = settings.Values.ContainsKey("PendingFavoriteArtist") ? settings.Values["PendingFavoriteArtist"] as string : "";
                        string pThumb = settings.Values.ContainsKey("PendingFavoriteThumb") ? settings.Values["PendingFavoriteThumb"] as string : "";

                        settings.Values.Remove("PendingFavoriteVideoId");
                        settings.Values.Remove("PendingFavoriteState");
                        settings.Values.Remove("PendingFavoriteTitle");
                        settings.Values.Remove("PendingFavoriteArtist");
                        settings.Values.Remove("PendingFavoriteThumb");

                        await ApplyFavoriteStateAsync(pVid, pState, pTitle, pArtist, pThumb);
                    }
                }
                else if (currentTrack != null && !string.IsNullOrEmpty(currentTrack.VideoId))
                {
                    if (settings.Values.ContainsKey("CurrentTrackIsFavorite"))
                    {
                        bool lsFav = Convert.ToBoolean(settings.Values["CurrentTrackIsFavorite"]);
                        bool isFavInDb = favoriteTracks.Any(t => t.VideoId == currentTrack.VideoId);
                        if (lsFav != isFavInDb)
                        {
                            await ApplyFavoriteStateAsync(currentTrack.VideoId, lsFav, currentTrack.Title, currentTrack.ChannelName, currentTrack.ThumbnailUrl);
                        }
                        else
                        {
                            UpdateHeartButtonsUI(isFavInDb);
                        }
                    }
                    else
                    {
                        bool isFavInDb = favoriteTracks.Any(t => t.VideoId == currentTrack.VideoId);
                        UpdateHeartButtonsUI(isFavInDb);
                    }
                }

                // 4. Đồng bộ trạng thái máy chủ OLMP
                RequestOlmpStatus();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ProcessPendingActions] Error: " + ex.Message);
            }
        }

        public void UpdateOlmpStatusUI(bool isRunning)
        {
            try
            {
                if (SettingsPanel != null && SettingsPanel.OlmpStatusText != null)
                {
                    if (isRunning)
                    {
                        SettingsPanel.OlmpStatusText.Text = Services.Loc.T("Settings_OlmpStatusRunning", "Running (Port 8088)");
                        SettingsPanel.OlmpStatusText.Foreground = _greenBrush;
                    }
                    else
                    {
                        SettingsPanel.OlmpStatusText.Text = Services.Loc.T("Settings_OlmpStatusStopped", "Stopped");
                        SettingsPanel.OlmpStatusText.Foreground = (SolidColorBrush)Application.Current.Resources["TextMutedBrush"];
                    }
                }
            }
            catch { }
        }

        private bool _isCurrentLiveCached = false;
        private DateTime _lastLiveCheck = DateTime.MinValue;

        private bool _positionTimerRunning = true;

        /// <summary>Starts or stops the 1 s position / lyrics timer (it runs only while a song plays).</summary>
        private void SetPositionTimerRunning(bool run)
        {
            if (_positionTimerRunning == run) return;
            var timer = _bgTimer;
            if (timer == null) return;
            try
            {
                if (run) timer.Change(0, 1000);
                else timer.Change(Timeout.Infinite, Timeout.Infinite);
                _positionTimerRunning = run;
            }
            catch { }
        }

        private void SetupTimer()
        {
            try { _appMediaPlayer.CurrentStateChanged += BackgroundMediaPlayer_CurrentStateChanged; } catch { }
            _bgTimer = new Timer(TimerCallback, null, 0, 1000);
            SyncBackgroundPlayer();
        }

        private async void BackgroundMediaPlayer_CurrentStateChanged(MediaPlayer sender, object args)
        {
            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    try
                    {
                        var state = sender.CurrentState;
                        bool isPlaying = (state == MediaPlayerState.Playing || state == MediaPlayerState.Buffering || state == MediaPlayerState.Opening);
                        if (isPlaying) SetPositionTimerRunning(true); // the timer stops itself once playback stops
                        SetPlayPauseIcon(isPlaying);
                        if (state == MediaPlayerState.Playing) PauseSamplesForMainPlayer();
                        InvalidateLyricsClock();
                        UpdateWordTimerState();
                    }
                    catch { }
                });
            }
            catch { }
        }

        private TimeSpan _lastSeekTarget = TimeSpan.Zero;
        private DateTime _lastSeekTimestamp = DateTime.MinValue;

        private async void TimerCallback(object state)
        {
            try
            {
            // [OPT-P1] Bail-out sớm TRƯỚC khi gọi Dispatcher — tiết kiệm thread switch trên WP8.1
            if (_isSliderManipulating || _playerDisconnected) return;
            MediaPlayer session;
            try { session = _appMediaPlayer; } catch { return; }
            if (session == null) return;

            MediaPlayerState stateVal;
            try { stateVal = session.CurrentState; } catch { MarkPlayerDisconnected(); return; }
            if (stateVal != MediaPlayerState.Playing)
            {
                // Nothing to show while paused / stopped: stop waking the CPU (and the audio process) every second.
                // CurrentStateChanged and PlayTrack start it again.
                // Stopped on the UI thread after a fresh check, so it cannot race a CurrentStateChanged(Playing) restart.
                if (stateVal == MediaPlayerState.Paused || stateVal == MediaPlayerState.Stopped || stateVal == MediaPlayerState.Closed)
                {
                    var ignoredStop = Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        try
                        {
                            var now = _appMediaPlayer.CurrentState;
                            if (now == MediaPlayerState.Paused || now == MediaPlayerState.Stopped || now == MediaPlayerState.Closed)
                                SetPositionTimerRunning(false);
                        }
                        catch { }
                    });
                }
                return;
            }

            TimeSpan pos, dur;
            try { pos = session.Position; dur = session.NaturalDuration; } catch { return; }

            // Guard against stale position reads right after a seek (prevents UI bounce & conflicting lyrics)
            if (_lastSeekTimestamp != DateTime.MinValue)
            {
                if ((DateTime.UtcNow - _lastSeekTimestamp).TotalMilliseconds < 1500)
                {
                    if (Math.Abs((pos - _lastSeekTarget).TotalSeconds) > 1.5)
                    {
                        return; // Background task still buffering/seeking; ignore stale position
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

            if (dur.TotalMilliseconds > 0 && YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance.InRoom && YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance.IsHost)
            {
                var curTrack = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance.CurrentTrack;
                if (curTrack != null && curTrack.Duration <= 0)
                {
                    UpdateHostTrackDuration((long)dur.TotalMilliseconds);
                }
            }
            bool isCurrentLive = _isCurrentLiveCached;
            // The background task pushes "LiveState" when it changes; this read is only the fallback for messages missed
            // while the app was suspended (PlayTrack and resume reset _lastLiveCheck to force it)
            if ((DateTime.UtcNow - _lastLiveCheck).TotalSeconds > 30)
            {
                _lastLiveCheck = DateTime.UtcNow;
                try
                {
                    var ls = ApplicationData.Current.LocalSettings.Values;
                    _isCurrentLiveCached = ls.ContainsKey("IsCurrentLive") && (bool)ls["IsCurrentLive"];
                    isCurrentLive = _isCurrentLiveCached;
                }
                catch { }
            }

            if (dur.TotalSeconds <= 0 || isCurrentLive)
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    try
                    {
                        MusicSlider.Maximum = 100;
                        MusicSlider.Value = 100;
                        CurrentTimeText.Text = pos.ToString(@"m\:ss");
                        TotalTimeText.Text = "LIVE";
                        MiniProgressBar.Maximum = 100;
                        MiniProgressBar.Value = 100;

                        if (_isAppleMusicStyle)
                        {
                            if (AppleMusicSlider != null)
                            {
                                AppleMusicSlider.Maximum = 100;
                                AppleMusicSlider.Value = 100;
                            }
                            if (AppleMusicCurrentTime != null) AppleMusicCurrentTime.Text = pos.ToString(@"m\:ss");
                            if (AppleMusicRemainingTime != null) AppleMusicRemainingTime.Text = "LIVE";
                        }
                    }
                    catch { }
                });
                return;
            }

            NotifyPlaybackTrackingProgress(pos.TotalSeconds, dur.TotalSeconds);

            try
            {
                await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                {
                    try
                    {
                        MusicSlider.Maximum    = dur.TotalSeconds;
                        MusicSlider.Value      = pos.TotalSeconds;
                        CurrentTimeText.Text   = pos.ToString(@"m\:ss");
                        TotalTimeText.Text     = dur.ToString(@"m\:ss");
                        MiniProgressBar.Maximum = dur.TotalSeconds;
                        MiniProgressBar.Value   = pos.TotalSeconds;

                        if (_isAppleMusicStyle)
                        {
                            if (AppleMusicSlider != null)
                            {
                                AppleMusicSlider.Maximum = dur.TotalSeconds;
                                AppleMusicSlider.Value = pos.TotalSeconds;
                            }
                            if (AppleMusicCurrentTime != null) AppleMusicCurrentTime.Text = CurrentTimeText.Text;
                            if (AppleMusicRemainingTime != null && dur.TotalSeconds > 0)
                            {
                                var remain = Math.Max(0, dur.TotalSeconds - pos.TotalSeconds);
                                AppleMusicRemainingTime.Text = "-" + string.Format("{0}:{1:D2}", (int)remain / 60, (int)remain % 60);
                            }
                        }

                        if (NowPlayingView.Visibility == Visibility.Visible)
                        {
                            if (_isAppleMusicStyle) LayoutAppleMusicArtwork();
                        }
                        if (NowPlayingView.Visibility != Visibility.Visible && FullscreenLyricsView.Visibility != Visibility.Visible) return;
                        bool isFullscreen = FullscreenLyricsView.Visibility == Visibility.Visible;
                        if (currentLyrics.Count == 0) return;
                        bool isLyricsUIVisible = isFullscreen || (NowPlayingPivot.SelectedIndex == 1 && LyricsListView.Visibility == Visibility.Visible);
                        bool isMainScreenVisible = (!isFullscreen && NowPlayingPivot.SelectedIndex == 0);
                        if (!isLyricsUIVisible && !isMainScreenVisible) return;

                        TimeSpan effPos = ApplyLyricsOffset(pos);
                        if (isMainScreenVisible)
                        {
                            if (_isAppleMusicStyle)
                            {
                                UpdateAppleMusicLyricStrip(effPos);
                            }
                            if (CanvasIdleOverlay != null && CanvasIdleOverlay.Visibility == Visibility.Visible)
                            {
                                SyncCanvasIdleLyric();
                            }
                        }

                        int newIndex = FindLyricIndexAt(effPos);

                        if (newIndex == currentLyricIndex || newIndex < 0) return;

                        int oldIndex = currentLyricIndex;
                        currentLyricIndex = newIndex;
                        RefreshLitLines(effPos);
                        ResetWordInlines(oldIndex, isFullscreen);
                        bool oldStillLit = IsLyricLineLit(oldIndex); // duet / background line: the previous line is still sung

                        if (isLyricsUIVisible)
                        {
                            // Target ListView = fullscreen or regular
                        var targetListView = isFullscreen ? FullscreenLyricsListView : LyricsListView;

                        UpdateLyricsVisualState(oldIndex);

                        if (!_isAppleMusicStyle && !isFullscreen)
                        {
                            // Defensive sweep: ensure all other realized containers outside the lines being sung and the old line are reset to inactive scale/opacity
                            for (int i = 0; i < currentLyrics.Count; i++)
                            {
                                if (IsLyricLineLit(i) || i == oldIndex) continue;
                                var c = targetListView.ContainerFromIndex(i) as FrameworkElement;
                                if (c == null) continue;
                                if (c.Opacity != 0.5) c.Opacity = 0.5;
                                var st = c.RenderTransform as Windows.UI.Xaml.Media.ScaleTransform;
                                if (st != null && (st.ScaleX != 0.85 || st.ScaleY != 0.85))
                                {
                                    st.ScaleX = 0.85;
                                    st.ScaleY = 0.85;
                                }
                            }

                            // Animate OLD lyric (a line still being sung keeps its full size)
                            if (oldIndex >= 0 && oldIndex < currentLyrics.Count && !oldStillLit)
                            {
                                var oldContainer = targetListView.ContainerFromIndex(oldIndex) as FrameworkElement;
                                if (oldContainer != null)
                                {
                                    var oldScale = EnsureLyricScale(oldContainer, oldIndex, 1.0);
                                    // [OPT-1] Reuse cached easing + single storyboard
                                    AnimateLyricOut(oldContainer, oldScale);
                                }
                            }

                            // Animate NEW lyric
                            var newContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                            if (newContainer != null)
                            {
                                var scaleTransform = EnsureLyricScale(newContainer, currentLyricIndex, 0.85);
                                // [OPT-1] Reuse cached easing + single storyboard
                                AnimateLyricIn(newContainer, scaleTransform);
                            }
                        }
                        else if (isFullscreen)
                        {
                            if (oldIndex >= 0 && oldIndex < currentLyrics.Count && !oldStillLit)
                            {
                                var oldContainer = targetListView.ContainerFromIndex(oldIndex) as FrameworkElement;
                                if (oldContainer != null) AnimateOpacity(oldContainer, 0.5);
                            }
                            var fsContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                            if (fsContainer != null) AnimateOpacity(fsContainer, 1.0);
                        }
                        else if (_isAppleMusicStyle && !isFullscreen)
                        {
                            for (int i = 0; i < currentLyrics.Count; i++)
                            {
                                var c = targetListView.ContainerFromIndex(i) as FrameworkElement;
                                if (c == null) continue;
                                if (c.RenderTransform is Windows.UI.Xaml.Media.ScaleTransform) c.RenderTransform = null;
                                if (c.Opacity != 1.0) c.Opacity = 1.0;
                            }
                        }

                        // Smooth center-scroll (replaces abrupt ScrollIntoView)
                        ScrollViewer scrollViewer;
                        if (isFullscreen)
                        {
                            if (_cachedFullscreenLyricsScrollViewer == null)
                                _cachedFullscreenLyricsScrollViewer = GetScrollViewer(FullscreenLyricsListView);
                            scrollViewer = _cachedFullscreenLyricsScrollViewer;
                        }
                        else
                        {
                            if (_cachedLyricsScrollViewer == null)
                                _cachedLyricsScrollViewer = GetScrollViewer(LyricsListView);
                            scrollViewer = _cachedLyricsScrollViewer;
                        }

                        if (currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
                        {
                            var activeContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                            bool wasContainerRealized = activeContainer != null;
                            if (activeContainer == null)
                            {
                                // Item is virtualized out of view because user seeked far away.
                                targetListView.ScrollIntoView(currentLyrics[currentLyricIndex]);
                                targetListView.UpdateLayout();
                                activeContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                            }
                            
                            if (scrollViewer != null && activeContainer != null)
                            {
                                ScrollLyricLineIntoView(targetListView, scrollViewer, activeContainer, oldIndex, currentLyricIndex, wasContainerRealized, isFullscreen);
                            }
                        }
                        UpdateActiveLineWordProgress(effPos, isFullscreen);
                        }

                        if (isMainScreenVisible && currentLyricIndex >= 0 && currentLyricIndex < currentLyrics.Count)
                        {
                            if (_isAppleMusicStyle)
                                UpdateAppleMusicLyricStrip(effPos, force: true);
                            else
                                UpdateMiniLyric(currentLyrics[MiniLyricIndex()].Text);
                            SyncCanvasIdleLyric();
                        }
                    }
                    catch { }
                });
            }
            catch { }
            }
            catch { }
        }

        private void MusicSlider_PointerPressed(object sender, PointerRoutedEventArgs e) => _isSliderManipulating = true;
        private void MusicSlider_PointerCanceled(object sender, PointerRoutedEventArgs e) => MusicSlider_PointerCaptureLost(sender, e);
        private void MusicSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            _isSliderManipulating = false;
            if (!EnsureBackgroundPlayer()) return;
            try
            {
                if (_appMediaPlayer.CurrentState != MediaPlayerState.Closed)
                {
                    var mgr = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
                    if (mgr.InRoom && !mgr.IsHost)
                    {
                        double curSec = 0;
                        try { curSec = _appMediaPlayer.Position.TotalSeconds; } catch { }
                        if (MusicSlider != null) MusicSlider.Value = curSec;
                        return;
                    }

                    double totalSec = 0;
                    try { totalSec = _appMediaPlayer.NaturalDuration.TotalSeconds; } catch { }
                    if (totalSec > 0)
                    {
                        var slider = (sender as Slider) ?? MusicSlider;
                        double seekVal = Math.Min(slider.Value, Math.Max(0, totalSec - 2));
                        _lastSeekTarget = TimeSpan.FromSeconds(seekVal);
                        _lastSeekTimestamp = DateTime.UtcNow;
                        _appMediaPlayer.Position = TimeSpan.FromSeconds(seekVal);
                        OnSeekOccurredAsHost((long)_appMediaPlayer.Position.TotalMilliseconds);

                        // Immediate lyrics sync on seek
                        StopLyricsStagger();
                        if (currentLyrics != null && currentLyrics.Count > 0)
                        {
                            var seekTime = ApplyLyricsOffset(TimeSpan.FromSeconds(seekVal));
                            int newIdx = FindLyricIndexAt(seekTime);
                            if (newIdx >= 0 && newIdx < currentLyrics.Count)
                            {
                                int oldIdx = currentLyricIndex;
                                currentLyricIndex = newIdx;
                                ForceUpdateLyricUI(oldIdx);
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void PlayPauseButton_Click(object sender, RoutedEventArgs e)
        {
            TogglePlayPause(true);
        }

        private void TogglePlayPause(bool retryOnDeadPlayer)
        {
            var lt = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
            if (lt.InRoom && !lt.IsHost)
            {
                ShowToast(Services.Loc.T("Toast_HostControlsPlayback", "Host controls playback"));
                return;
            }
            EnsureBackgroundPlayer();
            try
            {
                // FIX: Nhận diện OS đã tự đóng Background Task (State = Closed/Stopped) để ra lệnh phát tiếp tục từ vị trí đã lưu
                if (_appMediaPlayer.CurrentState == MediaPlayerState.Closed || _appMediaPlayer.CurrentState == MediaPlayerState.Stopped)
                {
                    if (currentTrack != null)
                    {
                        double resumePos = 0;
                        try
                        {
                            var ls = ApplicationData.Current.LocalSettings.Values;
                            if (ls.ContainsKey("CurrentPosition"))
                            {
                                resumePos = Convert.ToDouble(ls["CurrentPosition"]);
                            }
                        }
                        catch { }
                        PlayTrack(currentTrack, startPosition: resumePos);
                    }
                }
                else if (_appMediaPlayer.CurrentState == MediaPlayerState.Playing ||
                         _appMediaPlayer.CurrentState == MediaPlayerState.Buffering ||
                         _appMediaPlayer.CurrentState == MediaPlayerState.Opening)
                {
                    _appMediaPlayer.Pause();
                    OnPlayPauseChangedAsHost(false);
                }
                else
                {
                    _appMediaPlayer.Play();
                    OnPlayPauseChangedAsHost(true);
                }
                UpdateWordTimerState();
            }
            catch
            {
                // The audio task was closed by the OS and the cached proxy is dead: reconnect once and retry
                // (the fresh task reports Closed, so the branch above resumes the song from its saved position)
                MarkPlayerDisconnected();
                if (retryOnDeadPlayer) TogglePlayPause(false);
            }
        }

        private bool TrySkipInUiQueueIfStopped(int delta)
        {
            try
            {
                var state = _appMediaPlayer.CurrentState;
                if (state != MediaPlayerState.Closed && state != MediaPlayerState.Stopped)
                    return false;
            }
            catch
            {
                MarkPlayerDisconnected();
                EnsureBackgroundPlayer();
            }

            if (currentQueueTracks != null && currentQueueTracks.Count > 0)
            {
                int idx = FindTrackIndex(currentQueueTracks, currentTrack);
                if (idx < 0) idx = 0;
                int target = idx + delta;
                if (target < 0) target = currentQueueTracks.Count - 1;
                else if (target >= currentQueueTracks.Count) target = 0;
                PlayTrack(currentQueueTracks[target], currentQueueTracks);
                return true;
            }
            if (currentTrack != null)
            {
                PlayTrack(currentTrack);
                return true;
            }
            return false;
        }

        private void PrevButton_Click(object sender, RoutedEventArgs e)
        {
            var lt = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
            if (lt.InRoom && !lt.IsHost)
            {
                ShowToast(Services.Loc.T("Toast_HostControlsPlayback", "Host controls playback"));
                return;
            }
            EnsureBackgroundPlayer();
            try
            {
                if (!_isCurrentLiveCached && _appMediaPlayer.CurrentState != MediaPlayerState.Closed &&
                    _appMediaPlayer.CurrentState != MediaPlayerState.Stopped && _appMediaPlayer.Position.TotalSeconds > 3)
                {
                    _appMediaPlayer.Position = TimeSpan.Zero;
                    _appMediaPlayer.Play();
                    OnSeekOccurredAsHost(0);
                    return;
                }
                if (TrySkipInUiQueueIfStopped(-1)) return;
                BackgroundMediaPlayer.SendMessageToBackground(new ValueSet { { "PrevTrackMessage", "" } });
            }
            catch
            {
                if (!TrySkipInUiQueueIfStopped(-1))
                {
                    try { BackgroundMediaPlayer.SendMessageToBackground(new ValueSet { { "PrevTrackMessage", "" } }); } catch { }
                }
            }
        }

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            var lt = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
            if (lt.InRoom && !lt.IsHost)
            {
                ShowToast(Services.Loc.T("Toast_HostControlsPlayback", "Host controls playback"));
                return;
            }
            EnsureBackgroundPlayer();
            try
            {
                if (TrySkipInUiQueueIfStopped(1)) return;
                BackgroundMediaPlayer.SendMessageToBackground(new ValueSet { { "NextTrackMessage", "" } });
            }
            catch
            {
                TrySkipInUiQueueIfStopped(1);
            }
        }


        private void SyncBackgroundPlayer()
        {
            try
            {
                var localSettings = ApplicationData.Current.LocalSettings.Values;

                var state = _appMediaPlayer.CurrentState;
                bool isPlaying = (state == MediaPlayerState.Playing || state == MediaPlayerState.Buffering || state == MediaPlayerState.Opening);
                bool isTrackActive = isPlaying || (state == MediaPlayerState.Paused);

                // If closed or stopped, check if we have saved track info from a previous session to restore UI
                if (!isTrackActive)
                {
                    if (!localSettings.ContainsKey("CurrentVideoId") || string.IsNullOrEmpty(localSettings["CurrentVideoId"]?.ToString()))
                    {
                        return;
                    }
                }

                SetPlayPauseIcon(isPlaying);

                string title = localSettings.ContainsKey("CurrentTitle") ? localSettings["CurrentTitle"].ToString() : "Unknown";
                string artist = localSettings.ContainsKey("CurrentArtist") ? localSettings["CurrentArtist"].ToString() : "Unknown";
                string vid = localSettings.ContainsKey("CurrentVideoId") ? localSettings["CurrentVideoId"].ToString() : "";
                string thumb = localSettings.ContainsKey("CurrentThumbnail") ? localSettings["CurrentThumbnail"].ToString() : "";

                // [OPT-M8] Skip nếu track đã sync — tránh tạo BitmapImage mới khi resume
                if (currentTrack != null && currentTrack.VideoId == vid)
                {
                    return;
                }

                MiniTitle.Text = title; BigTitle.Text = title;
                MiniArtist.Text = artist; BigArtist.Text = artist;

                NowPlayingMenuDialog.MenuTitle.Text = title;
                NowPlayingMenuDialog.MenuArtist.Text = artist;

                if (!string.IsNullOrEmpty(thumb))
                {
                    try
                    {
                        string finalThumbUrl = GetNowPlayingThumbnail(thumb);
                        bool isWide = finalThumbUrl.Contains("w540-h304") || finalThumbUrl.Contains("mqdefault");

                        if (isWide)
                        {
                            BigCoverRectangle.Width = 360;
                            BigCoverRectangle.Height = 202;
                            BigCoverShadow.Width = 350;
                            BigCoverShadow.Height = 192;
                            MiniCoverRectangle.Width = 82;
                        }
                        else
                        {
                            BigCoverRectangle.Width = 300;
                            BigCoverRectangle.Height = 300;
                            BigCoverShadow.Width = 290;
                            BigCoverShadow.Height = 290;
                            MiniCoverRectangle.Width = 46;
                        }

                        var bigBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                        bigBmp.DecodePixelWidth = Services.MemoryHelper.IsLowMemoryDevice ? (isWide ? 360 : 320) : (isWide ? 540 : 480);
                        bigBmp.ImageOpened += (s, ev) => SizeNowPlayingCover(bigBmp);
                        bigBmp.UriSource = new Uri(finalThumbUrl, UriKind.Absolute);
                        BigCoverImage.ImageSource = bigBmp;
                        if (AppleMusicArtwork != null)
                        {
                            if (_isAppleMusicStyle)
                            {
                                var cachedFaded = Services.LumiaBlurHelper.GetCachedFaded(thumb);
                                var cachedBackdrop = Services.LumiaBlurHelper.GetCached(thumb);
                                if (cachedBackdrop != null && AppleMusicBackdrop != null)
                                {
                                    AppleMusicBackdrop.Source = cachedBackdrop;
                                }
                                if (cachedFaded != null)
                                {
                                    AppleMusicArtwork.Source = cachedFaded;
                                    if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Collapsed;
                                }
                                else
                                {
                                    var amBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                                    amBmp.DecodePixelWidth = Services.MemoryHelper.IsLowMemoryDevice ? 320 : 480;
                                    string amUrl = GetAppleMusicThumbnail(thumb);
                                    amBmp.UriSource = new Uri(amUrl, UriKind.Absolute);
                                    bool syncFellBack = false;
                                    amBmp.ImageFailed += (s, args) =>
                                    {
                                        try
                                        {
                                            if (!syncFellBack && amUrl.Contains("maxresdefault.jpg"))
                                            {
                                                syncFellBack = true;
                                                amBmp.UriSource = new Uri(amUrl.Replace("maxresdefault.jpg", "hqdefault.jpg"), UriKind.Absolute);
                                            }
                                        }
                                        catch { }
                                    };
                                    AppleMusicArtwork.Source = amBmp;
                                    if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Visible;
                                }
                            }
                            else
                            {
                                AppleMusicArtwork.Source = bigBmp;
                            }
                        }
                        AlbumArtEntranceStoryboard.Begin();
                        NowPlayingMenuDialog.MenuCoverImage.ImageSource = bigBmp;

                        var miniBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                        miniBmp.DecodePixelWidth = isWide ? 150 : 100;
                        miniBmp.UriSource = new Uri(GetSquareThumbnail(thumb), UriKind.Absolute);
                        MiniCoverImage.ImageSource = miniBmp;
                    }
                    catch { }
                }

                if (!string.IsNullOrEmpty(vid))
                {
                    currentTrack = new YouTubeTrack { VideoId = vid, Title = title, ChannelName = artist, ThumbnailUrl = thumb };
                    UpdateAnimatedArtwork();
                    bool isFav = favoriteTracks.Any(t => t.VideoId == vid);
                    try { ApplicationData.Current.LocalSettings.Values["CurrentTrackIsFavorite"] = isFav; } catch { }
                    UpdateHeartButtonsUI(isFav);

                    var ignored = UpdateLyricsAsync(title, artist);
                    UpdateNowPlayingGradient(title, artist, thumb);
                    if (_isAppleMusicStyle)
                    {
                        UpdateAppleMusicCompactHeaders();
                    }

                    if (!isTrackActive && localSettings.ContainsKey("CurrentPosition"))
                    {
                        try
                        {
                            double savedPos = Convert.ToDouble(localSettings["CurrentPosition"]);
                            if (savedPos > 0)
                            {
                                MusicSlider.Value = savedPos;
                                if (AppleMusicSlider != null) AppleMusicSlider.Value = savedPos;
                                var ts = TimeSpan.FromSeconds(savedPos);
                                CurrentTimeText.Text = ts.ToString(@"m\:ss");
                                if (AppleMusicCurrentTime != null) AppleMusicCurrentTime.Text = ts.ToString(@"m\:ss");
                                MiniProgressBar.Value = savedPos;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private async void BackgroundMediaPlayer_MessageReceivedFromBackground(object sender, MediaPlayerDataReceivedEventArgs e)
        {
            try
            {
                if (e == null || e.Data == null) return;

                object liveState;
                if (e.Data.TryGetValue("LiveState", out liveState))
                {
                    _isCurrentLiveCached = liveState is bool && (bool)liveState;
                    _lastLiveCheck = DateTime.UtcNow;
                    if (_isCurrentLiveCached && currentTrack != null && string.IsNullOrEmpty(_currentTrackQualityLabel))
                    {
                        await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                        {
                            try { SetCurrentTrackQuality(currentTrack?.VideoId, "LIVE"); } catch { }
                        });
                    }
                    return;
                }

                if (e.Data.ContainsKey("StreamQuality"))
                {
                    string sq = e.Data["StreamQuality"]?.ToString() ?? "";
                    string sqVid = e.Data.ContainsKey("QualityVid") ? (e.Data["QualityVid"]?.ToString() ?? "") : "";
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Low, () =>
                    {
                        try { SetCurrentTrackQuality(sqVid, sq); } catch { }
                    });
                }

                if (e.Data.ContainsKey("ToastMessage"))
                {
                    string toastText = e.Data["ToastMessage"]?.ToString();
                    if (!string.IsNullOrEmpty(toastText))
                    {
                        await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            try { ShowToast(toastText); } catch { }
                        });
                    }
                }

                if (e.Data.ContainsKey("PoTokenInvalid"))
                {
                    InnerTubeClient.InvalidatePoToken();
                }

                if (e.Data.ContainsKey("ToggleFavorite"))
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
                    {
                        try
                        {
                            bool desired = Convert.ToBoolean(e.Data["ToggleFavorite"]);
                            string vid = e.Data.ContainsKey("VideoId") ? e.Data["VideoId"]?.ToString() : null;
                            if (string.IsNullOrEmpty(vid) && currentTrack != null)
                            {
                                vid = currentTrack.VideoId;
                            }
                            if (!string.IsNullOrEmpty(vid))
                            {
                                await ApplyFavoriteStateAsync(vid, desired, currentTrack?.Title, currentTrack?.ChannelName, currentTrack?.ThumbnailUrl);
                            }
                        }
                        catch { }
                    });
                }

                if (e.Data.ContainsKey("SetShuffleMode"))
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try
                        {
                            var settings = ApplicationData.Current.LocalSettings;
                            bool newState = Convert.ToBoolean(e.Data["SetShuffleMode"]);
                            settings.Values["ShuffleMode"] = newState;
                            UpdateShuffleUI(newState);
                        }
                        catch { }
                    });
                }

                if (e.Data.ContainsKey("SetRepeatMode"))
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try
                        {
                            var settings = ApplicationData.Current.LocalSettings;
                            int newMode = Convert.ToInt32(e.Data["SetRepeatMode"]);
                            settings.Values["RepeatMode"] = newMode;
                            UpdateRepeatUI(newMode);
                        }
                        catch { }
                    });
                }

                if (e.Data.ContainsKey("OlmpStatus"))
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try
                        {
                            bool isRunning = Convert.ToBoolean(e.Data["OlmpStatus"]);
                            UpdateOlmpStatusUI(isRunning);
                        }
                        catch { }
                    });
                }

                if (e.Data.ContainsKey("TrackChanged"))
                {
                    string title = e.Data.ContainsKey("NewTitle") ? (e.Data["NewTitle"]?.ToString() ?? "") : "";
                    string artist = e.Data.ContainsKey("NewArtist") ? (e.Data["NewArtist"]?.ToString() ?? "") : "";
                    string vid = e.Data.ContainsKey("NewVideoId") ? (e.Data["NewVideoId"]?.ToString() ?? "") : "";
                    string thumb = e.Data.ContainsKey("NewThumbnail") ? (e.Data["NewThumbnail"]?.ToString() ?? "") : "";
                    bool isError = e.Data.ContainsKey("IsError") && Convert.ToBoolean(e.Data["IsError"]);
                    string tcQual = e.Data.ContainsKey("Quality") ? (e.Data["Quality"]?.ToString() ?? "") : "";
                    string tcQualVid = e.Data.ContainsKey("QualityVid") ? (e.Data["QualityVid"]?.ToString() ?? vid) : vid;

                    await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        try
                        {
                            if (isError)
                            {
                                StopPlaybackTrackingSession();
                            }
                            else if (!string.IsNullOrEmpty(vid))
                            {
                                OnLastFmTrackStarted(title, artist);
                            }

                            // PlayTrack already showed this song; the audio task reports it again once it starts. Reloading here
                            // replayed the cover entrance, reset the cover size and fetched the lyrics a second time.
                            if (!string.IsNullOrEmpty(vid) && currentTrack != null && currentTrack.VideoId == vid)
                            {
                                if (!isError) StartPlaybackTrackingSession(currentTrack, _activeQueueSourcePlaylistId, false);
                                UpdateQueueActiveState();
                                return;
                            }

                            MiniTitle.Text = title; BigTitle.Text = title;
                            MiniArtist.Text = artist; BigArtist.Text = artist;

                            NowPlayingMenuDialog.MenuTitle.Text = title;
                            NowPlayingMenuDialog.MenuArtist.Text = artist;

                            if (!string.IsNullOrEmpty(thumb))
                            {
                                try
                                {
                                    string finalThumbUrl = GetNowPlayingThumbnail(thumb);
                                    bool isWide = finalThumbUrl.Contains("w540-h304") || finalThumbUrl.Contains("mqdefault");

                                    if (isWide)
                                    {
                                        BigCoverRectangle.Width = 360;
                                        BigCoverRectangle.Height = 202;
                                        BigCoverShadow.Width = 350;
                                        BigCoverShadow.Height = 192;
                                        MiniCoverRectangle.Width = 82;
                                    }
                                    else
                                    {
                                        BigCoverRectangle.Width = 300;
                                        BigCoverRectangle.Height = 300;
                                        BigCoverShadow.Width = 290;
                                        BigCoverShadow.Height = 290;
                                        MiniCoverRectangle.Width = 46;
                                    }

                                    var bigBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                                    int targetW = Services.MemoryHelper.IsLowMemoryDevice ? (isWide ? 360 : 320) : (isWide ? 540 : 480);
                                    bigBmp.DecodePixelWidth = targetW;
                                    bigBmp.ImageOpened += (s, ev) => SizeNowPlayingCover(bigBmp);
                                    bigBmp.UriSource = new Uri(finalThumbUrl, UriKind.Absolute);
                                    BigCoverImage.ImageSource = bigBmp;
                                    if (AppleMusicArtwork != null)
                                    {
                                        if (_isAppleMusicStyle)
                                        {
                                            var cachedFaded = Services.LumiaBlurHelper.GetCachedFaded(thumb);
                                            var cachedBackdrop = Services.LumiaBlurHelper.GetCached(thumb);
                                            if (cachedBackdrop != null && AppleMusicBackdrop != null)
                                            {
                                                AppleMusicBackdrop.Source = cachedBackdrop;
                                            }
                                            if (cachedFaded != null)
                                            {
                                                AppleMusicArtwork.Source = cachedFaded;
                                                if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Collapsed;
                                            }
                                            else
                                            {
                                                var amBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                                                amBmp.DecodePixelWidth = Services.MemoryHelper.IsLowMemoryDevice ? 320 : 480;
                                                string amUrl = GetAppleMusicThumbnail(thumb);
                                                amBmp.UriSource = new Uri(amUrl, UriKind.Absolute);
                                                bool tcFellBack = false;
                                                amBmp.ImageFailed += (s, args) =>
                                                {
                                                    try
                                                    {
                                                        if (!tcFellBack && amUrl.Contains("maxresdefault.jpg"))
                                                        {
                                                            tcFellBack = true;
                                                            amBmp.UriSource = new Uri(amUrl.Replace("maxresdefault.jpg", "hqdefault.jpg"), UriKind.Absolute);
                                                        }
                                                    }
                                                    catch { }
                                                };
                                                AppleMusicArtwork.Source = amBmp;
                                                if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Visible;
                                            }
                                        }
                                        else
                                        {
                                            AppleMusicArtwork.Source = bigBmp;
                                        }
                                    }
                                    AlbumArtEntranceStoryboard.Begin();
                                    NowPlayingMenuDialog.MenuCoverImage.ImageSource = bigBmp;

                                    var miniBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                                    miniBmp.DecodePixelWidth = isWide ? 150 : 100;
                                    miniBmp.UriSource = new Uri(GetSquareThumbnail(thumb), UriKind.Absolute);
                                    MiniCoverImage.ImageSource = miniBmp;
                                }
                                catch { }
                            }

                            if (!string.IsNullOrEmpty(vid))
                            {
                                if (!string.IsNullOrEmpty(tcQual)) SetCurrentTrackQuality(tcQualVid, tcQual);
                                else RefreshCurrentTrackQualityFromSettings(vid);

                                // The queue's own item keeps ChannelId, album, credits and live flag (Go to artist, Song credits need them)
                                currentTrack = currentQueueTracks.FirstOrDefault(t => t.VideoId == vid)
                                    ?? new YouTubeTrack { VideoId = vid, Title = title, ChannelName = artist, ThumbnailUrl = thumb };
                                if (CommentsSheetDialog != null) CommentsSheetDialog.NotifyTrackChanged(currentTrack);
                                if (!isError) StartPlaybackTrackingSession(currentTrack, _activeQueueSourcePlaylistId, false);
                                OnTrackStartedAsHost(currentTrack);
                                UpdateAnimatedArtwork();

                                bool isFav = favoriteTracks.Any(t => t.VideoId == vid);
                                try { ApplicationData.Current.LocalSettings.Values["CurrentTrackIsFavorite"] = isFav; } catch { }
                                UpdateHeartButtonsUI(isFav);

                                var existingHistory = historyTracks.FirstOrDefault(t => t.VideoId == vid);
                                if (existingHistory != null) historyTracks.Remove(existingHistory);
                                historyTracks.Insert(0, currentTrack);
                                if (historyTracks.Count > 50) historyTracks.RemoveAt(historyTracks.Count - 1);
                                var _ = YTMusicWP.Services.DatabaseHelper.AddOrUpdateHistoryAsync(currentTrack);

                                var ignored = UpdateLyricsAsync(title, artist);
                                UpdateNowPlayingGradient(title, artist, thumb);
                                if (_isAppleMusicStyle)
                                {
                                    UpdateAppleMusicCompactHeaders();
                                }
                                int curIdx = FindTrackIndex(currentQueueTracks, currentTrack);
                                var upcoming = curIdx >= 0 ? currentQueueTracks.Skip(curIdx + 1) : currentQueueTracks;
                                YTMusicWP.Services.TileService.UpdateNowPlayingWithQueue(title, artist, thumb, upcoming);
                                UpdateQueueActiveState();
                                TriggerAutoplayIfNearingEndAsync(currentTrack);

                                // Restart marquee if NowPlaying is visible
                                if (NowPlayingView.Visibility == Visibility.Visible)
                                {
                                    var ignored2 = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
                                }
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        // ── Dynamic & Genre-Based Gradient for Now Playing ──
        private Windows.UI.Color _currentGradientColor = Windows.UI.Color.FromArgb(255, 30, 50, 70);
        private static readonly Dictionary<string, Windows.UI.Color> _dominantColorCache = new Dictionary<string, Windows.UI.Color>();
        private static readonly HttpClient _dominantHttpClient = CreateDominantHttpClient();
        private int _gradientSequence = 0;

        private static HttpClient CreateDominantHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            try
            {
                client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
            }
            catch { }
            return client;
        }

        private static string GetDominantColorThumbnailUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            if (url.Contains("googleusercontent.com") || url.Contains("ggpht.com"))
            {
                int eqIdx = url.LastIndexOf("=");
                if (eqIdx > 0)
                    return url.Substring(0, eqIdx) + "=w120-h120-l90-rj";
                return url + "=w120-h120-l90-rj";
            }
            if (url.Contains("ytimg.com") || url.Contains("img.youtube.com"))
            {
                int viIdx = url.IndexOf("/vi/");
                if (viIdx > 0)
                {
                    int endIdx = url.IndexOf("/", viIdx + 4);
                    if (endIdx > 0)
                    {
                        string vidId = url.Substring(viIdx + 4, endIdx - (viIdx + 4));
                        return "https://i.ytimg.com/vi/" + vidId + "/mqdefault.jpg";
                    }
                }
                if (url.Contains("maxresdefault.jpg")) return url.Replace("maxresdefault.jpg", "mqdefault.jpg");
                if (url.Contains("hqdefault.jpg")) return url.Replace("hqdefault.jpg", "mqdefault.jpg");
                if (url.Contains("sddefault.jpg")) return url.Replace("sddefault.jpg", "mqdefault.jpg");
            }
            return url;
        }

        private async Task<Windows.UI.Color?> ExtractDominantColorAsync(string thumbUrl)
        {
            if (string.IsNullOrEmpty(thumbUrl)) return null;
            if (thumbUrl.StartsWith("ms-appx:") || thumbUrl.StartsWith("ms-appdata:")) return null;

            lock (_dominantColorCache)
            {
                Windows.UI.Color cached;
                if (_dominantColorCache.TryGetValue(thumbUrl, out cached))
                    return cached;
            }

            try
            {
                string cleanUrl = GetDominantColorThumbnailUrl(thumbUrl);
                byte[] imgBytes = await _dominantHttpClient.GetByteArrayAsync(cleanUrl);
                if (imgBytes == null || imgBytes.Length == 0) return null;

                using (var inStream = new InMemoryRandomAccessStream())
                {
                    using (var writer = new DataWriter(inStream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(imgBytes);
                        await writer.StoreAsync();
                        await writer.FlushAsync();
                        writer.DetachStream();
                    }
                    inStream.Seek(0);

                    var decoder = await BitmapDecoder.CreateAsync(inStream);
                    var transform = new BitmapTransform
                    {
                        ScaledWidth = 24,
                        ScaledHeight = 24,
                        InterpolationMode = BitmapInterpolationMode.Linear
                    };

                    var pixelData = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Premultiplied,
                        transform,
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.ColorManageToSRgb);

                    byte[] pixels = pixelData.DetachPixelData();
                    if (pixels == null || pixels.Length < 4) return null;

                    var rawColor = ExtractDominantColorFromPixels(pixels, 4);
                    var resultColor = AdjustAmbientColor(rawColor);
                    lock (_dominantColorCache)
                    {
                        if (_dominantColorCache.Count > 60) _dominantColorCache.Clear();
                        _dominantColorCache[thumbUrl] = resultColor;
                    }
                    return resultColor;
                }
            }
            catch { }

            return null;
        }

        internal static Windows.UI.Color LerpColor(Windows.UI.Color from, Windows.UI.Color to, double t)
        {
            return Windows.UI.Color.FromArgb(255,
                (byte)(from.R + (to.R - from.R) * t),
                (byte)(from.G + (to.G - from.G) * t),
                (byte)(from.B + (to.B - from.B) * t));
        }

        private static Windows.UI.Color ExtractDominantColorFromPixels(byte[] pixels, int step)
        {
            if (pixels == null || pixels.Length < 4) return Windows.UI.Color.FromArgb(255, 30, 50, 70);

            int[] binCount = new int[12];
            long[] binR = new long[12];
            long[] binG = new long[12];
            long[] binB = new long[12];
            double[] binSat = new double[12];
            double[] binLum = new double[12];

            long allTotalR = 0, allTotalG = 0, allTotalB = 0;
            int allOpaqueCount = 0;

            for (int i = 0; i < pixels.Length; i += step)
            {
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];

                if (a < 128) continue;

                allTotalR += r;
                allTotalG += g;
                allTotalB += b;
                allOpaqueCount++;

                // Perceived luminance [15, 245]
                double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                if (lum < 15 || lum > 245) continue;

                double max = Math.Max(r, Math.Max(g, b));
                double min = Math.Min(r, Math.Min(g, b));
                double delta = max - min;
                double sat = (max == 0) ? 0 : delta / max;

                if (sat < 0.15) continue; // Skip grayish / low-saturation pixels

                // Fast Hue calculation: 0..360 mapped to 12 bins (30 deg each)
                double hue = 0.0;
                if (delta > 0)
                {
                    if (max == r)
                    {
                        hue = (double)(g - b) / delta;
                        if (hue < 0) hue += 6.0;
                    }
                    else if (max == g)
                    {
                        hue = ((double)(b - r) / delta) + 2.0;
                    }
                    else
                    {
                        hue = ((double)(r - g) / delta) + 4.0;
                    }
                    hue *= 60.0;
                }

                int bin = ((int)(hue / 30.0)) % 12;
                binCount[bin]++;
                binR[bin] += r;
                binG[bin] += g;
                binB[bin] += b;
                binSat[bin] += sat;
                binLum[bin] += lum;
            }

            double bestScore = -1.0;
            byte bestR = 30, bestG = 50, bestB = 70;

            for (int i = 0; i < 12; i++)
            {
                if (binCount[i] > 0)
                {
                    double avgSat = binSat[i] / binCount[i];
                    double avgLum = binLum[i] / binCount[i];
                    double lumDist = Math.Abs(avgLum - 110.0) / 110.0;

                    // Score: Math.Sqrt(binCount) balances cluster population with color vibrancy
                    // preventing tiny 1-2 pixel accent anomalies from hijacking the dominant palette.
                    double score = Math.Sqrt(binCount[i]) * ((avgSat * 2.0) + (1.0 - lumDist));
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestR = (byte)(binR[i] / binCount[i]);
                        bestG = (byte)(binG[i] / binCount[i]);
                        bestB = (byte)(binB[i] / binCount[i]);
                    }
                }
            }

            if (bestScore <= 0 && allOpaqueCount > 0)
            {
                // Fallback: average color of all opaque pixels (e.g. monochrome / black & white artwork)
                bestR = (byte)(allTotalR / allOpaqueCount);
                bestG = (byte)(allTotalG / allOpaqueCount);
                bestB = (byte)(allTotalB / allOpaqueCount);
            }

            return Windows.UI.Color.FromArgb(255, bestR, bestG, bestB);
        }

        private static Windows.UI.Color ExtractDominantColorFromBitmap(Windows.UI.Xaml.Media.Imaging.WriteableBitmap bitmap)
        {
            if (bitmap == null) return Windows.UI.Color.FromArgb(255, 30, 50, 70);

            try
            {
                int w = bitmap.PixelWidth;
                int h = bitmap.PixelHeight;
                int len = w * h * 4;
                byte[] pixels = new byte[len];
                using (var stream = bitmap.PixelBuffer.AsStream())
                {
                    stream.Read(pixels, 0, len);
                }

                return ExtractDominantColorFromPixels(pixels, 8); // sample every 2nd pixel for speed
            }
            catch { }

            return Windows.UI.Color.FromArgb(255, 30, 50, 70);
        }

        private static async Task<byte[]> DownloadArtworkBytesAsync(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;

            // Google CDN images (YouTube Music albums, singles, artist covers)
            if (url.Contains("googleusercontent.com") || url.Contains("ggpht.com"))
            {
                string cdnUrl = GetAppleMusicThumbnail(url);
                try
                {
                    return await _dominantHttpClient.GetByteArrayAsync(cdnUrl);
                }
                catch
                {
                    try
                    {
                        return await _dominantHttpClient.GetByteArrayAsync(url);
                    }
                    catch
                    {
                        return null;
                    }
                }
            }

            // YouTube CDN video thumbnails: skip maxresdefault (1280x720) on 512MB phones to prevent decode spikes
            if (url.Contains("ytimg.com") || url.Contains("img.youtube.com"))
            {
                string vidId = ExtractYouTubeVideoId(url);
                if (!string.IsNullOrEmpty(vidId))
                {
                    string[] candidates = Services.MemoryHelper.IsLowMemoryDevice
                        ? new[]
                        {
                            "https://i.ytimg.com/vi/" + vidId + "/hqdefault.jpg",
                            "https://i.ytimg.com/vi/" + vidId + "/mqdefault.jpg"
                        }
                        : new[]
                        {
                            "https://i.ytimg.com/vi/" + vidId + "/maxresdefault.jpg",
                            "https://i.ytimg.com/vi/" + vidId + "/sddefault.jpg",
                            "https://i.ytimg.com/vi/" + vidId + "/hqdefault.jpg"
                        };

                    for (int i = 0; i < candidates.Length; i++)
                    {
                        try
                        {
                            using (var resp = await _dominantHttpClient.GetAsync(candidates[i]))
                            {
                                if (resp.IsSuccessStatusCode)
                                {
                                    return await resp.Content.ReadAsByteArrayAsync();
                                }
                            }
                        }
                        catch { }
                    }
                }
            }

            // Generic fallback
            try
            {
                return await _dominantHttpClient.GetByteArrayAsync(url);
            }
            catch
            {
                return null;
            }
        }

        private int _appleMusicBackdropSeq = 0;

        private async Task UpdateAppleMusicBackdropAsync(string thumbnailUrl, Windows.UI.Color seedColor)
        {
            if (string.IsNullOrEmpty(thumbnailUrl)) return;

            int currentSeq = ++_appleMusicBackdropSeq;

            var black = Windows.UI.Colors.Black;
            if (AppleMusicGradTop != null) AppleMusicGradTop.Color = LerpColor(seedColor, black, 0.15);
            if (AppleMusicGradMid != null) AppleMusicGradMid.Color = LerpColor(seedColor, black, 0.50);
            if (AppleMusicGradBot != null) AppleMusicGradBot.Color = Windows.UI.Color.FromArgb(255, 13, 13, 13);
            if (AppleMusicArtFadeBot != null) AppleMusicArtFadeBot.Color = LerpColor(seedColor, black, 0.50);
            if (AppleMusicArtFadeMid != null)
            {
                var midFade = LerpColor(seedColor, black, 0.50);
                AppleMusicArtFadeMid.Color = Windows.UI.Color.FromArgb(100, midFade.R, midFade.G, midFade.B);
            }
            UpdateLyricsFadeColors(seedColor);

            var cached = Services.LumiaBlurHelper.GetCached(thumbnailUrl);
            var cachedFaded = Services.LumiaBlurHelper.GetCachedFaded(thumbnailUrl);
            float cachedTopLum;
            var cachedMesh = Services.LumiaBlurHelper.GetCachedMesh(thumbnailUrl, out cachedTopLum);
            if (cached != null && cachedMesh != null)
            {
                if (AppleMusicBackdrop != null) AppleMusicBackdrop.Source = cached;
                if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Source = cachedMesh;
                ApplyAppleMusicTopLuminance(cachedTopLum);
                UpdateAppleMusicBackdropLayers();
                if (cachedFaded != null && AppleMusicArtwork != null)
                {
                    AppleMusicArtwork.Source = cachedFaded;
                    if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Collapsed;
                }
                Windows.UI.Color cachedColor;
                bool hasColor = false;
                lock (_dominantColorCache)
                {
                    hasColor = _dominantColorCache.TryGetValue(thumbnailUrl, out cachedColor);
                }
                if (!hasColor)
                {
                    cachedColor = ExtractDominantColorFromBitmap(cached);
                    lock (_dominantColorCache)
                    {
                        _dominantColorCache[thumbnailUrl] = cachedColor;
                        string norm = GetAppleMusicThumbnail(thumbnailUrl);
                        if (!string.IsNullOrEmpty(norm)) _dominantColorCache[norm] = cachedColor;
                    }
                }
                _currentGradientColor = cachedColor;
                AnimateGradientTo(cachedColor);
                PrecacheNextTrackArtwork();
                return;
            }

            try
            {
                var bytes = await DownloadArtworkBytesAsync(thumbnailUrl);
                if (currentSeq != _appleMusicBackdropSeq) return;

                if (bytes != null && bytes.Length > 0)
                {
                    int blurW = Services.MemoryHelper.IsLowMemoryDevice ? 24 : 32;
                    int blurH = Services.MemoryHelper.IsLowMemoryDevice ? 40 : 54;
                    int blurKernel = Services.MemoryHelper.IsLowMemoryDevice ? 80 : 100;
                    WriteableBitmap blurred = cached;
                    if (blurred == null)
                    {
                        using (var blurStream = new System.IO.MemoryStream(bytes))
                        {
                            blurred = await Services.LumiaBlurHelper.RenderBlurredAsync(blurStream, blurW, blurH, blurKernel);
                        }
                        if (currentSeq != _appleMusicBackdropSeq) return;
                        Services.LumiaBlurHelper.PutCache(thumbnailUrl, blurred);
                        if (AppleMusicBackdrop != null) AppleMusicBackdrop.Source = blurred;

                        var extractedColor = ExtractDominantColorFromBitmap(blurred);
                        _currentGradientColor = extractedColor;
                        lock (_dominantColorCache)
                        {
                            _dominantColorCache[thumbnailUrl] = extractedColor;
                            string norm = GetAppleMusicThumbnail(thumbnailUrl);
                            if (!string.IsNullOrEmpty(norm)) _dominantColorCache[norm] = extractedColor;
                        }
                        AnimateGradientTo(extractedColor);
                    }

                    if (cachedMesh == null)
                    {
                        using (var meshStream = new System.IO.MemoryStream(bytes))
                        {
                            var meshRes = await Services.LumiaBlurHelper.RenderMeshBackdropAsync(meshStream, thumbnailUrl.GetHashCode());
                            if (currentSeq != _appleMusicBackdropSeq) return;
                            if (meshRes != null && meshRes.Bitmap != null)
                            {
                                Services.LumiaBlurHelper.PutCachedMesh(thumbnailUrl, meshRes.Bitmap, meshRes.TopLuminance);
                                if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Source = meshRes.Bitmap;
                                ApplyAppleMusicTopLuminance(meshRes.TopLuminance);
                                UpdateAppleMusicBackdropLayers();
                            }
                        }
                    }
                    else
                    {
                        if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Source = cachedMesh;
                        ApplyAppleMusicTopLuminance(cachedTopLum);
                        UpdateAppleMusicBackdropLayers();
                    }

                    WriteableBitmap faded = cachedFaded;
                    if (faded == null)
                    {
                        int targetFadeSize = AppleMusicFadeSize;
                        int fadeHeight = AppleMusicFadeHeight;
                        int fadeEndY = GetArtworkFadeEndY(targetFadeSize);
                        using (var fadeStream = new System.IO.MemoryStream(bytes))
                        {
                            faded = await Services.LumiaBlurHelper.RenderFadedArtworkAsync(fadeStream, targetFadeSize, targetFadeSize, fadeHeight, fadeEndY);
                        }
                        if (currentSeq != _appleMusicBackdropSeq) return;
                        Services.LumiaBlurHelper.PutCachedFaded(thumbnailUrl, faded);
                    }

                    if (AppleMusicArtwork != null && faded != null)
                    {
                        AppleMusicArtwork.Source = faded;
                    }
                    if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Collapsed;

                    PrecacheNextTrackArtwork();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[AppleMusicBackdrop] Render error: " + ex.Message);
            }
        }

        private void PrecacheNextTrackArtwork()
        {
            if (Services.MemoryHelper.IsLowMemoryDevice) return; // Skip precaching on 512MB RAM to conserve memory and network
            if (!_isAppleMusicStyle || currentTrack == null || currentQueueTracks == null || currentQueueTracks.Count == 0) return;
            try
            {
                int curIdx = -1;
                for (int i = 0; i < currentQueueTracks.Count; i++)
                {
                    if (currentQueueTracks[i].VideoId == currentTrack.VideoId)
                    {
                        curIdx = i;
                        break;
                    }
                }
                if (curIdx >= 0 && curIdx + 1 < currentQueueTracks.Count)
                {
                    var nextTrack = currentQueueTracks[curIdx + 1];
                    if (nextTrack != null && !string.IsNullOrEmpty(nextTrack.ThumbnailUrl))
                    {
                        string nextThumb = nextTrack.ThumbnailUrl;
                        if (Services.LumiaBlurHelper.GetCachedFaded(nextThumb) == null)
                        {
                            var ignored = PrecacheArtworkAsync(nextThumb);
                        }
                    }
                }
            }
            catch { }
        }

        private async Task PrecacheArtworkAsync(string thumbUrl)
        {
            try
            {
                var bytes = await DownloadArtworkBytesAsync(thumbUrl);
                if (bytes != null && bytes.Length > 0)
                {
                    await Dispatcher.RunAsync(CoreDispatcherPriority.Low, async () =>
                    {
                        try
                        {
                            if (Services.LumiaBlurHelper.GetCachedFaded(thumbUrl) != null) return;
                            int blurW = Services.MemoryHelper.IsLowMemoryDevice ? 24 : 32;
                            int blurH = Services.MemoryHelper.IsLowMemoryDevice ? 40 : 54;
                            int blurKernel = Services.MemoryHelper.IsLowMemoryDevice ? 80 : 100;
                            using (var blurStream = new System.IO.MemoryStream(bytes))
                            {
                                var blurred = await Services.LumiaBlurHelper.RenderBlurredAsync(blurStream, blurW, blurH, blurKernel);
                                Services.LumiaBlurHelper.PutCache(thumbUrl, blurred);
                            }

                            using (var meshStream = new System.IO.MemoryStream(bytes))
                            {
                                var meshRes = await Services.LumiaBlurHelper.RenderMeshBackdropAsync(meshStream, thumbUrl.GetHashCode());
                                if (meshRes != null && meshRes.Bitmap != null)
                                    Services.LumiaBlurHelper.PutCachedMesh(thumbUrl, meshRes.Bitmap, meshRes.TopLuminance);
                            }

                            int targetFadeSize = AppleMusicFadeSize;
                            int fadeHeight = AppleMusicFadeHeight;
                            int fadeEndY = GetArtworkFadeEndY(targetFadeSize);
                            using (var fadeStream = new System.IO.MemoryStream(bytes))
                            {
                                var faded = await Services.LumiaBlurHelper.RenderFadedArtworkAsync(fadeStream, targetFadeSize, targetFadeSize, fadeHeight, fadeEndY);
                                Services.LumiaBlurHelper.PutCachedFaded(thumbUrl, faded);
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        private static Windows.UI.Color AdjustAmbientColor(Windows.UI.Color c)
        {
            double r = c.R, g = c.G, b = c.B;

            // 1. Clamp maximum channel to avoid harsh neon/blinding glare
            double maxChannel = Math.Max(r, Math.Max(g, b));
            if (maxChannel > 140.0)
            {
                double scale = 140.0 / maxChannel;
                r *= scale;
                g *= scale;
                b *= scale;
            }

            // 2. Clamp perceived luminance (Rec. 601) to dark-mode ambient range [35, 65]
            double lum = 0.299 * r + 0.587 * g + 0.114 * b;
            if (lum > 65.0)
            {
                double scale = 65.0 / lum;
                r *= scale;
                g *= scale;
                b *= scale;
            }
            else if (lum < 35.0)
            {
                double scale = 35.0 / Math.Max(lum, 1.0);
                r = Math.Min(255.0, r * scale);
                g = Math.Min(255.0, g * scale);
                b = Math.Min(255.0, b * scale);
            }

            return Windows.UI.Color.FromArgb(255, (byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b));
        }

        private static Windows.UI.Color CalculateLyricsBottomFadeColor(Windows.UI.Color targetColor)
        {
            // NowPlayingGradient has:
            // - Top (Offset 0.0): targetColor
            // - Mid (Offset 0.55): midColor = targetColor * 0.35
            // - Bottom (Offset 1.0): #0D0D0D (RGB: 13, 13, 13)
            // The lyrics list bottom boundary sits at ~69% of the screen height (offset 0.69).
            // Between offset 0.55 and 1.0:
            // t = (0.69 - 0.55) / (1.0 - 0.55) = 0.14 / 0.45 ≈ 0.31
            // Therefore: 69% weight of midColor + 31% weight of #0D0D0D.
            double midR = targetColor.R * 0.35;
            double midG = targetColor.G * 0.35;
            double midB = targetColor.B * 0.35;

            byte fadeR = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(midR * 0.69 + 13.0 * 0.31)));
            byte fadeG = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(midG * 0.69 + 13.0 * 0.31)));
            byte fadeB = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(midB * 0.69 + 13.0 * 0.31)));

            return Windows.UI.Color.FromArgb(255, fadeR, fadeG, fadeB);
        }

        private static Windows.UI.Color CalculateLyricsBottomFadeTransparent(Windows.UI.Color fadeColor)
        {
            return Windows.UI.Color.FromArgb(0, fadeColor.R, fadeColor.G, fadeColor.B);
        }

        private void UpdateLyricsFadeColors(Windows.UI.Color seedColor)
        {
            if (LyricsBottomFadeRect != null)
                LyricsBottomFadeRect.Visibility = _isAppleMusicStyle ? Visibility.Collapsed : Visibility.Visible;

            if (_isAppleMusicStyle) return;

            if (LyricsFadeBottomStop0 == null) return;
            var fadeColor = CalculateLyricsBottomFadeColor(seedColor);
            LyricsFadeBottomStop0.Color = fadeColor;
            if (LyricsFadeBottomStop1 != null)
                LyricsFadeBottomStop1.Color = CalculateLyricsBottomFadeTransparent(fadeColor);
        }

        // [PERF] Instant direct assignment — eliminates CPU-bound dependent ColorAnimation lag on WP8.1
        private void AnimateGradientTo(Windows.UI.Color targetColor)
        {
            if (_isAppleMusicStyle)
            {
                _currentGradientColor = targetColor;
                var black = Windows.UI.Colors.Black;
                if (AppleMusicGradTop != null) AppleMusicGradTop.Color = LerpColor(targetColor, black, 0.15);
                if (AppleMusicGradMid != null) AppleMusicGradMid.Color = LerpColor(targetColor, black, 0.50);
                if (AppleMusicGradBot != null) AppleMusicGradBot.Color = Windows.UI.Color.FromArgb(255, 13, 13, 13);
                if (AppleMusicArtFadeBot != null) AppleMusicArtFadeBot.Color = LerpColor(targetColor, black, 0.50);
                if (AppleMusicArtFadeMid != null)
                {
                    var midFade = LerpColor(targetColor, black, 0.50);
                    AppleMusicArtFadeMid.Color = Windows.UI.Color.FromArgb(100, midFade.R, midFade.G, midFade.B);
                }

                UpdateLyricsFadeColors(targetColor);
                // The backdrop / wash behind the animated artwork changed: repaint its fade to match
                if (_artworkFade != null && _artworkFade.Opacity > 0) UpdateArtworkFade();

                UpdateDockActiveState(NowPlayingPivot != null && NowPlayingPivot.SelectedIndex > 0 ? NowPlayingPivot.SelectedIndex : -1);
                UpdateAppleMusicQueuePillsUI();

                bool isVisible = (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible);
                if (isVisible) UpdateStatusBarColor(true);
                return;
            }

            targetColor = AdjustAmbientColor(targetColor);
            _currentGradientColor = targetColor;

            var midColor = Windows.UI.Color.FromArgb(
                255,
                (byte)(targetColor.R * 0.35),
                (byte)(targetColor.G * 0.35),
                (byte)(targetColor.B * 0.35));

            if (NowPlayingGradientTop != null) NowPlayingGradientTop.Color = targetColor;
            if (NowPlayingGradientMid != null) NowPlayingGradientMid.Color = midColor;
            UpdateArtworkCornerColors();
            UpdateLyricsFadeColors(targetColor);
            if (FullscreenLyricsGradientTop != null) FullscreenLyricsGradientTop.Color = targetColor;
            if (FullscreenLyricsGradientMid != null) FullscreenLyricsGradientMid.Color = midColor;

            bool isNowPlayingVisible = (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible)
                                    || (FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible);
            if (isNowPlayingVisible)
            {
                UpdateStatusBarColor(true);
            }
        }

        private void UpdateStatusBarColor(bool isNowPlaying, bool animate = true, int durationMs = 350)
        {
            if (!Dispatcher.HasThreadAccess)
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => UpdateStatusBarColor(isNowPlaying, animate, durationMs));
                return;
            }

            try
            {
                Windows.UI.ViewManagement.ApplicationView.GetForCurrentView().SetDesiredBoundsMode(
                    Windows.UI.ViewManagement.ApplicationViewBoundsMode.UseCoreWindow);
                var statusBar = Windows.UI.ViewManagement.StatusBar.GetForCurrentView();
                if (statusBar != null)
                {
                    statusBar.BackgroundOpacity = 0.0;
                    statusBar.ForegroundColor = Windows.UI.Colors.White;
                }
            }
            catch { }
        }

        private void UpdateNowPlayingGradient(string title, string artist, string thumbUrl = null)
        {
            int currentSeq = ++_gradientSequence;

            // If cached dominant color exists for this thumbnail, use it directly
            if (!string.IsNullOrEmpty(thumbUrl))
            {
                lock (_dominantColorCache)
                {
                    Windows.UI.Color cached;
                    if (_dominantColorCache.TryGetValue(thumbUrl, out cached))
                    {
                        AnimateGradientTo(cached);
                        if (_isAppleMusicStyle)
                        {
                            var ignored = UpdateAppleMusicBackdropAsync(thumbUrl, cached);
                        }
                        return;
                    }
                }
            }

            // Fallback: Detect genre from title/artist keywords → Spotify-like gradient colors
            string combined = ((title ?? "") + " " + (artist ?? "")).ToLowerInvariant();
            Windows.UI.Color topColor;

            if (combined.Contains("kpop") || combined.Contains("k-pop") || combined.Contains("bts") || combined.Contains("blackpink") || combined.Contains("twice"))
                topColor = Windows.UI.Color.FromArgb(255, 180, 80, 200);   // Purple-pink
            else if (combined.Contains("jpop") || combined.Contains("j-pop") || combined.Contains("anime"))
                topColor = Windows.UI.Color.FromArgb(255, 225, 17, 140);   // Hot pink
            else if (combined.Contains("lofi") || combined.Contains("chill") || combined.Contains("jazz"))
                topColor = Windows.UI.Color.FromArgb(255, 40, 100, 120);   // Teal
            else if (combined.Contains("edm") || combined.Contains("electronic") || combined.Contains("house") || combined.Contains("dance") || combined.Contains("remix") || combined.Contains("club") || combined.Contains("bass"))
                topColor = Windows.UI.Color.FromArgb(255, 80, 155, 245);   // Electric blue
            else if (combined.Contains("hip hop") || combined.Contains("rap") || combined.Contains("trap"))
                topColor = Windows.UI.Color.FromArgb(255, 140, 25, 50);    // Dark red
            else if (combined.Contains("rock") || combined.Contains("metal") || combined.Contains("punk"))
                topColor = Windows.UI.Color.FromArgb(255, 80, 60, 60);     // Dark brown
            else if (combined.Contains("pop") || combined.Contains("hit") || combined.Contains("top"))
                topColor = Windows.UI.Color.FromArgb(255, 29, 185, 84);    // Spotify green
            else if (combined.Contains("indie") || combined.Contains("alternative"))
                topColor = Windows.UI.Color.FromArgb(255, 180, 156, 200);  // Soft lavender
            else if (combined.Contains("classical") || combined.Contains("piano") || combined.Contains("orchestra"))
                topColor = Windows.UI.Color.FromArgb(255, 50, 50, 100);    // Deep navy
            else if (combined.Contains("latin") || combined.Contains("reggaeton") || combined.Contains("salsa"))
                topColor = Windows.UI.Color.FromArgb(255, 225, 20, 41);    // Vibrant red
            else if (combined.Contains("phonk") || combined.Contains("drift"))
                topColor = Windows.UI.Color.FromArgb(255, 100, 20, 80);    // Deep magenta
            else if (combined.Contains("r&b") || combined.Contains("soul") || combined.Contains("rnb"))
                topColor = Windows.UI.Color.FromArgb(255, 80, 55, 80);     // Plum
            else
                topColor = Windows.UI.Color.FromArgb(255, 30, 50, 70);     // Default dark blue-gray

            // Immediate zero-latency transition to genre preview color
            AnimateGradientTo(topColor);

            if (_isAppleMusicStyle && !string.IsNullOrEmpty(thumbUrl))
            {
                // UpdateAppleMusicBackdropAsync downloads the artwork once and extracts + caches the dominant color itself.
                var ignoredBg = UpdateAppleMusicBackdropAsync(thumbUrl, topColor);
            }
            else if (!string.IsNullOrEmpty(thumbUrl))
            {
                // Default style: asynchronously extract true dominant color from album artwork in background
                Task.Run(async () =>
                {
                    var color = await ExtractDominantColorAsync(thumbUrl);
                    if (color.HasValue)
                    {
                        await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                        {
                            if (currentSeq != _gradientSequence) return;
                            AnimateGradientTo(color.Value);
                        });
                    }
                });
            }
        }


        // ═══════════════════════════════════════════════════════
        // Lyrics animation helpers
        // WP8.1: Reuse dedicated Storyboard & Animation objects per animation channel
        // to avoid GC churn and UI stutters on 512MB devices.
        // ═══════════════════════════════════════════════════════
        private static readonly Duration _dur400 = new Duration(TimeSpan.FromMilliseconds(400));
        private static readonly Duration _dur450 = new Duration(TimeSpan.FromMilliseconds(450));
        private static readonly Duration _dur500 = new Duration(TimeSpan.FromMilliseconds(500));

        private Windows.UI.Xaml.Media.Animation.Storyboard _lyricOutSb;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricOutOpAnim;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricOutSxAnim;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricOutSyAnim;

        private Windows.UI.Xaml.Media.Animation.Storyboard _miniLyricMarqueeStoryboard;

        private void ClearMiniLyric()
        {
            MiniLyricText.Text = "";
            MiniLyricText2.Text = "";
            MiniLyricText2.Visibility = Visibility.Collapsed;
            if (_miniLyricMarqueeStoryboard != null)
            {
                _miniLyricMarqueeStoryboard.Stop();
                _miniLyricMarqueeStoryboard = null;
            }
            MiniLyricTranslate.X = 0;
        }

        private string _currentTrackQualityVid = "";
        private string _currentTrackQualityLabel = "";

        private static string InferLocalAudioQuality(string vidId)
        {
            if (string.IsNullOrEmpty(vidId)) return "";
            string lower = vidId.ToLowerInvariant();
            if (lower.EndsWith(".m4a") || lower.EndsWith(".aac")) return "AAC";
            if (lower.EndsWith(".mp3")) return "MP3";
            if (lower.EndsWith(".flac")) return "FLAC";
            if (lower.EndsWith(".wav")) return "WAV";
            return "";
        }

        private void SetCurrentTrackQuality(string vidId, string label)
        {
            if (currentTrack != null && !string.IsNullOrEmpty(vidId) && currentTrack.VideoId != vidId) return;
            _currentTrackQualityVid = vidId ?? "";
            _currentTrackQualityLabel = label ?? "";
            try
            {
                var ls = ApplicationData.Current.LocalSettings.Values;
                ls["CurrentTrackQualityVid"] = _currentTrackQualityVid;
                ls["CurrentTrackQuality"] = _currentTrackQualityLabel;
            }
            catch { }
            UpdateAppleMusicQualityUI();
        }

        private void RefreshCurrentTrackQualityFromSettings(string vidId)
        {
            try
            {
                var ls = ApplicationData.Current.LocalSettings.Values;
                string sVid = ls.ContainsKey("CurrentTrackQualityVid") ? (ls["CurrentTrackQualityVid"] as string ?? "") : "";
                string sQual = ls.ContainsKey("CurrentTrackQuality") ? (ls["CurrentTrackQuality"] as string ?? "") : "";
                if (!string.IsNullOrEmpty(vidId) && sVid == vidId)
                {
                    _currentTrackQualityVid = sVid;
                    _currentTrackQualityLabel = sQual;
                }
                else
                {
                    _currentTrackQualityVid = vidId ?? "";
                    _currentTrackQualityLabel = InferLocalAudioQuality(vidId);
                }
            }
            catch
            {
                _currentTrackQualityLabel = "";
            }
            UpdateAppleMusicQualityUI();
        }

        private void UpdateAppleMusicQualityUI()
        {
            if (AppleMusicQualityPanel == null || AppleMusicQualityText == null) return;
            if (!_isAppleMusicStyle || string.IsNullOrWhiteSpace(_currentTrackQualityLabel))
            {
                AppleMusicQualityPanel.Visibility = Visibility.Collapsed;
                return;
            }
            AppleMusicQualityText.Text = _currentTrackQualityLabel;
            AppleMusicQualityPanel.Visibility = Visibility.Visible;
        }

        private void ApplyAppleMusicTopLuminance(float topLuminance)
        {
            if (AppleMusicTopScrimRect == null) return;
            double cl = topLuminance < 0f ? 0.0 : (topLuminance > 1f ? 1.0 : topLuminance);
            AppleMusicTopScrimRect.Opacity = 0.16 + (0.65 - 0.16) * cl;
        }

        private Windows.UI.Xaml.Media.Animation.Storyboard _meshLayerSb;

        private void UpdateAppleMusicBackdropLayers()
        {
            if (AppleMusicMeshBackdrop == null || AppleMusicWash == null) return;
            if (!_isAppleMusicStyle)
            {
                AppleMusicMeshBackdrop.Visibility = Visibility.Collapsed;
                return;
            }
            bool showMesh = (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0) && AppleMusicMeshBackdrop.Source != null;
            AppleMusicMeshBackdrop.Visibility = Visibility.Visible;

            if (_meshLayerSb != null) { try { _meshLayerSb.Stop(); } catch { } _meshLayerSb = null; }
            var sb = new Windows.UI.Xaml.Media.Animation.Storyboard();
            var dur = new Duration(TimeSpan.FromMilliseconds(260));
            var meshAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = showMesh ? 1.0 : 0.0,
                Duration = dur
            };
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(meshAnim, AppleMusicMeshBackdrop);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(meshAnim, "Opacity");
            sb.Children.Add(meshAnim);
            _meshLayerSb = sb;
            sb.Begin();

            if (_artworkFade != null && _artworkFade.Opacity > 0)
            {
                var ignored = Dispatcher.RunAsync(CoreDispatcherPriority.Low, UpdateArtworkFade);
            }
        }

        public void ForceUpdateLyricUI(int oldIndex = -1)
        {
            if (currentLyricIndex < 0 || currentLyricIndex >= currentLyrics.Count) return;
            
            bool isFullscreen = FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible;
            int pivotIndex = NowPlayingPivot != null ? NowPlayingPivot.SelectedIndex : -1;
            bool isLyricsUIVisible = isFullscreen || (pivotIndex == 1 && LyricsListView != null && LyricsListView.Visibility == Visibility.Visible);
            bool isMainScreenVisible = (!isFullscreen && pivotIndex == 0);
            
            if (isLyricsUIVisible)
            {
                var targetListView = isFullscreen ? FullscreenLyricsListView : LyricsListView;

                TimeSpan currentPos = TimeSpan.Zero;
                try
                {
                    if (_lastSeekTimestamp != DateTime.MinValue && (DateTime.UtcNow - _lastSeekTimestamp).TotalMilliseconds < 1500)
                    {
                        currentPos = _lastSeekTarget;
                    }
                    else if (_appMediaPlayer != null)
                    {
                        currentPos = _appMediaPlayer.Position;
                    }
                }
                catch { }
                TimeSpan effPos = ApplyLyricsOffset(currentPos);
                // Lines sung together with the new current one (duet, background vocals) — also after a seek
                RefreshLitLines(effPos);
                bool oldStillLit = oldIndex != currentLyricIndex && IsLyricLineLit(oldIndex);

                UpdateLyricsVisualState(oldIndex);

                if (oldIndex >= 0 && oldIndex < currentLyrics.Count && oldIndex != currentLyricIndex)
                {
                    ResetWordInlines(oldIndex, isFullscreen);
                }
                UpdateActiveLineWordProgress(effPos, isFullscreen);

                if (!_isAppleMusicStyle && !isFullscreen)
                {
                    // Defensive sweep: every other realized container gets its resting scale/opacity: full for a line still
                    // being sung with the current one, inactive otherwise
                    for (int i = 0; i < currentLyrics.Count; i++)
                    {
                        if (i == currentLyricIndex || (oldIndex >= 0 && i == oldIndex)) continue;
                        var container = targetListView.ContainerFromIndex(i) as FrameworkElement;
                        if (container == null) continue;

                        bool lit = IsLyricLineLit(i);
                        double scale = lit ? 1.0 : 0.85;
                        var st = EnsureLyricScale(container, i, scale);
                        if (st.ScaleX != scale || st.ScaleY != scale)
                        {
                            st.ScaleX = scale;
                            st.ScaleY = scale;
                        }
                        double opacity = lit ? 1.0 : 0.5;
                        if (container.Opacity != opacity) container.Opacity = opacity;
                    }

                    // Animate OLD lyric (a line still being sung keeps its full size)
                    if (oldIndex >= 0 && oldIndex < currentLyrics.Count && oldIndex != currentLyricIndex && !oldStillLit)
                    {
                        var oldContainer = targetListView.ContainerFromIndex(oldIndex) as FrameworkElement;
                        if (oldContainer != null)
                        {
                            var oldScale = EnsureLyricScale(oldContainer, oldIndex, 1.0);
                            AnimateLyricOut(oldContainer, oldScale);
                        }
                    }

                    // Animate NEW lyric
                    var newContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                    if (newContainer != null)
                    {
                        var scaleTransform = EnsureLyricScale(newContainer, currentLyricIndex, 0.85);
                        scaleTransform.ScaleX = 0.85;
                        scaleTransform.ScaleY = 0.85;
                        newContainer.Opacity = 0.5;
                        AnimateLyricIn(newContainer, scaleTransform);
                    }
                }
                else if (isFullscreen)
                {
                    if (oldIndex >= 0 && oldIndex < currentLyrics.Count && oldIndex != currentLyricIndex && !oldStillLit)
                    {
                        var oldContainer = targetListView.ContainerFromIndex(oldIndex) as FrameworkElement;
                        if (oldContainer != null) AnimateOpacity(oldContainer, 0.5);
                    }
                    var fsContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                    if (fsContainer != null) AnimateOpacity(fsContainer, 1.0);
                    for (int n = 0; n < _litLyricLines.Count; n++)
                    {
                        var litContainer = targetListView.ContainerFromIndex(_litLyricLines[n]) as FrameworkElement;
                        if (litContainer != null && litContainer.Opacity < 1.0) AnimateOpacity(litContainer, 1.0);
                    }
                }
                else if (_isAppleMusicStyle && !isFullscreen)
                {
                    if (_lyricInSb != null) _lyricInSb.Stop();
                    if (_lyricOutSb != null) _lyricOutSb.Stop();
                    _lastInContainer = null;
                    _lastInScale = null;
                    _lastOutContainer = null;
                    _lastOutScale = null;

                    for (int i = 0; i < currentLyrics.Count; i++)
                    {
                        var container = targetListView.ContainerFromIndex(i) as FrameworkElement;
                        if (container == null) continue;
                        if (container.RenderTransform is Windows.UI.Xaml.Media.ScaleTransform) container.RenderTransform = null;
                        if (container.Opacity != 1.0) container.Opacity = 1.0;
                    }
                }
                
                ScrollViewer scrollViewer = null;
                if (isFullscreen)
                {
                    if (_cachedFullscreenLyricsScrollViewer == null) _cachedFullscreenLyricsScrollViewer = GetScrollViewer(FullscreenLyricsListView);
                    scrollViewer = _cachedFullscreenLyricsScrollViewer;
                }
                else
                {
                    if (_cachedLyricsScrollViewer == null) _cachedLyricsScrollViewer = GetScrollViewer(LyricsListView);
                    scrollViewer = _cachedLyricsScrollViewer;
                }
                
                var activeContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;
                bool wasRealized = activeContainer != null;
                if (activeContainer == null)
                {
                    targetListView.ScrollIntoView(currentLyrics[currentLyricIndex]);
                    targetListView.UpdateLayout();
                    activeContainer = targetListView.ContainerFromIndex(currentLyricIndex) as FrameworkElement;

                    if (activeContainer != null && !_isAppleMusicStyle && !isFullscreen)
                    {
                        var scaleTransform = EnsureLyricScale(activeContainer, currentLyricIndex, 0.85);
                        scaleTransform.ScaleX = 0.85;
                        scaleTransform.ScaleY = 0.85;
                        activeContainer.Opacity = 0.5;
                        AnimateLyricIn(activeContainer, scaleTransform);
                    }
                }
                
                if (scrollViewer != null && activeContainer != null)
                {
                    ScrollLyricLineIntoView(targetListView, scrollViewer, activeContainer, oldIndex, currentLyricIndex, wasRealized, isFullscreen);
                }
            }
            
            if (isMainScreenVisible)
            {
                if (_isAppleMusicStyle)
                {
                    TimeSpan stripPos = TimeSpan.Zero;
                    try { if (_appMediaPlayer != null) stripPos = _appMediaPlayer.Position; } catch { }
                    UpdateAppleMusicLyricStrip(ApplyLyricsOffset(stripPos), force: true);
                }
                else
                {
                    UpdateMiniLyric(currentLyrics[MiniLyricIndex()].Text, force: true);
                }
                SyncCanvasIdleLyric();
            }
            else
            {
                if (_miniLyricMarqueeStoryboard != null)
                {
                    _miniLyricMarqueeStoryboard.Stop();
                    _miniLyricMarqueeStoryboard = null;
                }
                StopAppleMusicLyricStripTransition();
                StopAppleMusicLyricStripMarquee();
                _stripWasVisibleOnScreen = false;
            }
        }

        private int _miniLyricSeq = 0;

        private async void UpdateMiniLyric(string newLyric, bool force = false)
        {
            try
            {
                if (MiniLyricText == null || MiniLyricStack == null || MiniLyricCanvas == null) return;
                if (MiniLyricText.Text == newLyric && !force) return;

            int curSeq = ++_miniLyricSeq;

            var fadeOut = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseIn }
            };
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeOut, MiniLyricStack);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeOut, "Opacity");
            var sbOut = new Windows.UI.Xaml.Media.Animation.Storyboard();
            sbOut.Children.Add(fadeOut);
            
            var tcsOut = new System.Threading.Tasks.TaskCompletionSource<bool>();
            sbOut.Completed += (s, e) => tcsOut.TrySetResult(true);
            sbOut.Begin();
            await Task.WhenAny(tcsOut.Task, Task.Delay(300));

            if (curSeq != _miniLyricSeq) return;

            bool isMainScreenVisible = (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible && NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 0);
            if (!isMainScreenVisible)
            {
                if (_miniLyricMarqueeStoryboard != null)
                {
                    _miniLyricMarqueeStoryboard.Stop();
                    _miniLyricMarqueeStoryboard = null;
                }
                return;
            }

            MiniLyricText.Text = newLyric;
            
            if (_miniLyricMarqueeStoryboard != null)
            {
                _miniLyricMarqueeStoryboard.Stop();
                _miniLyricMarqueeStoryboard = null;
            }
            MiniLyricTranslate.X = 0;

            var fadeIn = new Windows.UI.Xaml.Media.Animation.DoubleAnimation
            {
                To = 1,
                Duration = TimeSpan.FromMilliseconds(250),
                EasingFunction = new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut }
            };
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(fadeIn, MiniLyricStack);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fadeIn, "Opacity");
            var sbIn = new Windows.UI.Xaml.Media.Animation.Storyboard();
            sbIn.Children.Add(fadeIn);
            sbIn.Begin();

            MiniLyricText.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double textWidth = MiniLyricText.DesiredSize.Width;
            double canvasWidth = MiniLyricCanvas.ActualWidth;

            if (textWidth > canvasWidth && canvasWidth > 0)
            {
                MiniLyricText2.Text = newLyric;
                MiniLyricText2.Visibility = Visibility.Visible;

                double distance = textWidth + 50; // text width + left margin
                double durationSec = distance / 30.0;
                
                var move = new Windows.UI.Xaml.Media.Animation.DoubleAnimation 
                {
                    From = 0,
                    To = -distance,
                    Duration = TimeSpan.FromSeconds(durationSec),
                    AutoReverse = false,
                    RepeatBehavior = Windows.UI.Xaml.Media.Animation.RepeatBehavior.Forever
                };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(move, MiniLyricTranslate);
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(move, "X");
                
                _miniLyricMarqueeStoryboard = new Windows.UI.Xaml.Media.Animation.Storyboard();
                _miniLyricMarqueeStoryboard.Children.Add(move);
                _miniLyricMarqueeStoryboard.BeginTime = TimeSpan.FromSeconds(1.5);
                _miniLyricMarqueeStoryboard.Begin();
            }
                else
                {
                    MiniLyricText2.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        private FrameworkElement _lastOutContainer;
        private Windows.UI.Xaml.Media.ScaleTransform _lastOutScale;

        private void AnimateLyricOut(FrameworkElement container, Windows.UI.Xaml.Media.ScaleTransform scale)
        {
            if (container == null || scale == null) return;

            if (_lyricOutSb != null)
            {
                _lyricOutSb.Stop();
            }

            if (_lastOutContainer != null && _lastOutContainer != container)
            {
                _lastOutContainer.Opacity = 0.5;
                if (_lastOutScale != null) { _lastOutScale.ScaleX = 0.85; _lastOutScale.ScaleY = 0.85; }
            }

            _lastOutContainer = container;
            _lastOutScale = scale;

            if (_lyricOutSb == null)
            {
                var easeInOut = new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseInOut };
                _lyricOutOpAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 0.5, Duration = _dur500, EasingFunction = easeInOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricOutOpAnim, "Opacity");

                _lyricOutSxAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 0.85, Duration = _dur450, EasingFunction = easeInOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricOutSxAnim, "ScaleX");

                _lyricOutSyAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 0.85, Duration = _dur450, EasingFunction = easeInOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricOutSyAnim, "ScaleY");

                _lyricOutSb = new Windows.UI.Xaml.Media.Animation.Storyboard();
                _lyricOutSb.Children.Add(_lyricOutOpAnim);
                _lyricOutSb.Children.Add(_lyricOutSxAnim);
                _lyricOutSb.Children.Add(_lyricOutSyAnim);
                _lyricOutSb.Completed += (s, e) =>
                {
                    if (_lastOutScale != null) { _lastOutScale.ScaleX = 0.85; _lastOutScale.ScaleY = 0.85; }
                    if (_lastOutContainer != null) { _lastOutContainer.Opacity = 0.5; }
                };
            }

            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricOutOpAnim, container);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricOutSxAnim, scale);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricOutSyAnim, scale);
            _lyricOutSb.Begin();
        }

        private Windows.UI.Xaml.Media.Animation.Storyboard _lyricInSb;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricInOpAnim;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricInSxAnim;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricInSyAnim;
        private FrameworkElement _lastInContainer;
        private Windows.UI.Xaml.Media.ScaleTransform _lastInScale;

        private void AnimateLyricIn(FrameworkElement container, Windows.UI.Xaml.Media.ScaleTransform scale)
        {
            if (container == null || scale == null) return;

            if (_lyricInSb != null)
            {
                _lyricInSb.Stop();
            }

            // CRITICAL FIX: If previous container was animating in and is NOT the new active container,
            // reset it to inactive (0.5 opacity, 0.85 scale) UNLESS it is actively animating out via AnimateLyricOut!
            if (_lastInContainer != null && _lastInContainer != container)
            {
                if (_lastInContainer != _lastOutContainer)
                {
                    _lastInContainer.Opacity = 0.5;
                    if (_lastInScale != null) { _lastInScale.ScaleX = 0.85; _lastInScale.ScaleY = 0.85; }
                }
            }

            _lastInContainer = container;
            _lastInScale = scale;

            if (_lyricInSb == null)
            {
                var easeOut = new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut };
                _lyricInOpAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = _dur450, EasingFunction = easeOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricInOpAnim, "Opacity");

                _lyricInSxAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = _dur400, EasingFunction = easeOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricInSxAnim, "ScaleX");

                _lyricInSyAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { To = 1.0, Duration = _dur400, EasingFunction = easeOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricInSyAnim, "ScaleY");

                _lyricInSb = new Windows.UI.Xaml.Media.Animation.Storyboard();
                _lyricInSb.Children.Add(_lyricInOpAnim);
                _lyricInSb.Children.Add(_lyricInSxAnim);
                _lyricInSb.Children.Add(_lyricInSyAnim);
                _lyricInSb.Completed += (s, e) =>
                {
                    if (_lastInScale != null) { _lastInScale.ScaleX = 1.0; _lastInScale.ScaleY = 1.0; }
                    if (_lastInContainer != null) { _lastInContainer.Opacity = 1.0; }
                };
            }

            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricInOpAnim, container);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricInSxAnim, scale);
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricInSyAnim, scale);
            _lyricInSb.Begin();
        }

        private Windows.UI.Xaml.Media.Animation.Storyboard _lyricFsOpSb;
        private Windows.UI.Xaml.Media.Animation.DoubleAnimation _lyricFsOpAnim;

        private void AnimateOpacity(FrameworkElement target, double toValue)
        {
            if (_lyricFsOpSb == null)
            {
                var easeInOut = new Windows.UI.Xaml.Media.Animation.CubicEase { EasingMode = Windows.UI.Xaml.Media.Animation.EasingMode.EaseInOut };
                _lyricFsOpAnim = new Windows.UI.Xaml.Media.Animation.DoubleAnimation { Duration = _dur400, EasingFunction = easeInOut };
                Windows.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(_lyricFsOpAnim, "Opacity");

                _lyricFsOpSb = new Windows.UI.Xaml.Media.Animation.Storyboard();
                _lyricFsOpSb.Children.Add(_lyricFsOpAnim);
            }
            _lyricFsOpSb.Stop();
            _lyricFsOpAnim.To = toValue;
            Windows.UI.Xaml.Media.Animation.Storyboard.SetTarget(_lyricFsOpAnim, target);
            _lyricFsOpSb.Begin();
        }

        // ==========================================
        // YOUTUBE MUSIC PLAYBACK TRACKING (History / Recap)
        // ==========================================
        private readonly object _playbackTrackingStateLock = new object();
        private CancellationTokenSource _playbackTrackingCts;
        private int _playbackTrackingSessionId;
        private Services.PlaybackTrackingInfo _activePlaybackTracking;
        private string _playbackTrackingVideoId;
        private string _playbackTrackingPlaylistId;
        private string _playbackTrackingAccessToken;
        private bool _playbackTrackingReady;
        private bool _playbackTrackingUpdating;
        private bool _playbackTrackingFullSent;
        private List<double> _playbackTrackingCheckpoints;
        private double _playbackTrackingNextCheckpoint;
        private string _activeQueueSourcePlaylistId;

        private void StopPlaybackTrackingSession()
        {
            CancellationTokenSource oldCts = null;
            lock (_playbackTrackingStateLock)
            {
                _playbackTrackingSessionId++;
                oldCts = _playbackTrackingCts;
                _playbackTrackingCts = null;
                _activePlaybackTracking = null;
                _playbackTrackingVideoId = null;
                _playbackTrackingPlaylistId = null;
                _playbackTrackingAccessToken = null;
                _playbackTrackingReady = false;
                _playbackTrackingUpdating = false;
                _playbackTrackingFullSent = false;
                _playbackTrackingCheckpoints = null;
                _playbackTrackingNextCheckpoint = 20.23;
            }
            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }
        }

        private void ResumePlaybackTrackingIfPlaying()
        {
            try
            {
                if (currentTrack == null || _appMediaPlayer == null) return;
                var state = _appMediaPlayer.CurrentState;
                if (state == MediaPlayerState.Playing || state == MediaPlayerState.Buffering)
                {
                    StartPlaybackTrackingSession(currentTrack, _activeQueueSourcePlaylistId, false);
                }
            }
            catch { }
        }

        private void StartPlaybackTrackingSession(YouTubeTrack track, string sourcePlaylistId, bool forceRestart)
        {
            if (track == null ||
                string.IsNullOrEmpty(track.VideoId) ||
                track.VideoId.StartsWith("LOCAL:", StringComparison.Ordinal) ||
                track.VideoId.StartsWith("CHANNEL:", StringComparison.Ordinal) ||
                track.VideoId.StartsWith("PLAYLIST:", StringComparison.Ordinal))
            {
                StopPlaybackTrackingSession();
                return;
            }

            CancellationTokenSource oldCts = null;
            CancellationTokenSource newCts = null;
            CancellationToken ct;
            int sessionId;

            lock (_playbackTrackingStateLock)
            {
                if (!forceRestart &&
                    _playbackTrackingCts != null &&
                    !_playbackTrackingFullSent &&
                    string.Equals(_playbackTrackingVideoId, track.VideoId, StringComparison.Ordinal))
                {
                    return;
                }

                _playbackTrackingSessionId++;
                sessionId = _playbackTrackingSessionId;
                oldCts = _playbackTrackingCts;
                newCts = new CancellationTokenSource();
                ct = newCts.Token;

                _playbackTrackingCts = newCts;
                _activePlaybackTracking = null;
                _playbackTrackingVideoId = track.VideoId;
                _playbackTrackingPlaylistId = sourcePlaylistId;
                _playbackTrackingAccessToken = null;
                _playbackTrackingReady = false;
                _playbackTrackingUpdating = false;
                _playbackTrackingFullSent = false;
                _playbackTrackingCheckpoints = null;
                _playbackTrackingNextCheckpoint = 20.23;
            }

            if (oldCts != null)
            {
                try { oldCts.Cancel(); } catch { }
                try { oldCts.Dispose(); } catch { }
            }

            var ignored = RunPlaybackTrackingInitAsync(track.VideoId, sourcePlaylistId, sessionId, ct);
        }

        private async Task RunPlaybackTrackingInitAsync(string videoId, string playlistId, int sessionId, CancellationToken ct)
        {
            try
            {
                string token = null;
                if (!InnerTubeClient.HasCookieAuth)
                {
                    token = await GetAccessTokenAsync().ConfigureAwait(false);
                    if (string.IsNullOrEmpty(token)) return;
                }
                if (ct.IsCancellationRequested) return;

                Services.PlaybackTrackingInfo info = InnerTubeClient.GetCachedPlaybackTracking(videoId);
                if (info == null || !info.IsValid)
                {
                    info = await InnerTubeClient.FetchPlaybackTrackingAsync(videoId, token, playlistId, ct).ConfigureAwait(false);
                }
                if (ct.IsCancellationRequested || info == null || !info.IsValid) return;

                string playbackUrl = Services.PlaybackTrackingHelper.BuildStatsUrl(info.PlaybackUrl, info.Cpn, null, playlistId, true);
                bool playbackOk = await InnerTubeClient.SendPlaybackStatsAsync(playbackUrl, false, token, ct).ConfigureAwait(false);
                if (!playbackOk || ct.IsCancellationRequested) return;

                var checkpoints = new List<double> { 0.0, 5.54 };
                string st0;
                string et0;
                if (Services.PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(checkpoints, out st0, out et0))
                {
                    var p0 = new Dictionary<string, string> { { "st", st0 }, { "et", et0 } };
                    string wtUrl0 = Services.PlaybackTrackingHelper.BuildStatsUrl(info.WatchtimeUrl, info.Cpn, p0, playlistId, true);
                    await InnerTubeClient.SendPlaybackStatsAsync(wtUrl0, false, token, ct).ConfigureAwait(false);
                }
                if (ct.IsCancellationRequested) return;

                await Task.Delay(5000, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                if (!string.IsNullOrEmpty(info.AtrUrl))
                {
                    string atrUrl = Services.PlaybackTrackingHelper.BuildStatsUrl(info.AtrUrl, info.Cpn, null, playlistId, false);
                    await InnerTubeClient.SendPlaybackStatsAsync(atrUrl, true, token, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return;
                }

                await Task.Delay(500, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                checkpoints.Add(12.35);
                string st1;
                string et1;
                if (Services.PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(checkpoints, out st1, out et1))
                {
                    var p1 = new Dictionary<string, string> { { "st", st1 }, { "et", et1 } };
                    string wtUrl1 = Services.PlaybackTrackingHelper.BuildStatsUrl(info.WatchtimeUrl, info.Cpn, p1, playlistId, true);
                    await InnerTubeClient.SendPlaybackStatsAsync(wtUrl1, false, token, ct).ConfigureAwait(false);
                }
                if (ct.IsCancellationRequested) return;

                lock (_playbackTrackingStateLock)
                {
                    if (_playbackTrackingSessionId != sessionId) return;
                    _activePlaybackTracking = info;
                    _playbackTrackingAccessToken = token;
                    _playbackTrackingCheckpoints = checkpoints;
                    _playbackTrackingNextCheckpoint = 20.23;
                    _playbackTrackingReady = true;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        private void NotifyPlaybackTrackingProgress(double positionSeconds, double durationSeconds)
        {
            if (durationSeconds <= 0 || positionSeconds < 0) return;

            Services.PlaybackTrackingInfo info = null;
            string playlistId = null;
            string token = null;
            int sessionId = 0;
            CancellationToken ct = CancellationToken.None;
            string st = null;
            string et = null;
            List<double> nextCheckpoints = null;

            lock (_playbackTrackingStateLock)
            {
                if (!_playbackTrackingReady ||
                    _playbackTrackingUpdating ||
                    _playbackTrackingFullSent ||
                    _activePlaybackTracking == null ||
                    _playbackTrackingCts == null)
                {
                    return;
                }

                ct = _playbackTrackingCts.Token;
                if (ct.IsCancellationRequested) return;

                bool isNearEnd = durationSeconds > 15.0 && positionSeconds >= durationSeconds - 2.5;
                if (isNearEnd)
                {
                    string lenStr = Services.PlaybackTrackingHelper.ExtractLenParam(_activePlaybackTracking.WatchtimeUrl);
                    if (string.IsNullOrEmpty(lenStr) || lenStr == "0")
                    {
                        lenStr = ((int)Math.Round(durationSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    st = lenStr;
                    et = lenStr;
                    _playbackTrackingFullSent = true;
                    _playbackTrackingUpdating = true;
                }
                else if (positionSeconds >= _playbackTrackingNextCheckpoint)
                {
                    nextCheckpoints = _playbackTrackingCheckpoints != null
                        ? new List<double>(_playbackTrackingCheckpoints)
                        : new List<double> { 0.0, 5.54, 12.35 };
                    nextCheckpoints.Add(positionSeconds);
                    if (!Services.PlaybackTrackingHelper.TryBuildWatchtimeStAndEt(nextCheckpoints, out st, out et))
                    {
                        return;
                    }
                    _playbackTrackingNextCheckpoint = positionSeconds + 20.23;
                    _playbackTrackingUpdating = true;
                }
                else
                {
                    return;
                }

                info = _activePlaybackTracking;
                playlistId = _playbackTrackingPlaylistId;
                token = _playbackTrackingAccessToken;
                sessionId = _playbackTrackingSessionId;
            }

            var ignored = SendPlaybackWatchtimeUpdateAsync(info, playlistId, token, st, et, nextCheckpoints, sessionId, ct);
        }

        private async Task SendPlaybackWatchtimeUpdateAsync(
            Services.PlaybackTrackingInfo info,
            string playlistId,
            string token,
            string st,
            string et,
            List<double> updatedCheckpoints,
            int sessionId,
            CancellationToken ct)
        {
            bool succeeded = false;
            try
            {
                var p = new Dictionary<string, string> { { "st", st }, { "et", et } };
                string url = Services.PlaybackTrackingHelper.BuildStatsUrl(info.WatchtimeUrl, info.Cpn, p, playlistId, true);
                succeeded = await InnerTubeClient.SendPlaybackStatsAsync(url, false, token, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                lock (_playbackTrackingStateLock)
                {
                    if (_playbackTrackingSessionId == sessionId)
                    {
                        _playbackTrackingUpdating = false;
                        if (succeeded && updatedCheckpoints != null)
                        {
                            _playbackTrackingCheckpoints = updatedCheckpoints;
                        }
                    }
                }
            }
        }
    }
}
