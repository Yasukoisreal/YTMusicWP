using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        private bool _isClosingNowPlaying = false;

        private void MenuShareNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            if (currentTrack != null)
            {
                _trackToShare = currentTrack;
                NowPlayingMenuDialog.Hide();
                DataTransferManager.ShowShareUI();
            }
        }

        private void MenuSleepTimerNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            SleepTimer_Click(null, null);
        }

        private async void MenuLikeNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Captured: the song can change (or currentTrack become null) while the token loads
                var track = currentTrack;
                if (track == null || string.IsNullOrEmpty(track.VideoId) || track.VideoId.StartsWith("LOCAL:")) return;
                NowPlayingMenuDialog.Hide();

                string token = await GetAccessTokenAsync();
                if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth)
                {
                    ShowToast(Services.Loc.T("Toast_LoginToLike", "Login required to Like"));
                    return;
                }

                bool success = await InnerTubeClient.LikeVideoAsync(track.VideoId, token);
                ShowToast(success ? "Added to Liked Songs!" : "Failed to Like song");
            }
            catch { }
        }

        private void MenuAddToPlaylistNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            if (currentTrack == null) return;
            NowPlayingMenuDialog.Hide();

            _trackPendingForPlaylist = currentTrack;
            DialogPlaylistList.ItemsSource = _youtubeUserPlaylists;
            ShowAddToPlaylistDialog();
        }

        private async void MenuWatchLaterNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var track = currentTrack;
                if (track == null || string.IsNullOrEmpty(track.VideoId) || track.VideoId.StartsWith("LOCAL:")) return;
                NowPlayingMenuDialog.Hide();

                string token = await GetAccessTokenAsync();
                if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth)
                {
                    ShowToast(Services.Loc.T("Toast_LoginWatchLater", "Login required for Watch Later"));
                    return;
                }

                bool success = await AddToWatchLaterAsync(track.VideoId);
                ShowToast(success ? "Added to Watch Later!" : "Failed to add to Watch Later");
            }
            catch { }
        }

        private void IncreaseLyricsSize_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            if (_lyricFontSize < 40)
            {
                _lyricFontSize += 2;
                RefreshLyricsSize();
                ShowToast(Services.Loc.F("Toast_LyricSizeUp", "A+ ({0}px)", _lyricFontSize));
            }
        }

        private void DecreaseLyricsSize_Click(object sender, RoutedEventArgs e)
        {
            NotifyLyricsControlsInteraction();
            if (_lyricFontSize > 14)
            {
                _lyricFontSize -= 2;
                RefreshLyricsSize();
                ShowToast(Services.Loc.F("Toast_LyricSizeDown", "A- ({0}px)", _lyricFontSize));
            }
        }

        private void RefreshLyricsSize()
        {
            for (int i = 0; i < currentLyrics.Count; i++)
            {
                currentLyrics[i].FontSize = GetLyricLineFontSize(currentLyrics[i]);
            }
        }

        private void QueueListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var track = e.ClickedItem as YouTubeTrack;
            if (track != null)
            {
                // Play within the queue as it is (with its reordering and autoplay additions), not the list it came from
                PlayTrack(track, currentQueueTracks);
            }
        }

        private void MiniPlayer_Tapped(object sender, TappedRoutedEventArgs e)
        {
            OpenNowPlaying(true);
        }

        /// <summary>
        /// Shows Now Playing. With <paramref name="slideIn"/> it slides up on its own; without, it is left just below the
        /// screen for a swipe on the mini player to pull it up (MainPage.Gestures).
        /// </summary>
        private void OpenNowPlaying(bool slideIn)
        {
            Services.MemoryHelper.Mark("NowPlaying");
            _isClosingNowPlaying = false;
            _nowPlayingShownAt = DateTime.UtcNow;
            // Keep underlying SearchBox out of tab/focus resolution while Now Playing overlays main tabs
            if (SearchBox != null) SearchBox.IsTabStop = false;
            // Also covers the view having been collapsed directly (Go to artist): the slide-up then starts off-screen again
            Services.MotionHelper.PrepareSlideIn(NowPlayingView, NowPlayingTransform, SlideUpStoryboard, SlideDownStoryboard);
            ApplyNowPlayingStyle();
            if (_isAppleMusicStyle)
            {
                UpdateAppleMusicCompactHeaders();
            }
            UpdateStatusBarColor(true, animate: true, durationMs: 350);
            if (!_isAppleMusicStyle && NowPlayingGradientTop != null)
            {
                NowPlayingGradientTop.Color = _currentGradientColor;
                if (NowPlayingGradientMid != null)
                {
                    NowPlayingGradientMid.Color = Windows.UI.Color.FromArgb(
                        255,
                        (byte)(_currentGradientColor.R * 0.35),
                        (byte)(_currentGradientColor.G * 0.35),
                        (byte)(_currentGradientColor.B * 0.35));
                }
            }
            UpdateLyricsFadeColors(_currentGradientColor);
            if (slideIn) SlideUpStoryboard.Begin();
            // Start marquee after panel is visible and laid out
            var ignored3 = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
            UpdateWordTimerState();

            if (currentTrack != null)
            {
                UpdateNowPlayingGradient(currentTrack.Title, currentTrack.ChannelName, currentTrack.ThumbnailUrl);
            }
            UpdateAnimatedArtwork();
        }
        private async void RestoreSearchBoxFocus()
        {
            await Task.Delay(500);
            bool covered = (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible && !_isClosingNowPlaying)
                || (FullscreenLyricsView != null && FullscreenLyricsView.Visibility == Visibility.Visible)
                || (NowPlayingMenuDialog != null && NowPlayingMenuDialog.IsOpen)
                || (CommentsSheetDialog != null && CommentsSheetDialog.IsOpen);
            if (SearchBox != null && !covered) SearchBox.IsTabStop = true;
        }

        private void CloseNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            StopAnimatedArtwork();
            StopLyricsStagger();
            StopLyricsFocusTransitions();
            ResetLyricsAutoHideToVisible(stopTimer: true);
            // Block SearchBox focus BEFORE any panel changes
            if (SearchBox != null) SearchBox.IsTabStop = false;
            
            StopTitleMarquee();
            StopAppleMusicLyricStripTransition();
            StopAppleMusicLyricStripMarquee();
            StopAppleMusicOutputFade();
            _stripWasVisibleOnScreen = false;
            if (_miniLyricMarqueeStoryboard != null)
            {
                _miniLyricMarqueeStoryboard.Stop();
                _miniLyricMarqueeStoryboard = null;
            }
            UpdateWordTimerState();

            if (AppleMusicGrabber != null)
            {
                var tr = AppleMusicGrabber.RenderTransform as Windows.UI.Xaml.Media.TranslateTransform;
                if (tr != null) tr.Y = 0;
            }

            if (this.Resources.ContainsKey("SlideDownStoryboard"))
            {
                _isClosingNowPlaying = true;
                UpdateStatusBarColor(false, animate: true, durationMs: 300);
                var storyboard = (Windows.UI.Xaml.Media.Animation.Storyboard)this.Resources["SlideDownStoryboard"];
                storyboard.Begin();
            }
            else
            {
                _isClosingNowPlaying = false;
                NowPlayingView.Visibility = Visibility.Collapsed;
                UpdateStatusBarColor(false, animate: false);
                RestoreSearchBoxFocus();
            }
        }

        private void OpenNowPlayingMenu_Click(object sender, RoutedEventArgs e)
        {
            if (currentTrack != null)
            {
                NowPlayingMenuDialog.SetDownloaded(IsTrackDownloaded(currentTrack));
            }

            NowPlayingMenuDialog.Open();
            ShowTrackVotesAsync(currentTrack);
        }

        /// <summary>Like, dislike and view counts (Return YouTube Dislike) under the artist in the Now Playing menu.</summary>
        private async void ShowTrackVotesAsync(YouTubeTrack track)
        {
            try
            {
                var label = NowPlayingMenuDialog.MenuVotes;
                label.Visibility = Visibility.Collapsed;
                if (track == null || track.IsLive) return;

                var votes = await Services.ReturnYouTubeDislikeApi.GetVotesAsync(track.VideoId, System.Threading.CancellationToken.None);
                // The song changed while the counts loaded: they belong to the old one
                if (votes == null || currentTrack != track) return;

                label.Text = Services.ReturnYouTubeDislikeApi.Compact(votes.Likes) + " likes · "
                    + Services.ReturnYouTubeDislikeApi.Compact(votes.Dislikes) + " dislikes · "
                    + Services.ReturnYouTubeDislikeApi.Compact(votes.Views) + " views";
                label.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void CloseNowPlayingMenu_Click(object sender, RoutedEventArgs e)
        {
            if (SearchBox != null) SearchBox.IsTabStop = false;
            NowPlayingMenuDialog.Hide();
        }

        private void NowPlayingMenu_Closed(object sender, EventArgs e)
        {
            RestoreSearchBoxFocus();
        }

        private async void MenuDownloadNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CloseNowPlayingMenu_Click(null, null);
                var track = currentTrack;
                if (track == null) return;
                if (!IsTrackDownloaded(track))
                {
                    await DownloadTrackAsync(track);
                    return;
                }

                // "Downloaded" state: tapping it removes the download, after confirmation
                bool isLocal = track.VideoId.StartsWith("LOCAL:");
                var confirm = new Windows.UI.Popups.MessageDialog(
                    isLocal ? "Delete \"" + track.Title + "\" from this device?"
                            : "Remove the downloaded copy of \"" + track.Title + "\"? You can still stream it.",
                    "Remove download");
                confirm.Commands.Add(new Windows.UI.Popups.UICommand("Remove") { Id = 0 });
                confirm.Commands.Add(new Windows.UI.Popups.UICommand("Cancel") { Id = 1 });
                confirm.DefaultCommandIndex = 1;
                confirm.CancelCommandIndex = 1;
                var choice = await confirm.ShowAsync();
                if (choice == null || (int)choice.Id != 0) return;

                if (isLocal)
                    await DeleteLocalTrackAsync(track);
                else
                    await RemoveDownloadedCopyAsync(track);
            }
            catch { }
        }

        private void DotPlayer_Tapped(object sender, TappedRoutedEventArgs e)
        {
            NowPlayingPivot.SelectedIndex = 0;
        }

        private void DotLyrics_Tapped(object sender, TappedRoutedEventArgs e)
        {
            NowPlayingPivot.SelectedIndex = 1;
        }

        private void DotQueue_Tapped(object sender, TappedRoutedEventArgs e)
        {
            NowPlayingPivot.SelectedIndex = 2;
        }

        private void QueueButton_Click(object sender, RoutedEventArgs e)
        {
            if (NowPlayingPivot.SelectedIndex == 2)
            {
                NowPlayingPivot.SelectedIndex = 0;
            }
            else
            {
                NowPlayingPivot.SelectedIndex = 2;
            }
        }

        private void QueueClear_Click(object sender, RoutedEventArgs e)
        {
            if (currentQueueTracks.Count <= 1) return;
            var playing = currentQueueTracks.FirstOrDefault(t => t.VideoId == currentTrack?.VideoId) ?? currentTrack;
            currentQueueTracks.Clear();
            if (playing != null) currentQueueTracks.Add(playing);
            UpdateQueueActiveState();
            SyncQueueToBackground(false);
            ShowToast(Services.Loc.T("Toast_QueueCleared", "Queue cleared"));
        }

        private void NowPlayingPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = NowPlayingPivot.SelectedIndex;
            UpdateAnimatedArtwork(); // the artwork only plays on the player page
            DotPlayer.Opacity = idx == 0 ? 1.0 : 0.3;
            DotLyrics.Opacity = idx == 1 ? 1.0 : 0.3;
            DotQueue.Opacity  = idx == 2 ? 1.0 : 0.3;
            MiniLyricCanvas.Opacity = idx == 0 ? 1.0 : 0.0;

            if (QueueIcon != null)
            {
                QueueIcon.Foreground = idx == 2 ? _greenBrush : _whiteBrush;
            }

            if (_isAppleMusicStyle)
            {
                UpdateDockActiveState(NowPlayingPivot.SelectedIndex == 0 ? -1 : NowPlayingPivot.SelectedIndex);
                UpdateAppleMusicBackdropLayers();
                bool isMain = idx == 0;
                if (AppleMusicMainTitleRow != null)
                    AppleMusicMainTitleRow.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;
                if (AppleMusicLyricStripBorder != null)
                    AppleMusicLyricStripBorder.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;
                if (AppleMusicArtworkGrid != null)
                    AppleMusicArtworkGrid.Visibility = isMain ? Visibility.Visible : Visibility.Collapsed;
                if (isMain)
                {
                    TimeSpan curStripPos = TimeSpan.Zero;
                    try { if (_appMediaPlayer != null) curStripPos = _appMediaPlayer.Position; } catch { }
                    UpdateAppleMusicLyricStrip(ApplyLyricsOffset(curStripPos), force: true);
                }
                else
                {
                    StopAppleMusicLyricStripTransition();
                    StopAppleMusicLyricStripMarquee();
                    _stripWasVisibleOnScreen = false;
                }
            }
            if (idx != 1)
            {
                StopLyricsStagger();
            }

            if (idx == 0 && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible)
            {
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
            }
            else if (idx != 0)
            {
                StopTitleMarquee();
            }

            if (idx == 2)
            {
                UpdateQueueActiveState();
                var playing = currentQueueTracks.FirstOrDefault(t => t.IsPlaying);
                if (playing != null)
                {
                    try { QueueListView.ScrollIntoView(playing); } catch { }
                }
            }
            
            ForceUpdateLyricUI();
            UpdateWordTimerState();
            UpdateAppleMusicLyricsPadding();
            UpdateLyricsAutoHideForCurrentTab();
            UpdateCanvasControlsAutoHideState();
        }

        private void SlideDownStoryboard_Completed(object sender, object e)
        {
            if (!_isClosingNowPlaying) return;
            _isClosingNowPlaying = false;
            NowPlayingView.Visibility = Visibility.Collapsed;
            UpdateStatusBarColor(false, animate: false);
            RestoreSearchBoxFocus();
        }

        private void SongItem_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                var el = sender as FrameworkElement;
                if (el != null)
                {
                    var flyout = FlyoutBase.GetAttachedFlyout(el);
                    if (flyout != null)
                    {
                        flyout.ShowAt(el);
                    }
                }
            }
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            var track = btn.DataContext as YouTubeTrack;
            if (track == null) return;

            _bottomSheetTrack = track;
            CustomBottomSheet.Show(track);
        }

        private void CloseBottomSheet_Click(object sender, RoutedEventArgs e)
        {
            CustomBottomSheet.Hide();
        }

        private void BottomSheetPlay_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            if (_bottomSheetTrack != null) PlayTrack(_bottomSheetTrack);
        }

        private void BottomSheetAddToPlaylist_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            if (_bottomSheetTrack != null)
            {
                _trackPendingForPlaylist = _bottomSheetTrack;
                DialogPlaylistList.ItemsSource = _youtubeUserPlaylists;
                ShowAddToPlaylistDialog();
            }
        }

        private void BottomSheetGoToArtist_Click(object sender, RoutedEventArgs e)
        {
            var track = _bottomSheetTrack;
            CloseBottomSheet_Click(null, null);

            if (track != null)
            {
                string artistStr = track.ChannelName;
                if (string.IsNullOrEmpty(artistStr) && !string.IsNullOrEmpty(track.ChannelId))
                    artistStr = track.ChannelId;

                if (string.IsNullOrEmpty(artistStr))
                {
                    ShowToast(Services.Loc.T("Toast_NoArtistInfo", "Artist info not available"));
                    return;
                }

                var artists = SplitArtistNames(artistStr);
                if (artists.Count > 1)
                {
                    ShowArtistPicker(artists);
                }
                else
                {
                    OpenArtistProfile(track.ChannelId, artists.Count == 1 ? artists[0] : artistStr);
                }
            }
        }

        private void BottomSheetSleepTimer_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            SleepTimer_Click(null, null);
        }

        private void BottomSheetShare_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            if (_bottomSheetTrack != null)
            {
                _trackToShare = _bottomSheetTrack;
                DataTransferManager.ShowShareUI();
            }
        }

        private async void BottomSheetDelete_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            await DeleteLocalTrackAsync(_bottomSheetTrack);
        }

        /// <summary>
        /// Deletes an offline (LOCAL:) track from the device. If it is the track being played, playback skips
        /// to the next track (or pauses) first so the player releases the file.
        /// </summary>
        private async Task DeleteLocalTrackAsync(YouTubeTrack track)
        {
            if (track == null || !track.VideoId.StartsWith("LOCAL:")) return;

            try
            {
                // If deleting the currently playing track, stop/skip first and wait for player to release file lock
                bool wasPlaying = (currentTrack != null && currentTrack.VideoId == track.VideoId);
                if (wasPlaying)
                {
                    try
                    {
                        if (currentQueueTracks.Count > 1)
                        {
                            BackgroundMediaPlayer.SendMessageToBackground(new Windows.Foundation.Collections.ValueSet { { "NextTrackMessage", "" } });
                        }
                        else
                        {
                            _appMediaPlayer.Pause();
                        }
                    }
                    catch
                    {
                        try { _appMediaPlayer.Pause(); } catch { }
                    }
                    currentTrack = null;
                    await Task.Delay(600);
                }

                StorageFile file = await ApplicationData.Current.LocalFolder.GetFileAsync(track.VideoId.Substring(6));
                try
                {
                    await file.DeleteAsync();
                }
                catch
                {
                    // Retry once if file was still briefly locked by player
                    await Task.Delay(500);
                    await file.DeleteAsync();
                }

                downloadedTracks.Remove(track);

                // Also remove from queue if present and sync
                var inQueue = currentQueueTracks.FirstOrDefault(t => t.VideoId == track.VideoId);
                if (inQueue != null)
                {
                    currentQueueTracks.Remove(inQueue);
                    SyncQueueToBackground();
                }

                var fav = favoriteTracks.FirstOrDefault(t => t.VideoId == track.VideoId);
                if (fav != null) 
                { 
                    favoriteTracks.Remove(fav); 
                    var _ = YTMusicWP.Services.DatabaseHelper.RemoveFavoriteAsync(track.VideoId); 
                }

                var hist = historyTracks.FirstOrDefault(t => t.VideoId == track.VideoId);
                if (hist != null)
                {
                    historyTracks.Remove(hist);
                    var _ = YTMusicWP.Services.DatabaseHelper.RemoveHistoryAsync(track.VideoId);
                    RefreshHomeHistorySections();
                }

                foreach (var playlist in userPlaylists)
                {
                    var pt = playlist.Tracks.FirstOrDefault(t => t.VideoId == track.VideoId);
                    if (pt != null) playlist.Tracks.Remove(pt);
                }
                await SavePlaylistsAsync();

                // Update track count in Downloaded Songs view if currently viewing it
                if (PlaylistDetailsView.Visibility == Visibility.Visible && PlaylistDetailsTitle.Text == "Downloaded Songs")
                {
                    PlaylistDetailsTrackCount.Text = downloadedTracks.Count + " tracks";
                }

                ShowToast(Services.Loc.T("Toast_FileDeleted", "File deleted from device"));
            }
            catch
            {
                ShowToast(Services.Loc.T("Toast_FailedDeleteFile", "Failed to delete file"));
            }
        }

        private void MenuGoToArtistNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            NowPlayingMenuDialog.Hide();

            if (currentTrack != null)
            {
                string artistStr = currentTrack.ChannelName;
                var artists = SplitArtistNames(artistStr);

                if (artists.Count > 1)
                {
                    ShowArtistPicker(artists);
                }
                else
                {
                    StopAnimatedArtwork();
                    ResetLyricsAutoHideToVisible(stopTimer: true);
                    NowPlayingView.Visibility = Visibility.Collapsed;
                    UpdateStatusBarColor(false, animate: false);
                    RestoreSearchBoxFocus();
                    OpenArtistProfile(currentTrack.ChannelId, artists.Count == 1 ? artists[0] : artistStr);
                }
            }
        }

        private void ShowArtistPicker(System.Collections.Generic.List<string> artists)
        {
            ArtistPickerList.ItemsSource = artists;
            Services.MotionHelper.ShowSheet(ArtistPickerBottomSheet, ArtistPickerPanel);
        }

        private void CloseArtistPicker_Click(object sender, RoutedEventArgs e)
        {
            Services.MotionHelper.HideSheet(ArtistPickerBottomSheet, ArtistPickerPanel);
        }

        private void ArtistPickerList_ItemClick(object sender, ItemClickEventArgs e)
        {
            string artistName = e.ClickedItem as string;
            CloseArtistPicker_Click(null, null);

            if (!string.IsNullOrEmpty(artistName))
            {
                StopAnimatedArtwork();
                ResetLyricsAutoHideToVisible(stopTimer: true);
                NowPlayingView.Visibility = Visibility.Collapsed;
                UpdateStatusBarColor(false, animate: false);
                RestoreSearchBoxFocus();

                var localSettings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                string cachedChId = localSettings["AvatarChId_" + artistName.ToLowerInvariant()] as string;

                if (!string.IsNullOrEmpty(cachedChId))
                {
                    OpenArtistProfile(cachedChId, artistName, true);
                }
                else
                {
                    OpenArtistProfile("", artistName);
                }
            }
        }

        private static double[] _playbackSpeeds = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
        private static int _playbackSpeedIndex = 2; // Default 1.0

        private void MenuPlaybackSpeedNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            _playbackSpeedIndex = (_playbackSpeedIndex + 1) % _playbackSpeeds.Length;
            double speed = _playbackSpeeds[_playbackSpeedIndex];
            NowPlayingMenuDialog.MenuPlaybackSpeedStatus.Text = speed.ToString("0.0#") + "x";

            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings;
                settings.Values["PlaybackSpeedIndex"] = _playbackSpeedIndex;
                settings.Values["PlaybackRate"] = speed;
            }
            catch { }

            var msg = new Windows.Foundation.Collections.ValueSet();
            msg.Add("SetPlaybackRate", speed);
            EnsureBackgroundPlayer();
            try { BackgroundMediaPlayer.SendMessageToBackground(msg); } catch { }
        }

        // ══════════════════════════════════════════
        // ADD TO QUEUE — Insert after current track
        // ══════════════════════════════════════════
        private void BottomSheetAddToQueue_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            if (_bottomSheetTrack == null) return;

            // Avoid duplicates in queue
            var existing = currentQueueTracks.FirstOrDefault(t => t.VideoId == _bottomSheetTrack.VideoId);
            if (existing != null) currentQueueTracks.Remove(existing);

            // Find current track index in queue
            int currentIdx = -1;
            for (int i = 0; i < currentQueueTracks.Count; i++)
            {
                if (currentTrack != null && currentQueueTracks[i].VideoId == currentTrack.VideoId)
                {
                    currentIdx = i;
                    break;
                }
            }

            // Insert after current track (or at end if not found)
            int insertIdx = currentIdx >= 0 ? currentIdx + 1 : currentQueueTracks.Count;
            if (insertIdx > currentQueueTracks.Count) insertIdx = currentQueueTracks.Count;
            currentQueueTracks.Insert(insertIdx, _bottomSheetTrack);
            UpdateQueueActiveState();
            SyncQueueToBackground(false);

            ShowToast(Services.Loc.F("Toast_AddedToQueue", "Added to queue: {0}", _bottomSheetTrack.Title));
        }

        // ══════════════════════════════════════════
        // GO TO RADIO — Search similar songs & auto-play
        // ══════════════════════════════════════════
        private async void BottomSheetGoToRadio_Click(object sender, RoutedEventArgs e)
        {
            CloseBottomSheet_Click(null, null);
            var track = _bottomSheetTrack;
            if (track == null || track.VideoId.StartsWith("LOCAL:")) return;

            ShowToast(Services.Loc.F("Toast_LoadingRadioFor", "Loading radio for {0}...", track.Title));

            try
            {
                // The radio becomes the queue on its own (it used to overwrite the Search tab's results to get there)
                var radio = new System.Collections.ObjectModel.ObservableCollection<YouTubeTrack> { track };
                var radioResults = await InnerTubeClient.GetRadioTracksAsync(track.VideoId);
                if (radioResults != null && radioResults.Count > 0)
                {
                    foreach (var t in radioResults)
                    {
                        if (t.VideoId != track.VideoId)
                            radio.Add(t);
                    }

                    PlayTrack(track, radio);
                    ShowToast(Services.Loc.F("Toast_RadioSongs", "Radio: {0} songs", radio.Count));
                    return;
                }

                // Fallback: search with Music filter for similar songs
                string query = track.Title + " " + track.ChannelName + " similar songs";
                // Use Music/Songs filter param
                var results = await InnerTubeClient.SearchAsync(query, 25, "EgWKAQIIAWoKEAMQBBAKEAkQBQ%3D%3D");
                
                if (results == null || results.Count == 0)
                {
                    // Fallback: search without filter
                    results = await InnerTubeClient.SearchAsync(track.Title + " " + track.ChannelName, 25);
                }

                if (results != null && results.Count > 0)
                {
                    // Filter out non-music results
                    var musicResults = results.Where(t => !t.VideoId.StartsWith("CHANNEL:") && !t.VideoId.StartsWith("PLAYLIST:")).ToList();
                    
                    if (musicResults.Count > 0)
                    {
                        // Put the original track first, then radio results (excluding duplicates)
                        foreach (var t in musicResults)
                        {
                            if (t.VideoId != track.VideoId)
                                radio.Add(t);
                        }

                        // Auto-play from the original track
                        PlayTrack(track, radio);
                        ShowToast(Services.Loc.F("Toast_RadioSongs", "Radio: {0} songs", radio.Count));
                    }
                    else
                    {
                        ShowToast(Services.Loc.T("Toast_NoRadioResults", "No radio results found"));
                    }
                }
                else
                {
                    ShowToast(Services.Loc.T("Toast_NoRadioResults", "No radio results found"));
                }
            }
            catch
            {
                ShowToast(Services.Loc.T("Toast_RadioFailed", "Failed to load radio"));
            }
        }

        // ══════════════════════════════════════════
        // Now Playing Radio — from Now Playing menu
        // ══════════════════════════════════════════
        private void MenuGoToRadioNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            NowPlayingMenuDialog.Hide();
            if (currentTrack != null)
            {
                _bottomSheetTrack = currentTrack;
                BottomSheetGoToRadio_Click(null, null);
            }
        }

        // ══════════════════════════════════════════
        // QUEUE MANAGEMENT — Move Up / Move Down / Remove
        // ══════════════════════════════════════════
        private void QueueMoveUp_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            var track = btn.DataContext as YouTubeTrack;
            if (track == null) return;

            int idx = currentQueueTracks.IndexOf(track);
            if (idx > 0)
            {
                currentQueueTracks.Move(idx, idx - 1);
                UpdateQueueActiveState();
                SyncQueueToBackground(false);
            }
        }

        private void QueueMoveDown_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            var track = btn.DataContext as YouTubeTrack;
            if (track == null) return;

            int idx = currentQueueTracks.IndexOf(track);
            if (idx >= 0 && idx < currentQueueTracks.Count - 1)
            {
                currentQueueTracks.Move(idx, idx + 1);
                UpdateQueueActiveState();
                SyncQueueToBackground(false);
            }
        }

        private void QueueRemove_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            if (btn == null) return;
            var track = btn.DataContext as YouTubeTrack;
            if (track == null) return;

            // Don't remove currently playing track
            if (currentTrack != null && track.VideoId == currentTrack.VideoId)
            {
                ShowToast(Services.Loc.T("Toast_CantRemoveCurrent", "Can't remove current track"));
                return;
            }

            currentQueueTracks.Remove(track);
            UpdateQueueActiveState();
            SyncQueueToBackground(false);
            ShowToast(Services.Loc.T("Toast_RemovedFromQueue", "Removed from queue"));
        }

        // ══════════════════════════════════════════
        // SONG CREDITS DIALOG
        // ══════════════════════════════════════════
        private async void MenuSongCreditsNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            NowPlayingMenuDialog.Hide();
            var track = currentTrack;
            if (track == null) return;

            SongCreditsDialog.ShowLoading(track.Title, track.AlbumName);

            try
            {
                var credits = await InnerTubeClient.GetSongCreditsAsync(
                    track.VideoId,
                    track.Title,
                    track.ChannelName,
                    track.CreditsBrowseId,
                    track.AlbumName);

                SongCreditsDialog.ShowCredits(credits, track.ChannelName);
            }
            catch { }
            finally
            {
                SongCreditsDialog.EndLoading();
            }
        }

        private void MenuLiveDebug_Click(object sender, RoutedEventArgs e)
        {
            CloseNowPlayingMenu_Click(null, null);
            LiveDebugDialog.Open();
        }

        private void MenuCommentsNowPlaying_Click(object sender, RoutedEventArgs e)
        {
            NowPlayingMenuDialog.Hide();
            OpenCommentsForCurrentTrack();
        }

        private void DockComments_Tapped(object sender, TappedRoutedEventArgs e)
        {
            OpenCommentsForCurrentTrack();
        }

        private void OpenCommentsForCurrentTrack()
        {
            var track = currentTrack;
            if (track == null) return;
            CommentsSheetDialog.OpenForTrack(track);
        }

        private void CommentsSheet_SeekRequested(object sender, double targetSeconds)
        {
            try
            {
                if (_appMediaPlayer == null || _appMediaPlayer.CurrentState == MediaPlayerState.Closed) return;

                var mgr = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
                if (mgr.InRoom && !mgr.IsHost)
                {
                    ShowToast(Services.Loc.T("Toast_OnlyHostSeek", "Only host can seek"));
                    return;
                }

                double totalSec = 0;
                try { totalSec = _appMediaPlayer.NaturalDuration.TotalSeconds; } catch { }
                if (totalSec <= 0 || targetSeconds < 0 || targetSeconds >= totalSec) return;

                _lastSeekTarget = TimeSpan.FromSeconds(targetSeconds);
                _lastSeekTimestamp = DateTime.UtcNow;
                _appMediaPlayer.Position = TimeSpan.FromSeconds(targetSeconds);
                OnSeekOccurredAsHost((long)_appMediaPlayer.Position.TotalMilliseconds);

                if (currentLyrics != null && currentLyrics.Count > 0)
                {
                    var seekTime = ApplyLyricsOffset(TimeSpan.FromSeconds(targetSeconds));
                    int newIdx = FindLyricIndexAt(seekTime);
                    if (newIdx >= 0 && newIdx < currentLyrics.Count)
                    {
                        int oldIdx = currentLyricIndex;
                        currentLyricIndex = newIdx;
                        ForceUpdateLyricUI(oldIdx);
                    }
                }
            }
            catch { }
        }

        private void CommentsSheet_SignInRequested(object sender, EventArgs e)
        {
            LoginCookie_Click(null, null);
        }

        private void CommentsSheet_ToastRequested(object sender, string message)
        {
            ShowToast(message);
        }

        private void LiveDebugDialog_ToastRequested(object sender, string message)
        {
            ShowToast(message);
        }

        #region Apple Music NowPlaying Logic (Task 5)
        private void ApplyNowPlayingStyle()
        {
            var styleVal = Windows.Storage.ApplicationData.Current.LocalSettings.Values["NowPlayingStyle"];
            int npStyle = 0;
            if (styleVal != null)
            {
                if (styleVal is int) npStyle = (int)styleVal;
                else if (styleVal is string) int.TryParse((string)styleVal, out npStyle);
            }
            _isAppleMusicStyle = (npStyle == 1);

            var amVis = _isAppleMusicStyle ? Visibility.Visible : Visibility.Collapsed;
            var spVis = _isAppleMusicStyle ? Visibility.Collapsed : Visibility.Visible;

            // Background
            if (DefaultNowPlayingBackground != null) DefaultNowPlayingBackground.Visibility = spVis;
            if (AppleMusicBackdrop != null) AppleMusicBackdrop.Visibility = amVis;
            if (AppleMusicWash != null) AppleMusicWash.Visibility = amVis;
            if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Visibility = amVis;

            // Header vs Grabber
            if (AppleMusicGrabber != null) AppleMusicGrabber.Visibility = amVis;
            if (DefaultNowPlayingHeader != null) DefaultNowPlayingHeader.Visibility = spVis;

            if (NowPlayingPivot != null)
            {
                if (_isAppleMusicStyle)
                {
                    Grid.SetRow(NowPlayingPivot, 0);
                    Grid.SetRowSpan(NowPlayingPivot, 2);
                    NowPlayingPivot.Padding = new Thickness(0, 48, 0, 0);
                }
                else
                {
                    Grid.SetRow(NowPlayingPivot, 1);
                    Grid.SetRowSpan(NowPlayingPivot, 1);
                    NowPlayingPivot.Padding = new Thickness(0);
                }
            }

            // Player page art
            if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Visibility = spVis;
            if (AppleMusicArtworkGrid != null)
                AppleMusicArtworkGrid.Visibility = (_isAppleMusicStyle && (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0)) ? Visibility.Visible : Visibility.Collapsed;
            if (BigCoverRectangle != null) BigCoverRectangle.Visibility = spVis;
            if (BigCoverShadow != null) BigCoverShadow.Visibility = spVis;

            // Controls
            bool isMainPage = NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0;
            if (AppleMusicBottomCluster != null) AppleMusicBottomCluster.Visibility = amVis;
            if (DefaultNowPlayingControls != null) DefaultNowPlayingControls.Visibility = spVis;
            if (AppleMusicMainTitleRow != null)
                AppleMusicMainTitleRow.Visibility = isMainPage ? amVis : Visibility.Collapsed;
            if (AppleMusicLyricStripBorder != null)
                AppleMusicLyricStripBorder.Visibility = isMainPage ? amVis : Visibility.Collapsed;

            // Compact headers & lyrics bottom fade
            if (AppleMusicLyricsHeader != null) AppleMusicLyricsHeader.Visibility = amVis;
            if (AppleMusicQueueHeader != null) AppleMusicQueueHeader.Visibility = amVis;
            if (AppleMusicQueuePills != null) AppleMusicQueuePills.Visibility = amVis;
            if (LyricsBottomFadeRect != null) LyricsBottomFadeRect.Visibility = spVis;

            if (_isAppleMusicStyle)
            {
                UpdateAppleMusicCompactHeaders();
                if (currentTrack != null && !string.IsNullOrEmpty(currentTrack.ThumbnailUrl))
                {
                    try
                    {
                        string amThumb = GetAppleMusicThumbnail(currentTrack.ThumbnailUrl);
                        var cachedFaded = Services.LumiaBlurHelper.GetCachedFaded(amThumb);
                        var cachedBackdrop = Services.LumiaBlurHelper.GetCached(amThumb);
                        if (cachedBackdrop != null && AppleMusicBackdrop != null)
                        {
                            AppleMusicBackdrop.Source = cachedBackdrop;
                        }
                        if (cachedFaded != null)
                        {
                            if (AppleMusicArtwork != null) AppleMusicArtwork.Source = cachedFaded;
                            if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Collapsed;
                        }
                        else
                        {
                            var amBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                            amBmp.DecodePixelWidth = Services.MemoryHelper.IsLowMemoryDevice ? 320 : 480;
                            amBmp.UriSource = new Uri(amThumb, UriKind.Absolute);
                            amBmp.ImageFailed += (s, args) =>
                            {
                                try
                                {
                                    if (amThumb.Contains("maxresdefault.jpg"))
                                    {
                                        amBmp.UriSource = new Uri(amThumb.Replace("maxresdefault.jpg", "hqdefault.jpg"), UriKind.Absolute);
                                    }
                                }
                                catch { }
                            };
                            if (AppleMusicArtwork != null) AppleMusicArtwork.Source = amBmp;
                            if (AppleMusicArtworkFade != null) AppleMusicArtworkFade.Visibility = Visibility.Visible;
                        }
                    }
                    catch { }

                    var ignoredBg = UpdateAppleMusicBackdropAsync(currentTrack.ThumbnailUrl, _currentGradientColor);
                }

                if (AppleMusicVolumeSlider != null)
                {
                    try
                    {
                        double vol = _appMediaPlayer != null ? _appMediaPlayer.Volume : Windows.Media.Playback.BackgroundMediaPlayer.Current.Volume;
                        AppleMusicVolumeSlider.Value = vol * 100.0;
                    }
                    catch { }
                }

                if (AppleMusicSlider != null && _appMediaPlayer != null)
                {
                    try
                    {
                        var dur = _appMediaPlayer.NaturalDuration;
                        var pos = _appMediaPlayer.Position;
                        AppleMusicSlider.Maximum = dur.TotalSeconds;
                        AppleMusicSlider.Value = pos.TotalSeconds;
                        if (AppleMusicCurrentTime != null) AppleMusicCurrentTime.Text = pos.ToString(@"m\:ss");
                        if (AppleMusicRemainingTime != null && dur.TotalSeconds > 0)
                        {
                            var remain = Math.Max(0, dur.TotalSeconds - pos.TotalSeconds);
                            AppleMusicRemainingTime.Text = "-" + string.Format("{0}:{1:D2}", (int)remain / 60, (int)remain % 60);
                        }
                    }
                    catch { }
                }

                var settings = Windows.Storage.ApplicationData.Current.LocalSettings;
                bool isShuffle = settings.Values.ContainsKey("ShuffleMode") ? (bool)settings.Values["ShuffleMode"] : false;
                int repeatMode = settings.Values.ContainsKey("RepeatMode") ? (int)settings.Values["RepeatMode"] : 0;
                UpdateAppleMusicQueuePillsUI(isShuffle, repeatMode);
            }

            UpdateDockActiveState(NowPlayingPivot != null ? (NowPlayingPivot.SelectedIndex == 0 ? -1 : NowPlayingPivot.SelectedIndex) : -1);
            UpdateAppleMusicQualityUI();
            UpdateAppleMusicBackdropLayers();
            UpdateLyricsOffsetUI();
            if (!_isAppleMusicStyle)
            {
                StopLyricsStagger();
                StopAppleMusicLyricStripTransition();
                StopAppleMusicLyricStripMarquee();
                StopAppleMusicOutputFade();
                _stripWasVisibleOnScreen = false;
            }
            else
            {
                EnsureAudioOutputHooks();
                RefreshAppleMusicOutputLabelAsync();
                if (NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0)
                {
                    TimeSpan stripPos = TimeSpan.Zero;
                    try { if (_appMediaPlayer != null) stripPos = _appMediaPlayer.Position; } catch { }
                    UpdateAppleMusicLyricStrip(ApplyLyricsOffset(stripPos), force: true);
                }
            }
            UpdateLyricsFadeColors(_currentGradientColor);
            UpdateLyricsVisualState();
            RefreshRegularLyricsContainers();
            UpdateWordTimerState();
            UpdateAppleMusicLyricsPadding();
            UpdateLyricsAutoHideForCurrentTab();
            UpdateCanvasControlsAutoHideState();

            if (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible)
            {
                StopTitleMarquee();
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
            }
        }

        private void DockLyrics_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (NowPlayingPivot == null) return;
            if (NowPlayingPivot.SelectedIndex == 1)
            {
                NowPlayingPivot.SelectedIndex = 0;
                UpdateDockActiveState(-1);
            }
            else
            {
                NowPlayingPivot.SelectedIndex = 1;
                UpdateDockActiveState(1);
            }
        }

        private void DockQueue_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (NowPlayingPivot == null) return;
            if (NowPlayingPivot.SelectedIndex == 2)
            {
                NowPlayingPivot.SelectedIndex = 0;
                UpdateDockActiveState(-1);
            }
            else
            {
                NowPlayingPivot.SelectedIndex = 2;
                UpdateDockActiveState(2);
            }
        }

        private async void DockCast_Tapped(object sender, TappedRoutedEventArgs e)
        {
            try
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings-bluetooth:"));
            }
            catch
            {
                try
                {
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth"));
                }
                catch { }
            }
        }

        private void DockListenTogether_Tapped(object sender, TappedRoutedEventArgs e)
        {
            OpenListenTogetherView();
        }

        private void AppleMusicDockHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (AppleMusicDockHost == null || e.NewSize.Width <= 0) return;

            // SimpMusic AppleMusicShared.kt AppleMusicActionRow: segmentWidth in [36..64], edgeInset = (maxWidth - content) / 4
            const double dockBtnSize = 40.0;
            const double dividersWidth = 2.0;
            const double minGapBudget = 16.0;
            double maxW = e.NewSize.Width;
            double segW = Math.Max(36.0, Math.Min(64.0, Math.Floor((maxW - dockBtnSize * 2.0 - dividersWidth - minGapBudget) / 3.0)));
            double contentW = dockBtnSize * 2.0 + segW * 3.0 + dividersWidth;
            double edgeInset = Math.Max(0.0, Math.Round((maxW - contentW) / 4.0, 1));

            if (DockCastBtn != null && Math.Abs(DockCastBtn.Width - segW) > 0.2) DockCastBtn.Width = segW;
            if (DockListenTogetherBtn != null && Math.Abs(DockListenTogetherBtn.Width - segW) > 0.2) DockListenTogetherBtn.Width = segW;
            if (DockCommentsBtn != null && Math.Abs(DockCommentsBtn.Width - segW) > 0.2) DockCommentsBtn.Width = segW;

            var targetPad = new Thickness(edgeInset, 0, edgeInset, 0);
            if (AppleMusicDockHost.Padding != targetPad)
            {
                AppleMusicDockHost.Padding = targetPad;
            }
        }

        // ── Audio Output Caption (Option 1: MediaDevice / AudioRoutingManager / FriendlyName) ──
        private bool _audioOutputHooksAttached = false;
        private int _outputDetectSeq = 0;
        private int _outputFadeGen = 0;
        private Storyboard _outputFadeSb;
        private Windows.Phone.Media.Devices.AudioRoutingManager _routingManager;

        private void EnsureAudioOutputHooks()
        {
            if (_audioOutputHooksAttached) return;
            _audioOutputHooksAttached = true;
            try
            {
                Windows.Media.Devices.MediaDevice.DefaultAudioRenderDeviceChanged += MediaDevice_DefaultAudioRenderDeviceChanged;
            }
            catch { }
            try
            {
                _routingManager = Windows.Phone.Media.Devices.AudioRoutingManager.GetDefault();
                if (_routingManager != null)
                {
                    _routingManager.AudioEndpointChanged += RoutingManager_AudioEndpointChanged;
                }
            }
            catch { _routingManager = null; }
        }

        private void MediaDevice_DefaultAudioRenderDeviceChanged(object sender, Windows.Media.Devices.DefaultAudioRenderDeviceChangedEventArgs args)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (_isAppleMusicStyle && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible)
                {
                    RefreshAppleMusicOutputLabelAsync();
                }
            });
        }

        private void RoutingManager_AudioEndpointChanged(Windows.Phone.Media.Devices.AudioRoutingManager sender, object args)
        {
            var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (_isAppleMusicStyle && NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible)
                {
                    RefreshAppleMusicOutputLabelAsync();
                }
            });
        }

        private static string GetLocalDeviceSpeakerLabel()
        {
            try
            {
                var eas = new Windows.Security.ExchangeActiveSyncProvisioning.EasClientDeviceInformation();
                if (!string.IsNullOrWhiteSpace(eas.FriendlyName) &&
                    !string.Equals(eas.FriendlyName.Trim(), "Windows Phone", StringComparison.OrdinalIgnoreCase))
                {
                    return eas.FriendlyName.Trim();
                }
            }
            catch { }
            return Services.Loc.T("Output_PhoneSpeaker", "Phone speaker");
        }

        private static bool IsGenericAudioDeviceName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string lower = name.Trim().ToLowerInvariant();
            return lower == "speaker" || lower == "speakers"
                || lower == "phone" || lower == "phone speaker"
                || lower == "audio endpoint" || lower == "default"
                || lower == "bluetooth" || lower == "bluetooth audio"
                || lower == "headphone" || lower == "headphones"
                || lower == "headset";
        }

        private async void RefreshAppleMusicOutputLabelAsync()
        {
            if (!_isAppleMusicStyle || AppleMusicOutputText == null) return;
            int seq = ++_outputDetectSeq;

            try
            {
                string endpointName = null;
                try
                {
                    string renderId = Windows.Media.Devices.MediaDevice.GetDefaultAudioRenderId(Windows.Media.Devices.AudioDeviceRole.Default);
                    if (!string.IsNullOrEmpty(renderId))
                    {
                        var info = await Windows.Devices.Enumeration.DeviceInformation.CreateFromIdAsync(renderId);
                        if (seq != _outputDetectSeq) return;
                        if (info != null && !string.IsNullOrWhiteSpace(info.Name))
                        {
                            endpointName = info.Name.Trim();
                        }
                    }
                }
                catch { }

                if (seq != _outputDetectSeq) return;

                string label = null;
                bool handledByRouting = false;
                try
                {
                    var mgr = _routingManager ?? Windows.Phone.Media.Devices.AudioRoutingManager.GetDefault();
                    if (mgr != null)
                    {
                        var ep = mgr.GetAudioEndpoint();
                        if (ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.Bluetooth ||
                            ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.BluetoothWithNoiseAndEchoCancellation ||
                            ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.BluetoothPreferred)
                        {
                            label = !IsGenericAudioDeviceName(endpointName)
                                ? endpointName
                                : Services.Loc.T("Output_Bluetooth", "Bluetooth audio");
                            handledByRouting = true;
                        }
                        else if (ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.WiredHeadset ||
                                 ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.WiredHeadsetSpeakerOnly)
                        {
                            label = Services.Loc.T("Output_WiredHeadset", "Wired headphones");
                            handledByRouting = true;
                        }
                        else if (ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.Speakerphone ||
                                 ep == Windows.Phone.Media.Devices.AudioRoutingEndpoint.Earpiece)
                        {
                            label = GetLocalDeviceSpeakerLabel();
                            handledByRouting = true;
                        }
                    }
                }
                catch { }

                if (!handledByRouting)
                {
                    if (!string.IsNullOrEmpty(endpointName))
                    {
                        string lower = endpointName.ToLowerInvariant();
                        if (lower.Contains("bluetooth") || lower.Contains("hands-free") || lower.Contains("a2dp"))
                        {
                            label = !IsGenericAudioDeviceName(endpointName)
                                ? endpointName
                                : Services.Loc.T("Output_Bluetooth", "Bluetooth audio");
                        }
                        else if (lower.Contains("headphone") || lower.Contains("headset"))
                        {
                            label = Services.Loc.T("Output_WiredHeadset", "Wired headphones");
                        }
                        else
                        {
                            label = GetLocalDeviceSpeakerLabel();
                        }
                    }
                    else
                    {
                        label = GetLocalDeviceSpeakerLabel();
                    }
                }

                SetAppleMusicOutputText(label);
            }
            catch { }
        }

        private void StopAppleMusicOutputFade()
        {
            _outputFadeGen++;
            if (_outputFadeSb != null)
            {
                try { _outputFadeSb.Stop(); } catch { }
                _outputFadeSb = null;
            }
            if (AppleMusicOutputText != null)
            {
                AppleMusicOutputText.Opacity = 1.0;
            }
        }

        private void SetAppleMusicOutputText(string label)
        {
            if (AppleMusicOutputText == null) return;
            string next = label ?? "";
            string prev = AppleMusicOutputText.Text ?? "";
            if (string.Equals(prev, next, StringComparison.Ordinal)) return;

            bool shouldFade = !string.IsNullOrEmpty(prev)
                           && NowPlayingView != null
                           && NowPlayingView.Visibility == Visibility.Visible
                           && _isAppleMusicStyle;
            if (!shouldFade)
            {
                StopAppleMusicOutputFade();
                AppleMusicOutputText.Text = next;
                return;
            }

            _outputFadeGen++;
            int gen = _outputFadeGen;
            if (_outputFadeSb != null)
            {
                try { _outputFadeSb.Stop(); } catch { }
                _outputFadeSb = null;
            }

            var fadeOut = new DoubleAnimation
            {
                From = AppleMusicOutputText.Opacity,
                To = 0.0,
                Duration = TimeSpan.FromMilliseconds(150),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(fadeOut, AppleMusicOutputText);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");

            var sbOut = new Storyboard();
            sbOut.Children.Add(fadeOut);
            sbOut.Completed += (s, e) =>
            {
                if (gen != _outputFadeGen || AppleMusicOutputText == null) return;
                try { sbOut.Stop(); } catch { }
                AppleMusicOutputText.Opacity = 0.0;
                AppleMusicOutputText.Text = next;

                var fadeIn = new DoubleAnimation
                {
                    From = 0.0,
                    To = 1.0,
                    Duration = TimeSpan.FromMilliseconds(150),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(fadeIn, AppleMusicOutputText);
                Storyboard.SetTargetProperty(fadeIn, "Opacity");

                var sbIn = new Storyboard();
                sbIn.Children.Add(fadeIn);
                sbIn.Completed += (s2, e2) =>
                {
                    if (gen != _outputFadeGen || AppleMusicOutputText == null) return;
                    _outputFadeSb = null;
                    AppleMusicOutputText.Opacity = 1.0;
                    try { sbIn.Stop(); } catch { }
                };
                _outputFadeSb = sbIn;
                sbIn.Begin();
            };

            _outputFadeSb = sbOut;
            sbOut.Begin();
        }

        private static readonly SolidColorBrush _dockInactiveBg = new SolidColorBrush(Windows.UI.Colors.Transparent);
        private static readonly SolidColorBrush _dockInactiveIcon = new SolidColorBrush(Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush _capsuleHighlightBg = new SolidColorBrush(Windows.UI.Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush _pillInactiveBg = new SolidColorBrush(Windows.UI.Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));

        private void UpdateAppleMusicQueuePillsUI()
        {
            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings;
                bool isShuffle = settings.Values.ContainsKey("ShuffleMode") ? (bool)settings.Values["ShuffleMode"] : false;
                int repeatMode = settings.Values.ContainsKey("RepeatMode") ? (int)settings.Values["RepeatMode"] : 0;
                UpdateAppleMusicQueuePillsUI(isShuffle, repeatMode);
            }
            catch { }
        }

        private void UpdateAppleMusicQueuePillsUI(bool isShuffle, int repeatMode)
        {
            var white = Windows.UI.Colors.White;
            var black = Windows.UI.Colors.Black;
            var activeBg = new SolidColorBrush(LerpColor(_currentGradientColor, white, 0.75));
            var activeFg = new SolidColorBrush(LerpColor(_currentGradientColor, black, 0.6));

            if (AppleMusicShufflePill != null) AppleMusicShufflePill.Background = isShuffle ? activeBg : _pillInactiveBg;
            if (AppleMusicShuffleIcon != null) AppleMusicShuffleIcon.Foreground = isShuffle ? activeFg : _whiteBrush;

            bool repActive = repeatMode != 0;
            if (AppleMusicRepeatPill != null) AppleMusicRepeatPill.Background = repActive ? activeBg : _pillInactiveBg;
            if (AppleMusicRepeatIcon != null)
            {
                AppleMusicRepeatIcon.Glyph = repeatMode == 2 ? "\uE1CC" : "\uE1CD";
                AppleMusicRepeatIcon.Foreground = repActive ? activeFg : _whiteBrush;
            }
        }

        private void UpdateDockActiveState(int viewIndex)
        {
            if (!_isAppleMusicStyle) return;

            var white = Windows.UI.Colors.White;
            var black = Windows.UI.Colors.Black;
            var activeBg = new SolidColorBrush(LerpColor(_currentGradientColor, white, 0.75));
            var activeIcon = new SolidColorBrush(LerpColor(_currentGradientColor, black, 0.6));

            if (DockLyricsBtn != null)
            {
                DockLyricsBtn.Background = viewIndex == 1 ? activeBg : _dockInactiveBg;
                if (DockLyricsPath != null) DockLyricsPath.Fill = viewIndex == 1 ? activeIcon : _dockInactiveIcon;
            }
            if (DockCastBtn != null)
            {
                DockCastBtn.Background = _dockInactiveBg;
                if (DockCastPath != null) DockCastPath.Fill = _dockInactiveIcon;
            }
            if (DockListenTogetherBtn != null)
            {
                bool inRoom = false;
                try { inRoom = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance.InRoom; } catch { }
                DockListenTogetherBtn.Background = inRoom ? _capsuleHighlightBg : _dockInactiveBg;
                if (DockListenTogetherPath != null) DockListenTogetherPath.Fill = inRoom ? _whiteBrush : _dockInactiveIcon;
            }
            if (DockCommentsBtn != null)
            {
                DockCommentsBtn.Background = _dockInactiveBg;
                if (DockCommentsPath != null) DockCommentsPath.Fill = _dockInactiveIcon;
            }
            if (DockQueueBtn != null)
            {
                DockQueueBtn.Background = viewIndex == 2 ? activeBg : _dockInactiveBg;
                if (DockQueuePath != null) DockQueuePath.Fill = viewIndex == 2 ? activeIcon : _dockInactiveIcon;
            }
        }

        private void AppleMusicVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            try
            {
                double vol = e.NewValue / 100.0;
                if (_appMediaPlayer != null)
                {
                    _appMediaPlayer.Volume = vol;
                }
                else
                {
                    Windows.Media.Playback.BackgroundMediaPlayer.Current.Volume = vol;
                }
                Windows.Storage.ApplicationData.Current.LocalSettings.Values["UserVolume"] = vol;
            }
            catch { }
        }

        private void UpdateAppleMusicCompactHeaders()
        {
            if (!_isAppleMusicStyle || currentTrack == null) return;

            var title = currentTrack.Title ?? "";
            var artist = currentTrack.ChannelName ?? "";

            if (AppleMusicMainTitle != null) AppleMusicMainTitle.Text = title;
            if (AppleMusicMainArtist != null) AppleMusicMainArtist.Text = artist;
            if (AppleMusicLyricsTitle != null) AppleMusicLyricsTitle.Text = title;
            if (AppleMusicLyricsArtist != null) AppleMusicLyricsArtist.Text = artist;
            if (AppleMusicQueueTitle != null) AppleMusicQueueTitle.Text = title;
            if (AppleMusicQueueArtist != null) AppleMusicQueueArtist.Text = artist;

            if (NowPlayingView != null && NowPlayingView.Visibility == Visibility.Visible && NowPlayingPivot != null && NowPlayingPivot.SelectedIndex == 0)
            {
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () => StartTitleMarquee());
            }

            if (BigCoverImage != null && BigCoverImage.ImageSource != null)
            {
                if (AppleMusicLyricsThumb != null) AppleMusicLyricsThumb.ImageSource = BigCoverImage.ImageSource;
                if (AppleMusicQueueThumb != null) AppleMusicQueueThumb.ImageSource = BigCoverImage.ImageSource;
            }
            else if (currentTrack != null && !string.IsNullOrEmpty(currentTrack.ThumbnailUrl))
            {
                try
                {
                    var thumbBmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                    thumbBmp.DecodePixelWidth = 100;
                    thumbBmp.UriSource = new Uri(GetSquareThumbnail(currentTrack.ThumbnailUrl), UriKind.Absolute);
                    if (AppleMusicLyricsThumb != null) AppleMusicLyricsThumb.ImageSource = thumbBmp;
                    if (AppleMusicQueueThumb != null) AppleMusicQueueThumb.ImageSource = thumbBmp;
                }
                catch { }
            }

            bool isFav = favoriteTracks.Any(t => t.VideoId == currentTrack.VideoId);
            UpdateHeartButtonsUI(isFav);
        }

        private void QueueInfoPill_Tapped(object sender, TappedRoutedEventArgs e)
        {
            OpenNowPlayingMenu_Click(sender, e);
        }

        private void QueueAddPill_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (currentTrack == null) return;
            _trackPendingForPlaylist = currentTrack;
            DialogPlaylistList.ItemsSource = _youtubeUserPlaylists;
            ShowAddToPlaylistDialog();
        }

        // ---------- Apple Music Slider Inflate Animation ----------
        private Windows.UI.Xaml.Shapes.Rectangle _amTrackRect;
        private Windows.UI.Xaml.Shapes.Rectangle _amDecreaseRect;
        private Windows.UI.Xaml.Shapes.Rectangle _amVolTrackRect;
        private Windows.UI.Xaml.Shapes.Rectangle _amVolDecreaseRect;

        private void AnimateSliderInflate(Slider slider, bool inflate)
        {
            try
            {
                Windows.UI.Xaml.Shapes.Rectangle trackRect, decreaseRect;
                if (slider == AppleMusicSlider)
                {
                    if (_amTrackRect == null) _amTrackRect = FindChildByName(slider, "HorizontalTrackRect") as Windows.UI.Xaml.Shapes.Rectangle;
                    if (_amDecreaseRect == null) _amDecreaseRect = FindChildByName(slider, "HorizontalDecreaseRect") as Windows.UI.Xaml.Shapes.Rectangle;
                    trackRect = _amTrackRect;
                    decreaseRect = _amDecreaseRect;
                }
                else
                {
                    if (_amVolTrackRect == null) _amVolTrackRect = FindChildByName(slider, "HorizontalTrackRect") as Windows.UI.Xaml.Shapes.Rectangle;
                    if (_amVolDecreaseRect == null) _amVolDecreaseRect = FindChildByName(slider, "HorizontalDecreaseRect") as Windows.UI.Xaml.Shapes.Rectangle;
                    trackRect = _amVolTrackRect;
                    decreaseRect = _amVolDecreaseRect;
                }
                if (trackRect == null || decreaseRect == null) return;

                double targetH = inflate ? 16.8 : 8.4;
                double targetR = inflate ? 8.4 : 4.2;
                var duration = new Duration(TimeSpan.FromMilliseconds(inflate ? 200 : 300));
                var easing = new CubicEase { EasingMode = inflate ? EasingMode.EaseOut : EasingMode.EaseInOut };

                var sb = new Storyboard();
                foreach (var rect in new[] { trackRect, decreaseRect })
                {
                    var ah = new DoubleAnimation { To = targetH, Duration = duration, EasingFunction = easing, EnableDependentAnimation = true };
                    Storyboard.SetTarget(ah, rect);
                    Storyboard.SetTargetProperty(ah, "Height");
                    sb.Children.Add(ah);

                    var arx = new DoubleAnimation { To = targetR, Duration = duration, EasingFunction = easing, EnableDependentAnimation = true };
                    Storyboard.SetTarget(arx, rect);
                    Storyboard.SetTargetProperty(arx, "RadiusX");
                    sb.Children.Add(arx);

                    var ary = new DoubleAnimation { To = targetR, Duration = duration, EasingFunction = easing, EnableDependentAnimation = true };
                    Storyboard.SetTarget(ary, rect);
                    Storyboard.SetTargetProperty(ary, "RadiusY");
                    sb.Children.Add(ary);
                }
                sb.Begin();
            }
            catch { }
        }

        private DependencyObject FindChildByName(DependencyObject parent, string name)
        {
            int count = Windows.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = Windows.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
                var fe = child as FrameworkElement;
                if (fe != null && fe.Name == name) return child;
                var result = FindChildByName(child, name);
                if (result != null) return result;
            }
            return null;
        }

        private void AppleMusicSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender == AppleMusicSlider)
            {
                _isSliderManipulating = true;
            }
            AnimateSliderInflate(sender as Slider, true);
        }

        private void AppleMusicSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            AnimateSliderInflate(sender as Slider, false);

            // Seek logic — only for the seek slider, not the volume slider
            if (sender == AppleMusicSlider)
            {
                if (!_isSliderManipulating) return;
                _isSliderManipulating = false;
                try
                {
                    if (_appMediaPlayer != null && _appMediaPlayer.CurrentState != MediaPlayerState.Closed)
                    {
                        var mgr = YTMusicWP.Services.ListenTogether.ListenTogetherManager.Instance;
                        if (mgr.InRoom && !mgr.IsHost)
                        {
                            double curSec = 0;
                            try { curSec = _appMediaPlayer.Position.TotalSeconds; } catch { }
                            if (AppleMusicSlider != null) AppleMusicSlider.Value = curSec;
                            return;
                        }

                        double totalSec = 0;
                        try { totalSec = _appMediaPlayer.NaturalDuration.TotalSeconds; } catch { }
                        if (totalSec > 0)
                        {
                            double seekVal = Math.Min(AppleMusicSlider.Value, Math.Max(0, totalSec - 2));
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
        }
        #endregion

    }
}



