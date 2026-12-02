using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;
using YTMusicWP.Services;
using YTMusicWP.Services.SpotifyCanvas;

namespace YTMusicWP
{
    // ==========================================
    // ANIMATED ARTWORK (Apple Music motion artwork, see AnimatedArtworkService)
    // A muted, looping MediaElement laid over the cover of the player page: over BigCoverRectangle in the default
    // style, over the full-bleed AppleMusicArtwork in the Apple Music style. It stays transparent until the video
    // has really started, so the still cover underneath doubles as its poster. It exists while Now Playing is open
    // (~15-20 MB) and only plays while the player page is on screen and the song is playing.
    // Cost control: decoding starts after the slide-in animation, the rendition matches the cover's pixel size, and
    // flipping to the lyrics / queue page pauses the video instead of tearing it down (which re-downloaded it).
    // ==========================================
    public sealed partial class MainPage
    {
        private MediaElement _artworkVideo;
        private CanvasVideoComponent.CanvasVideoPlayer _artworkPlayer;
        private SwapChainPanel _artworkCanvasPanel;
        private string _artworkVideoId;
        private CancellationTokenSource _artworkCts;
        private DispatcherTimer _artworkRevealTimer;

        /// <summary>
        /// Brings the animated artwork in line with the current state: call on track change, when Now Playing opens,
        /// when the pivot changes page, after resume and when the setting changes. Stops it when it is not wanted.
        /// </summary>
        private async void UpdateAnimatedArtwork()
        {
            var track = currentTrack;
            if (!IsAnimatedArtworkWanted(track))
            {
                StopAnimatedArtwork();
                return;
            }
            if ((_artworkVideo != null || _artworkPlayer != null) && _artworkVideoId == track.VideoId)
            {
                // Same song still loaded: the host may have changed (style switch), or the pivot page
                HostArtworkVideo();
                ApplyArtworkPlayState();
                return;
            }
            // A track change is reported more than once (PlayTrack, then the background player): keep the running lookup
            if (_artworkCts != null && _artworkPendingId == track.VideoId) return;

            StopAnimatedArtwork();
            var cts = new CancellationTokenSource();
            CancellationToken ct = cts.Token;
            _artworkCts = cts;
            _artworkPendingId = track.VideoId;
            string url = null;
            bool fromCanvas = false;
            try
            {
                bool canTryCanvas = SpotifyCanvasService.IsEnabled
                    && SpotifyCanvasService.HasSpDc
                    && track.VideoId != _artworkCanvasFailedId;
                bool canTryAppleMusic = AnimatedArtworkService.IsEnabled;

                // Do not read _appMediaPlayer.NaturalDuration here: right after PlayTrack switches currentTrack,
                // the background player proxy still reports the previous song's NaturalDuration, which causes
                // SpotifyTrackMatcher's +-3s duration filter to reject the new song and miss its Canvas.
                // When track.Duration is empty, 0L lets PickBestMatch rely on title/artist/version matching.
                long fallbackDurMs = 0L;

                if (canTryCanvas && SpotifyCanvasService.PreferCanvasFirst)
                {
                    url = await SpotifyCanvasService.GetLocalCanvasUriAsync(track, fallbackDurMs, ct);
                    if (url != null) fromCanvas = true;
                }

                if (url == null && canTryAppleMusic && !ct.IsCancellationRequested)
                {
                    url = await AnimatedArtworkService.GetVideoUrlAsync(track, ArtworkTargetPixels(), _isAppleMusicStyle, ct);
                }

                if (url == null && canTryCanvas && !SpotifyCanvasService.PreferCanvasFirst && !ct.IsCancellationRequested)
                {
                    url = await SpotifyCanvasService.GetLocalCanvasUriAsync(track, fallbackDurMs, ct);
                    if (url != null) fromCanvas = true;
                }
            }
            catch
            {
                url = null;
                fromCanvas = false;
            }
            finally
            {
                if (_artworkCts == cts)
                {
                    _artworkCts = null;
                    _artworkPendingId = null;
                    _artworkLookedUpId = track.VideoId;
                }
                try { cts.Dispose(); } catch { }
            }
            if (ct.IsCancellationRequested || url == null || currentTrack != track || !IsAnimatedArtworkWanted(track)) return;
            _artworkIsSpotifyCanvas = fromCanvas;
            ShowArtworkVideo(track.VideoId, url);
        }

        private string _artworkPendingId;   // lookup in flight for this song
        private string _artworkLookedUpId;  // last song whose lookup finished (with or without artwork)
        private bool _artworkIsSpotifyCanvas;
        private string _artworkCanvasFailedId; // Canvas decode failed for this song; fall back to Apple Music

        // Song whose animated artwork was dropped because the OS reported high memory use: not restarted for it
        private string _artworkDroppedForMemoryId;

        /// <summary>The OS reports high memory use: the artwork video (~15-20 MB) is the largest thing the page can drop.</summary>
        private void MemoryHelper_HighMemoryPressure(object sender, EventArgs e)
        {
            if (_artworkVideo == null && _artworkPlayer == null && _artworkCts == null) return;
            _artworkDroppedForMemoryId = currentTrack != null ? currentTrack.VideoId : null;
            StopAnimatedArtwork();
        }

        private bool IsAnimatedArtworkWanted(YouTubeTrack track)
        {
            if (track == null) return false;
            bool wantsCanvas = SpotifyCanvasService.IsEnabled && SpotifyCanvasService.HasSpDc && track.VideoId != _artworkCanvasFailedId;
            if (!AnimatedArtworkService.IsEnabled && !wantsCanvas) return false;
            if (track.VideoId == _artworkDroppedForMemoryId) return false; // the next song may try again
            if (NowPlayingView == null || NowPlayingView.Visibility != Visibility.Visible || _isClosingNowPlaying) return false;
            // Default style: Apple Music overlays only a square cover; Spotify Canvas goes fullscreen regardless
            if (!_isAppleMusicStyle && !wantsCanvas && BigCoverRectangle != null && Math.Abs(BigCoverRectangle.Width - BigCoverRectangle.Height) > 4) return false;
            return true;
        }

        /// <summary>Pixel width of the cover on this screen, clamped to 360..486 (the rendition ladder's cheap end).</summary>
        private int ArtworkTargetPixels()
        {
            double scale = 1;
            try { scale = Windows.Graphics.Display.DisplayInformation.GetForCurrentView().RawPixelsPerViewPixel; } catch { }
            double width = Window.Current.Bounds.Width * (_isAppleMusicStyle ? 1.0 : 0.75) * scale;
            return (int)Math.Max(360, Math.Min(486, width));
        }

        private bool IsArtworkOnScreen()
        {
            return NowPlayingPivot == null || NowPlayingPivot.SelectedIndex == 0;
        }

        private bool IsSongPlaying()
        {
            try { return _appMediaPlayer != null && _appMediaPlayer.CurrentState == MediaPlayerState.Playing; }
            catch { return false; }
        }

        /// <summary>Plays the video only while its page is on screen and the song plays; the reveal timer runs only then.</summary>
        private void ApplyArtworkPlayState()
        {
            bool onPlayerPage = IsArtworkOnScreen();
            bool play = IsSongPlaying() && onPlayerPage;

            if (_artworkPlayer != null)
            {
                if (_artworkIsSpotifyCanvas && SpotifyCanvasStage != null)
                {
                    SpotifyCanvasStage.Visibility = onPlayerPage ? Visibility.Visible : Visibility.Collapsed;
                    bool revealed = SpotifyCanvasStage.Opacity >= 1 && onPlayerPage;
                    if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = revealed ? 0 : 1;
                    if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = revealed ? 0 : 1;
                    UpdateBackdropVisibilityForCanvas(revealed);
                }
                try
                {
                    if (play) _artworkPlayer.Play();
                    else _artworkPlayer.Pause();
                }
                catch { }
                return;
            }

            var video = _artworkVideo;
            if (video == null || video.Source == null) return;
            if (_artworkIsSpotifyCanvas && SpotifyCanvasStage != null)
            {
                SpotifyCanvasStage.Visibility = onPlayerPage ? Visibility.Visible : Visibility.Collapsed;
                bool revealed = SpotifyCanvasStage.Opacity >= 1 && onPlayerPage;
                if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = revealed ? 0 : 1;
                if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = revealed ? 0 : 1;
                UpdateBackdropVisibilityForCanvas(revealed);
            }
            try
            {
                if (play) video.Play(); else video.Pause();
            }
            catch { }
            if (_artworkRevealTimer != null)
            {
                bool waitingReveal = _artworkIsSpotifyCanvas
                    ? (SpotifyCanvasStage != null && SpotifyCanvasStage.Opacity < 1)
                    : (video.Opacity < 1);
                if (play && waitingReveal) _artworkRevealTimer.Start();
                else _artworkRevealTimer.Stop();
            }
        }

        private DateTime _nowPlayingShownAt = DateTime.MinValue;
        private const int ArtworkStartDelayMs = 450; // Now Playing slides in over 300 ms

        private static string ResolveLocalMediaPath(string url)
        {
            const string tempPrefix = "ms-appdata:///temp/";
            if (!string.IsNullOrEmpty(url) && url.StartsWith(tempPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string fileName = url.Substring(tempPrefix.Length).Replace('/', '\\');
                return System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, fileName);
            }
            return url;
        }

        private async void ShowArtworkVideo(string videoId, string url)
        {
            if (_artworkIsSpotifyCanvas)
            {
                string localPath = ResolveLocalMediaPath(url);
                var panel = new SwapChainPanel
                {
                    IsHitTestVisible = false,
                    Opacity = 1
                };
                var player = new CanvasVideoComponent.CanvasVideoPlayer();
                player.FirstFrameRendered += ArtworkPlayer_FirstFrameRendered;
                player.PlaybackFailed += ArtworkPlayer_PlaybackFailed;
                _artworkCanvasPanel = panel;
                _artworkPlayer = player;
                _artworkVideoId = videoId;
                HostArtworkVideo();

                int waitCanvas = ArtworkStartDelayMs - (int)(DateTime.UtcNow - _nowPlayingShownAt).TotalMilliseconds;
                if (waitCanvas > 0)
                {
                    await Task.Delay(waitCanvas);
                    if (_artworkPlayer != player) return;
                }

                bool opened = false;
                try
                {
                    opened = await player.OpenAsync(localPath, Math.Min(360, ArtworkTargetPixels()), panel);
                }
                catch
                {
                    opened = false;
                }
                if (_artworkPlayer != player) return;
                if (!opened)
                {
                    HandleCanvasPlaybackFailure(videoId, player.LastError ?? "OpenAsync failed");
                    return;
                }
                SizeArtworkVideo();
                ApplyArtworkPlayState();
                return;
            }

            var video = new MediaElement
            {
                IsMuted = true,
                Volume = 0,
                IsLooping = true,
                AutoPlay = false,
                AudioCategory = AudioCategory.GameEffects,
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false,
                Opacity = 0
            };
            video.MediaOpened += ArtworkVideo_MediaOpened;
            video.MediaEnded += ArtworkVideo_MediaEnded;
            video.MediaFailed += ArtworkVideo_MediaFailed;
            _artworkVideo = video;
            _artworkVideoId = videoId;
            HostArtworkVideo();

            // Opening a video (network + decoder start) during the slide-in animation makes it stutter
            int wait = ArtworkStartDelayMs - (int)(DateTime.UtcNow - _nowPlayingShownAt).TotalMilliseconds;
            if (wait > 0)
            {
                await Task.Delay(wait);
                if (_artworkVideo != video) return; // stopped or replaced meanwhile
            }
            video.Source = new Uri(url);
        }

        /// <summary>Puts the video over the cover of the current style, or fullscreen in SpotifyCanvasStage for Spotify Canvas.</summary>
        private void HostArtworkVideo()
        {
            FrameworkElement visual = (FrameworkElement)_artworkVideo ?? _artworkCanvasPanel;
            if (visual == null) return;

            var fade = EnsureArtworkFade();
            var corners = EnsureArtworkCorners();

            if (_artworkIsSpotifyCanvas && SpotifyCanvasStage != null)
            {
                var fadeParent = fade.Parent as Panel;
                if (fadeParent != null) fadeParent.Children.Remove(fade);
                var cornersParent = corners.Parent as Panel;
                if (cornersParent != null) cornersParent.Children.Remove(corners);

                var current = visual.Parent as Panel;
                if (current != SpotifyCanvasStage)
                {
                    if (current != null) current.Children.Remove(visual);
                    SpotifyCanvasStage.Children.Insert(0, visual);
                }
                visual.Opacity = 1;
                SpotifyCanvasStage.Visibility = IsArtworkOnScreen() ? Visibility.Visible : Visibility.Collapsed;
                if (_isAppleMusicStyle && AppleMusicArtworkGrid != null)
                {
                    Grid.SetRowSpan(AppleMusicArtworkGrid, 2);
                    LayoutAppleMusicArtwork();
                }
                SizeArtworkVideo();
                return;
            }

            if (SpotifyCanvasStage != null)
            {
                SpotifyCanvasStage.Opacity = 0;
                SpotifyCanvasStage.Visibility = Visibility.Collapsed;
            }
            UpdateBackdropVisibilityForCanvas(false);
            if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = 1;
            if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = 1;

            Panel host = _isAppleMusicStyle ? (Panel)AppleMusicArtworkGrid : DefaultNowPlayingArtwork;
            if (host == null) return;

            var currentHost = visual.Parent as Panel;
            if (currentHost != host)
            {
                if (currentHost != null) currentHost.Children.Remove(visual);
                // Directly above the cover image, below everything drawn over it (fades, scrims)
                UIElement cover = _isAppleMusicStyle ? (UIElement)AppleMusicArtwork : BigCoverRectangle;
                int index = host.Children.IndexOf(cover);
                host.Children.Insert(index >= 0 ? index + 1 : host.Children.Count, visual);
            }

            // Bottom fade into the backdrop (Apple Music style only), directly above the video
            var fadeP = fade.Parent as Panel;
            if (!_isAppleMusicStyle)
            {
                if (fadeP != null) fadeP.Children.Remove(fade);
            }
            else if (fadeP != host)
            {
                if (fadeP != null) fadeP.Children.Remove(fade);
                host.Children.Insert(host.Children.IndexOf(visual) + 1, fade);
            }
            fade.Opacity = visual.Opacity;

            // Rounded corners (default style only; the Apple Music artwork is full-bleed)
            var cornersP = corners.Parent as Panel;
            if (_isAppleMusicStyle)
            {
                if (cornersP != null) cornersP.Children.Remove(corners);
            }
            else if (cornersP != host)
            {
                if (cornersP != null) cornersP.Children.Remove(corners);
                host.Children.Insert(host.Children.IndexOf(visual) + 1, corners);
            }
            SizeArtworkVideo();
        }

        private void SpotifyCanvasStage_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_artworkIsSpotifyCanvas) SizeArtworkVideo();
        }

        private void SizeArtworkVideo()
        {
            FrameworkElement visual = (FrameworkElement)_artworkVideo ?? _artworkCanvasPanel;
            if (visual == null) return;

            if (_artworkIsSpotifyCanvas && SpotifyCanvasStage != null)
            {
                double stageW = SpotifyCanvasStage.ActualWidth > 0
                    ? SpotifyCanvasStage.ActualWidth
                    : (NowPlayingView != null && NowPlayingView.ActualWidth > 0 ? NowPlayingView.ActualWidth : Window.Current.Bounds.Width);
                double stageH = SpotifyCanvasStage.ActualHeight > 0
                    ? SpotifyCanvasStage.ActualHeight
                    : (NowPlayingView != null && NowPlayingView.ActualHeight > 0 ? NowPlayingView.ActualHeight : Window.Current.Bounds.Height);
                double vidW = _artworkPlayer != null ? _artworkPlayer.SwapWidth : (_artworkVideo != null ? _artworkVideo.NaturalVideoWidth : 0);
                double vidH = _artworkPlayer != null ? _artworkPlayer.SwapHeight : (_artworkVideo != null ? _artworkVideo.NaturalVideoHeight : 0);

                visual.Margin = new Thickness(0);
                if (visual == _artworkCanvasPanel && stageW > 0 && stageH > 0 && vidW > 0 && vidH > 0)
                {
                    double fillScale = Math.Max(stageW / vidW, stageH / vidH);
                    visual.Width = vidW;
                    visual.Height = vidH;
                    visual.HorizontalAlignment = HorizontalAlignment.Center;
                    visual.VerticalAlignment = VerticalAlignment.Center;
                    visual.RenderTransformOrigin = new Point(0.5, 0.5);
                    visual.RenderTransform = new ScaleTransform { ScaleX = fillScale, ScaleY = fillScale };
                }
                else if (stageW > 0 && stageH > 0 && vidW > 0 && vidH > 0)
                {
                    double fillScale = Math.Max(stageW / vidW, stageH / vidH);
                    visual.Width = Math.Ceiling(vidW * fillScale);
                    visual.Height = Math.Ceiling(vidH * fillScale);
                    visual.HorizontalAlignment = HorizontalAlignment.Center;
                    visual.VerticalAlignment = VerticalAlignment.Center;
                    visual.RenderTransform = null;
                }
                else
                {
                    visual.Width = double.NaN;
                    visual.Height = double.NaN;
                    visual.HorizontalAlignment = HorizontalAlignment.Stretch;
                    visual.VerticalAlignment = VerticalAlignment.Stretch;
                    visual.RenderTransform = null;
                }

                if (stageW > 0 && stageH > 0)
                {
                    SpotifyCanvasStage.Clip = new RectangleGeometry { Rect = new Rect(0, 0, stageW, stageH) };
                }

                double totalH = stageH > 0 ? stageH : Window.Current.Bounds.Height;
                if (totalH > 0)
                {
                    if (SpotifyCanvasTopScrim != null) SpotifyCanvasTopScrim.Height = Math.Round(totalH * 0.22);
                    if (SpotifyCanvasBottomScrim != null) SpotifyCanvasBottomScrim.Height = Math.Round(totalH * 0.65);
                }
                return;
            }

            if (_isAppleMusicStyle)
            {
                double width = AppleMusicArtwork.Width;
                if (double.IsNaN(width) || width <= 0) width = AppleMusicArtworkGrid.ActualWidth;

                double targetHeight = width > 0 ? width : AppleMusicArtwork.Height;
                double natW = _artworkVideo != null ? _artworkVideo.NaturalVideoWidth : (_artworkPlayer != null ? _artworkPlayer.VideoWidth : 0);
                double natH = _artworkVideo != null ? _artworkVideo.NaturalVideoHeight : (_artworkPlayer != null ? _artworkPlayer.VideoHeight : 0);
                bool isPortrait = natW > 0 && natH > natW;

                var parentGrid = AppleMusicArtworkGrid != null ? AppleMusicArtworkGrid.Parent as Grid : null;
                double totalH = parentGrid != null && parentGrid.ActualHeight > 0 ? parentGrid.ActualHeight : Window.Current.Bounds.Height;
                double maxTallH = Math.Floor(totalH * 0.75);

                if (isPortrait && width > 0)
                {
                    double idealTallH = Math.Floor(width * (natH / natW));
                    if (maxTallH > 0) idealTallH = Math.Min(idealTallH, maxTallH);
                    targetHeight = Math.Max(width, idealTallH);
                    if (AppleMusicArtworkGrid != null)
                    {
                        Grid.SetRowSpan(AppleMusicArtworkGrid, 3);
                        AppleMusicArtworkGrid.Height = targetHeight;
                        AppleMusicArtworkGrid.Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, targetHeight) };
                    }
                }
                else
                {
                    LayoutAppleMusicArtwork();
                    double gridH = !double.IsNaN(AppleMusicArtworkGrid.Height) ? AppleMusicArtworkGrid.Height : targetHeight;
                    if (maxTallH > 0 && gridH > maxTallH) gridH = maxTallH;
                    targetHeight = gridH > 0 ? gridH : targetHeight;
                }

                visual.Width = double.NaN;
                visual.Height = targetHeight;
                visual.HorizontalAlignment = HorizontalAlignment.Stretch;
                visual.VerticalAlignment = VerticalAlignment.Top;
                // Fade rows depend on the grid's final size: paint after this layout pass
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, UpdateArtworkFade);
            }
            else
            {
                visual.Width = BigCoverRectangle.Width;
                visual.Height = BigCoverRectangle.Height;
                visual.HorizontalAlignment = BigCoverRectangle.HorizontalAlignment;
                visual.VerticalAlignment = BigCoverRectangle.VerticalAlignment;
                visual.Margin = BigCoverRectangle.Margin;
                if (_artworkCorners != null)
                {
                    _artworkCorners.Width = visual.Width;
                    _artworkCorners.Height = visual.Height;
                    _artworkCorners.HorizontalAlignment = visual.HorizontalAlignment;
                    _artworkCorners.VerticalAlignment = visual.VerticalAlignment;
                    _artworkCorners.Margin = visual.Margin;
                }
                // Colors depend on where the cover ends up: read them after this layout pass
                var ignored = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, UpdateArtworkCornerColors);
            }
        }

        // ── Rounded corners ──
        // WP8.1 can only clip to a plain rectangle (RectangleGeometry has no radius, Border.CornerRadius does not clip
        // children), so the video's corners are covered instead: four "square minus quarter circle" paths painted with
        // the Now Playing background color at the cover's top and bottom edges. The gradient barely changes across a
        // 16 px corner, and the cover's shadow is rounded the same way, so the corner areas hold background only.
        private Grid _artworkCorners;
        private readonly SolidColorBrush _artworkCornerTopBrush = new SolidColorBrush(Colors.Transparent);
        private readonly SolidColorBrush _artworkCornerBottomBrush = new SolidColorBrush(Colors.Transparent);

        private Grid EnsureArtworkCorners()
        {
            if (_artworkCorners != null) return _artworkCorners;
            double r = BigCoverRectangle.RadiusX > 0 ? BigCoverRectangle.RadiusX : 16;
            var grid = new Grid { IsHitTestVisible = false };
            grid.Children.Add(CornerPath(r, HorizontalAlignment.Left, VerticalAlignment.Top, 1, 1, _artworkCornerTopBrush));
            grid.Children.Add(CornerPath(r, HorizontalAlignment.Right, VerticalAlignment.Top, -1, 1, _artworkCornerTopBrush));
            grid.Children.Add(CornerPath(r, HorizontalAlignment.Left, VerticalAlignment.Bottom, 1, -1, _artworkCornerBottomBrush));
            grid.Children.Add(CornerPath(r, HorizontalAlignment.Right, VerticalAlignment.Bottom, -1, -1, _artworkCornerBottomBrush));
            return _artworkCorners = grid;
        }

        /// <summary>
        /// Top-left corner mask (mirrored by <paramref name="sx"/>/<paramref name="sy"/> for the others): the area of an
        /// (r+1)-square outside the cover's arc, overhanging the video edge by 1 px so no video pixel peeks through.
        /// </summary>
        private static Path CornerPath(double r, HorizontalAlignment h, VerticalAlignment v, double sx, double sy, Brush fill)
        {
            double s = r + 1;
            var figure = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
            figure.Segments.Add(new LineSegment { Point = new Point(s, 0) });
            figure.Segments.Add(new LineSegment { Point = new Point(s, 1) });
            figure.Segments.Add(new ArcSegment { Point = new Point(1, s), Size = new Size(r, r), SweepDirection = SweepDirection.Counterclockwise });
            figure.Segments.Add(new LineSegment { Point = new Point(0, s) });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);

            return new Path
            {
                Data = geometry,
                Fill = fill,
                Width = s,
                Height = s,
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Margin = new Thickness(h == HorizontalAlignment.Left ? -1 : 0, v == VerticalAlignment.Top ? -1 : 0,
                                       h == HorizontalAlignment.Right ? -1 : 0, v == VerticalAlignment.Bottom ? -1 : 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform { ScaleX = sx, ScaleY = sy }
            };
        }

        /// <summary>Paints the corner masks with the background gradient's color at the cover's top and bottom edge.</summary>
        private void UpdateArtworkCornerColors()
        {
            var video = _artworkVideo;
            var background = DefaultNowPlayingBackground;
            if (_artworkCorners == null || video == null || background == null || _isAppleMusicStyle) return;
            double height = background.ActualHeight;
            if (height <= 0 || video.ActualHeight <= 0) return;
            try
            {
                var toBackground = video.TransformToVisual(background);
                double top = toBackground.TransformPoint(new Point(0, 0)).Y;
                double bottom = toBackground.TransformPoint(new Point(0, video.ActualHeight)).Y;
                _artworkCornerTopBrush.Color = GradientColorAt(NowPlayingGradient, top / height);
                _artworkCornerBottomBrush.Color = GradientColorAt(NowPlayingGradient, bottom / height);
            }
            catch { }
        }

        /// <summary>Color of a vertical LinearGradientBrush at <paramref name="t"/> (0 = top, 1 = bottom), sRGB interpolation like XAML.</summary>
        private static Color GradientColorAt(LinearGradientBrush brush, double t)
        {
            var stops = brush.GradientStops.OrderBy(s => s.Offset).ToList();
            if (stops.Count == 0) return Colors.Black;
            if (t <= stops[0].Offset) return stops[0].Color;
            for (int i = 1; i < stops.Count; i++)
            {
                if (t <= stops[i].Offset)
                {
                    var a = stops[i - 1];
                    var b = stops[i];
                    double f = b.Offset > a.Offset ? (t - a.Offset) / (b.Offset - a.Offset) : 0;
                    return Color.FromArgb(
                        (byte)Math.Round(a.Color.A + (b.Color.A - a.Color.A) * f),
                        (byte)Math.Round(a.Color.R + (b.Color.R - a.Color.R) * f),
                        (byte)Math.Round(a.Color.G + (b.Color.G - a.Color.G) * f),
                        (byte)Math.Round(a.Color.B + (b.Color.B - a.Color.B) * f));
                }
            }
            return stops[stops.Count - 1].Color;
        }

        // ── Apple Music style bottom fade ──
        // The still artwork dissolves into the backdrop through its own alpha (LumiaBlurHelper.RenderFadedArtworkAsync).
        // A video has no alpha and WP8.1 has no OpacityMask, so the fade is painted over the video instead: a small bitmap
        // of what lies behind the artwork (blurred backdrop under the tinted wash) whose opacity rises along the same
        // cosine curve over the same rows, and is solid below them. Video under it composes exactly like the still image.
        private Image _artworkFade;
        private const int ArtworkFadeColumns = 32; // the backdrop is a ~32 px wide blur; <= 32 cols * 256 rows * 4B = 32 KB (below 85 KB LOH)

        private Image EnsureArtworkFade()
        {
            if (_artworkFade == null)
            {
                _artworkFade = new Image
                {
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Top,
                    Opacity = 0
                };
            }
            return _artworkFade;
        }

        private void UpdateArtworkFade()
        {
            var fade = _artworkFade;
            var grid = AppleMusicArtworkGrid;
            if (fade == null || fade.Parent != grid || grid == null || !_isAppleMusicStyle) return;
            double w = grid.ActualWidth;
            double h = !double.IsNaN(grid.Height) ? grid.Height : grid.ActualHeight;
            if (w <= 0 || h <= 0) return;
            try
            {
                // Rows of the still/animated artwork's fade, in grid coordinates
                double top, end;
                bool isPortraitClip = _artworkVideo != null && _artworkVideo.NaturalVideoHeight > _artworkVideo.NaturalVideoWidth && _artworkVideo.NaturalVideoWidth > 0;
                if (isPortraitClip)
                {
                    end = h;
                    top = Math.Max(0, h - Math.Floor(h * 0.42));
                }
                else
                {
                    int size = AppleMusicFadeSize;
                    double scale = w / size;
                    int fadeEndY = GetArtworkFadeEndY(size);
                    top = Math.Max(0, fadeEndY - AppleMusicFadeHeight) * scale;
                    end = fadeEndY * scale;
                }
                if (top >= h - 1) { fade.Source = null; return; }
                int rows = Math.Min(256, Math.Max(1, (int)Math.Ceiling(h - top)));
                int cols = ArtworkFadeColumns;

                // Sample whichever backdrop is visible on Pivot 0 (mesh when visible, else frosted cover)
                var meshImg = AppleMusicMeshBackdrop;
                var backdrop = (meshImg != null && meshImg.Visibility == Visibility.Visible && meshImg.Opacity > 0.1 && meshImg.Source is WriteableBitmap)
                    ? meshImg
                    : AppleMusicBackdrop;
                var blur = backdrop != null && backdrop.Visibility == Visibility.Visible ? backdrop.Source as WriteableBitmap : null;
                byte[] px = null;
                int pw = 0, ph = 0;
                double bScale = 1, bx0 = 0, by0 = 0;
                Point origin = new Point(), unit = new Point(1, 1);
                if (blur != null && blur.PixelWidth > 0 && blur.PixelHeight > 0 && backdrop.ActualWidth > 0 && backdrop.ActualHeight > 0)
                {
                    px = blur.PixelBuffer.ToArray();
                    pw = blur.PixelWidth;
                    ph = blur.PixelHeight;
                    bScale = Math.Max(backdrop.ActualWidth / pw, backdrop.ActualHeight / ph);
                    bx0 = (backdrop.ActualWidth - pw * bScale) / 2;
                    by0 = (backdrop.ActualHeight - ph * bScale) / 2;
                    var toBackdrop = grid.TransformToVisual(backdrop);
                    origin = toBackdrop.TransformPoint(new Point(0, 0));
                    var one = toBackdrop.TransformPoint(new Point(1, 1));
                    unit = new Point(one.X - origin.X, one.Y - origin.Y);
                }

                // Tinted wash over it (only when AppleMusicBackdrop is the active layer; AppleMusicMeshBackdrop sits above AppleMusicWash)
                var wash = AppleMusicWash;
                bool hasWash = wash != null && wash.Visibility == Visibility.Visible && wash.ActualHeight > 0 && backdrop != meshImg;
                double washTop = 0;
                if (hasWash) washTop = grid.TransformToVisual(wash).TransformPoint(new Point(0, 0)).Y;

                var pixels = new byte[cols * rows * 4];
                double rowHeight = (h - top) / rows;
                double colWidth = w / cols;
                double span = Math.Max(1, end - top);
                for (int j = 0; j < rows; j++)
                {
                    double y = top + (j + 0.5) * rowHeight;
                    // 1 - the still artwork's alpha 0.5 * (1 + cos(pi * progress))
                    double alpha = y >= end ? 1 : 0.5 * (1 - Math.Cos(Math.PI * (y - top) / span));
                    Color washColor = Colors.Black;
                    double washAmount = 0;
                    if (hasWash)
                    {
                        washColor = GradientColorAt(AppleMusicWashGradient, (washTop + y) / wash.ActualHeight);
                        washAmount = wash.Opacity * washColor.A / 255.0;
                    }
                    for (int i = 0; i < cols; i++)
                    {
                        double r = 0, g = 0, b = 0;
                        if (px != null)
                        {
                            double bx = origin.X + unit.X * (i + 0.5) * colWidth;
                            double by = origin.Y + unit.Y * y;
                            SampleBilinear(px, pw, ph, (bx - bx0) / bScale - 0.5, (by - by0) / bScale - 0.5, out r, out g, out b);
                        }
                        r = r * (1 - washAmount) + washColor.R * washAmount;
                        g = g * (1 - washAmount) + washColor.G * washAmount;
                        b = b * (1 - washAmount) + washColor.B * washAmount;
                        int k = (j * cols + i) * 4; // BGRA, premultiplied
                        pixels[k] = (byte)Math.Round(b * alpha);
                        pixels[k + 1] = (byte)Math.Round(g * alpha);
                        pixels[k + 2] = (byte)Math.Round(r * alpha);
                        pixels[k + 3] = (byte)Math.Round(255 * alpha);
                    }
                }

                var bitmap = new WriteableBitmap(cols, rows);
                using (var stream = bitmap.PixelBuffer.AsStream())
                {
                    stream.Write(pixels, 0, pixels.Length);
                }
                bitmap.Invalidate();
                fade.Source = bitmap;
                fade.Margin = new Thickness(0, top, 0, 0);
                fade.Height = h - top;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[AnimatedArtwork] fade: " + ex.Message);
            }
        }

        /// <summary>Bilinear sample of an opaque BGRA pixel buffer at (x, y) in pixel-center coordinates, edges clamped.</summary>
        private static void SampleBilinear(byte[] px, int width, int height, double x, double y, out double r, out double g, out double b)
        {
            x = Math.Max(0, Math.Min(width - 1, x));
            y = Math.Max(0, Math.Min(height - 1, y));
            int x0 = (int)x, y0 = (int)y;
            int x1 = Math.Min(width - 1, x0 + 1), y1 = Math.Min(height - 1, y0 + 1);
            double fx = x - x0, fy = y - y0;
            int a = (y0 * width + x0) * 4, bb = (y0 * width + x1) * 4, c = (y1 * width + x0) * 4, d = (y1 * width + x1) * 4;
            double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
            b = px[a] * w00 + px[bb] * w10 + px[c] * w01 + px[d] * w11;
            g = px[a + 1] * w00 + px[bb + 1] * w10 + px[c + 1] * w01 + px[d + 1] * w11;
            r = px[a + 2] * w00 + px[bb + 2] * w10 + px[c + 2] * w01 + px[d + 2] * w11;
        }

        /// <summary>The cover was resized (new artwork loaded, layout pass): keep the video on it, or drop it if the cover is no longer square.</summary>
        private void SyncArtworkVideoToCover()
        {
            var track = currentTrack;
            if (_artworkVideo == null && _artworkPlayer == null)
            {
                // The new cover may only now have become square (the previous one was a 16:9 video thumbnail)
                if (track != null && _artworkCts == null && track.VideoId != _artworkLookedUpId && IsAnimatedArtworkWanted(track))
                    UpdateAnimatedArtwork();
                return;
            }
            if (!IsAnimatedArtworkWanted(track)) StopAnimatedArtwork();
            else SizeArtworkVideo();
        }

        private void StopAnimatedArtwork()
        {
            ResetCanvasControlsToVisible(stopTimer: true);
            if (_artworkCts != null)
            {
                _artworkCts.Cancel();
                _artworkCts = null;
                _artworkPendingId = null;
            }
            if (_artworkRevealTimer != null) _artworkRevealTimer.Stop();
            var video = _artworkVideo;
            var player = _artworkPlayer;
            var canvasPanel = _artworkCanvasPanel;
            _artworkVideo = null;
            _artworkPlayer = null;
            _artworkCanvasPanel = null;
            _artworkVideoId = null;
            _artworkIsSpotifyCanvas = false;
            if (SpotifyCanvasStage != null)
            {
                SpotifyCanvasStage.Opacity = 0;
                SpotifyCanvasStage.Visibility = Visibility.Collapsed;
            }
            UpdateBackdropVisibilityForCanvas(false);
            if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = 1;
            if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = 1;
            if (player != null)
            {
                player.FirstFrameRendered -= ArtworkPlayer_FirstFrameRendered;
                player.PlaybackFailed -= ArtworkPlayer_PlaybackFailed;
                try { player.Stop(); } catch { }
                try { player.Dispose(); } catch { }
            }
            if (canvasPanel != null)
            {
                var panelParent = canvasPanel.Parent as Panel;
                if (panelParent != null) panelParent.Children.Remove(canvasPanel);
            }
            if (video != null)
            {
                video.MediaOpened -= ArtworkVideo_MediaOpened;
                video.MediaEnded -= ArtworkVideo_MediaEnded;
                video.MediaFailed -= ArtworkVideo_MediaFailed;
                try { video.Stop(); } catch { }
                video.Source = null;
                var parent = video.Parent as Panel;
                if (parent != null) parent.Children.Remove(video);
            }
            var cornersParent = _artworkCorners != null ? _artworkCorners.Parent as Panel : null;
            if (cornersParent != null) cornersParent.Children.Remove(_artworkCorners);
            if (_artworkFade != null)
            {
                var fadeParent = _artworkFade.Parent as Panel;
                if (fadeParent != null) fadeParent.Children.Remove(_artworkFade);
                _artworkFade.Opacity = 0;
                _artworkFade.Source = null;
            }
            if (_isAppleMusicStyle && AppleMusicArtworkGrid != null)
            {
                Grid.SetRowSpan(AppleMusicArtworkGrid, 2);
                LayoutAppleMusicArtwork();
            }
        }

        private void UpdateBackdropVisibilityForCanvas(bool canvasRevealed)
        {
            if (canvasRevealed)
            {
                if (DefaultNowPlayingBackground != null) DefaultNowPlayingBackground.Visibility = Visibility.Collapsed;
                if (AppleMusicBackdrop != null) AppleMusicBackdrop.Visibility = Visibility.Collapsed;
                if (AppleMusicWash != null) AppleMusicWash.Visibility = Visibility.Collapsed;
                if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Visibility = Visibility.Collapsed;
                return;
            }

            var amVis = _isAppleMusicStyle ? Visibility.Visible : Visibility.Collapsed;
            var spVis = _isAppleMusicStyle ? Visibility.Collapsed : Visibility.Visible;
            if (DefaultNowPlayingBackground != null) DefaultNowPlayingBackground.Visibility = spVis;
            if (AppleMusicBackdrop != null) AppleMusicBackdrop.Visibility = amVis;
            if (AppleMusicWash != null) AppleMusicWash.Visibility = amVis;
            if (AppleMusicMeshBackdrop != null) AppleMusicMeshBackdrop.Visibility = amVis;
        }

        private void ArtworkPlayer_FirstFrameRendered(CanvasVideoComponent.CanvasVideoPlayer sender)
        {
            if (sender == null || sender != _artworkPlayer) return;
            SizeArtworkVideo();
            if (SpotifyCanvasStage != null && IsArtworkOnScreen())
            {
                SpotifyCanvasStage.Visibility = Visibility.Visible;
                SpotifyCanvasStage.Opacity = 1;
                if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = 0;
                if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = 0;
                UpdateBackdropVisibilityForCanvas(true);
                StartCanvasControlsAutoHideIfActive();
            }
        }

        private void ArtworkPlayer_PlaybackFailed(CanvasVideoComponent.CanvasVideoPlayer sender, string error)
        {
            if (sender == null || sender != _artworkPlayer) return;
            HandleCanvasPlaybackFailure(_artworkVideoId, error ?? "Decode failed");
        }

        private async void HandleCanvasPlaybackFailure(string videoId, string error)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("[SpotifyCanvas] playback failed: " + error);
                StopAnimatedArtwork();
                _artworkCanvasFailedId = videoId;
                SpotifyCanvasService.RecordStatus("Canvas playback failed: " + error);
                await SpotifyCanvasService.MarkPlaybackFailedAsync(videoId);
                if (currentTrack != null && currentTrack.VideoId == videoId)
                {
                    _artworkLookedUpId = null;
                    UpdateAnimatedArtwork();
                }
            }
            catch { }
        }

        /// <summary>The song was paused or resumed: the artwork follows it.</summary>
        private void SyncAnimatedArtworkPlayback(bool isPlaying)
        {
            ApplyArtworkPlayState();
        }

        private void ArtworkVideo_MediaOpened(object sender, RoutedEventArgs e)
        {
            var video = sender as MediaElement;
            if (video == null || video != _artworkVideo) return;
            // Reveal once frames are really flowing (the first decoded frames can be grey), the cover is the poster until then
            if (_artworkRevealTimer == null)
            {
                _artworkRevealTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                _artworkRevealTimer.Tick += ArtworkRevealTimer_Tick;
            }
            SizeArtworkVideo();
            ApplyArtworkPlayState();
        }

        private void ArtworkRevealTimer_Tick(object sender, object e)
        {
            var video = _artworkVideo;
            if (video == null) { _artworkRevealTimer.Stop(); return; }
            if (video.Position.TotalSeconds >= 0.3)
            {
                if (_artworkIsSpotifyCanvas && SpotifyCanvasStage != null)
                {
                    if (IsArtworkOnScreen())
                    {
                        SpotifyCanvasStage.Visibility = Visibility.Visible;
                        SpotifyCanvasStage.Opacity = 1;
                        if (AppleMusicArtworkGrid != null) AppleMusicArtworkGrid.Opacity = 0;
                        if (DefaultNowPlayingArtwork != null) DefaultNowPlayingArtwork.Opacity = 0;
                        UpdateBackdropVisibilityForCanvas(true);
                        StartCanvasControlsAutoHideIfActive();
                    }
                    _artworkRevealTimer.Stop();
                    return;
                }
                UpdateArtworkCornerColors();
                if (_artworkFade != null && _artworkFade.Parent != null)
                {
                    UpdateArtworkFade();
                    _artworkFade.Opacity = 1;
                }
                video.Opacity = 1;
                _artworkRevealTimer.Stop();
            }
        }

        private void ArtworkVideo_MediaEnded(object sender, RoutedEventArgs e)
        {
            // The fragmented MP4 reports no duration, so IsLooping may not wrap on its own
            var video = sender as MediaElement;
            if (video == null || video != _artworkVideo) return;
            video.Position = TimeSpan.Zero;
            video.Play();
        }

        private async void ArtworkVideo_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            try
            {
                var video = sender as MediaElement;
                if (video == null || video != _artworkVideo) return;
                string videoId = _artworkVideoId;
                _artworkIsSpotifyCanvas = false;
                System.Diagnostics.Debug.WriteLine("[AnimatedArtwork] playback failed: " + e.ErrorMessage);
                StopAnimatedArtwork();
                await AnimatedArtworkService.ForgetAsync(videoId);
            }
            catch { }
        }

        // ── SimpMusic-style Now Playing Controls Auto-Hide over Fullscreen Canvas ──

        private const int CanvasControlsAutoHideMs = 5000;
        private const int CanvasControlsFadeOutMs = 500;
        private const int CanvasControlsFadeInMs = 200;
        private readonly Services.MotionGroup _canvasControlsMotion = new Services.MotionGroup();
        private DispatcherTimer _canvasAutoHideTimer;
        private bool _canvasControlsAutoHidden = false;
        private bool _canvasTouchHooksAttached = false;

        private void EnsureCanvasControlsHooks()
        {
            if (_canvasTouchHooksAttached) return;
            _canvasTouchHooksAttached = true;
            var handler = new Windows.UI.Xaml.Input.PointerEventHandler(CanvasControls_PointerPressed);
            if (DefaultNowPlayingControls != null)
                DefaultNowPlayingControls.AddHandler(UIElement.PointerPressedEvent, handler, true);
            if (AppleMusicBottomCluster != null)
                AppleMusicBottomCluster.AddHandler(UIElement.PointerPressedEvent, handler, true);
        }

        private bool IsFullscreenCanvasAutoHideActive()
        {
            return _artworkIsSpotifyCanvas
                && SpotifyCanvasStage != null
                && SpotifyCanvasStage.Visibility == Visibility.Visible
                && SpotifyCanvasStage.Opacity >= 1
                && NowPlayingView != null
                && NowPlayingView.Visibility == Visibility.Visible
                && !_isClosingNowPlaying
                && IsArtworkOnScreen();
        }

        private void EnsureCanvasAutoHideTimer()
        {
            if (_canvasAutoHideTimer == null)
            {
                _canvasAutoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CanvasControlsAutoHideMs) };
                _canvasAutoHideTimer.Tick += CanvasAutoHideTimer_Tick;
            }
        }

        private void StopCanvasControlsTimer()
        {
            if (_canvasAutoHideTimer != null && _canvasAutoHideTimer.IsEnabled)
                _canvasAutoHideTimer.Stop();
        }

        private void ResetCanvasControlsTimer()
        {
            if (!IsFullscreenCanvasAutoHideActive())
            {
                StopCanvasControlsTimer();
                return;
            }
            EnsureCanvasAutoHideTimer();
            _canvasAutoHideTimer.Stop();
            _canvasAutoHideTimer.Start();
        }

        private void StartCanvasControlsAutoHideIfActive()
        {
            EnsureCanvasControlsHooks();
            SyncCanvasIdleMetadata();
            if (!_canvasControlsAutoHidden && IsFullscreenCanvasAutoHideActive())
                ResetCanvasControlsTimer();
        }

        private void UpdateCanvasControlsAutoHideState()
        {
            EnsureCanvasControlsHooks();
            if (!IsFullscreenCanvasAutoHideActive())
            {
                ResetCanvasControlsToVisible(stopTimer: true);
                return;
            }
            if (_canvasControlsAutoHidden)
            {
                SyncCanvasIdleMetadata();
                return;
            }
            ResetCanvasControlsTimer();
        }

        private void SyncCanvasIdleMetadata()
        {
            var track = currentTrack;
            if (CanvasIdleTitle != null) CanvasIdleTitle.Text = track != null ? (track.Title ?? "") : "";
            if (CanvasIdleArtist != null) CanvasIdleArtist.Text = track != null ? (track.ChannelName ?? "") : "";
            if (CanvasIdleThumb != null)
                CanvasIdleThumb.ImageSource = MiniCoverImage != null ? MiniCoverImage.ImageSource : null;
            SyncCanvasIdleLyric();
        }

        private void SyncCanvasIdleLyric()
        {
            if (CanvasIdleLyricText == null) return;
            string line = null;
            if (currentLyrics != null && currentLyrics.Count > 0 &&
                LyricsListView != null && LyricsListView.Visibility == Visibility.Visible)
            {
                int idx = ResolveStripLyricIndex();
                if (idx >= 0 && idx < currentLyrics.Count)
                {
                    var item = currentLyrics[idx];
                    if (item != null && !item.IsInterlude && item.Time < TimeSpan.FromHours(1) && !string.IsNullOrWhiteSpace(item.Text))
                    {
                        line = item.Text;
                    }
                }
            }
            string targetText = line ?? "";
            Visibility targetVis = string.IsNullOrEmpty(line) ? Visibility.Collapsed : Visibility.Visible;
            if (CanvasIdleLyricText.Text != targetText) CanvasIdleLyricText.Text = targetText;
            if (CanvasIdleLyricText.Visibility != targetVis) CanvasIdleLyricText.Visibility = targetVis;
        }

        private void ResetCanvasControlsToVisible(bool stopTimer)
        {
            if (stopTimer) StopCanvasControlsTimer();
            _canvasControlsMotion.Cancel();
            _canvasControlsAutoHidden = false;

            if (DefaultNowPlayingControls != null)
            {
                DefaultNowPlayingControls.Opacity = 1;
                DefaultNowPlayingControls.IsHitTestVisible = true;
            }
            if (AppleMusicBottomCluster != null)
            {
                AppleMusicBottomCluster.Opacity = 1;
                AppleMusicBottomCluster.IsHitTestVisible = true;
            }
            if (SpotifyCanvasTopScrim != null) SpotifyCanvasTopScrim.Opacity = 1;
            if (SpotifyCanvasBottomScrim != null) SpotifyCanvasBottomScrim.Opacity = 1;
            if (CanvasIdleOverlay != null)
            {
                CanvasIdleOverlay.Opacity = 0;
                CanvasIdleOverlay.IsHitTestVisible = false;
                CanvasIdleOverlay.Visibility = Visibility.Collapsed;
            }
        }

        private void HideCanvasControls()
        {
            if (!IsFullscreenCanvasAutoHideActive())
            {
                ResetCanvasControlsToVisible(stopTimer: true);
                return;
            }
            if (_canvasControlsAutoHidden) return;

            _canvasControlsAutoHidden = true;
            SyncCanvasIdleMetadata();

            FrameworkElement controls = _isAppleMusicStyle
                ? (FrameworkElement)AppleMusicBottomCluster
                : DefaultNowPlayingControls;
            if (controls != null) controls.IsHitTestVisible = false;

            if (CanvasIdleOverlay != null)
            {
                CanvasIdleOverlay.Opacity = 0;
                CanvasIdleOverlay.Visibility = Visibility.Visible;
                CanvasIdleOverlay.IsHitTestVisible = true;
            }

            var props = new System.Collections.Generic.List<Services.MotionProp>(4);
            if (controls != null) props.Add(Services.MotionHelper.To(controls, "Opacity", 0));
            if (SpotifyCanvasTopScrim != null) props.Add(Services.MotionHelper.To(SpotifyCanvasTopScrim, "Opacity", 0));
            if (SpotifyCanvasBottomScrim != null) props.Add(Services.MotionHelper.To(SpotifyCanvasBottomScrim, "Opacity", 0));
            if (CanvasIdleOverlay != null) props.Add(Services.MotionHelper.To(CanvasIdleOverlay, "Opacity", 1));

            if (props.Count > 0)
            {
                _canvasControlsMotion.Animate(CanvasControlsFadeOutMs, Windows.UI.Xaml.Media.Animation.EasingMode.EaseIn, null, props.ToArray());
            }
        }

        private void ShowCanvasControls(bool restartTimer)
        {
            _canvasControlsAutoHidden = false;
            if (DefaultNowPlayingControls != null) DefaultNowPlayingControls.IsHitTestVisible = true;
            if (AppleMusicBottomCluster != null) AppleMusicBottomCluster.IsHitTestVisible = true;

            FrameworkElement controls = _isAppleMusicStyle
                ? (FrameworkElement)AppleMusicBottomCluster
                : DefaultNowPlayingControls;
            if (CanvasIdleOverlay != null) CanvasIdleOverlay.IsHitTestVisible = false;

            var props = new System.Collections.Generic.List<Services.MotionProp>(4);
            if (controls != null) props.Add(Services.MotionHelper.To(controls, "Opacity", 1));
            if (SpotifyCanvasTopScrim != null) props.Add(Services.MotionHelper.To(SpotifyCanvasTopScrim, "Opacity", 1));
            if (SpotifyCanvasBottomScrim != null) props.Add(Services.MotionHelper.To(SpotifyCanvasBottomScrim, "Opacity", 1));
            if (CanvasIdleOverlay != null && CanvasIdleOverlay.Visibility == Visibility.Visible)
                props.Add(Services.MotionHelper.To(CanvasIdleOverlay, "Opacity", 0));

            if (props.Count > 0)
            {
                _canvasControlsMotion.Animate(CanvasControlsFadeInMs, Windows.UI.Xaml.Media.Animation.EasingMode.EaseOut, () =>
                {
                    if (!_canvasControlsAutoHidden && CanvasIdleOverlay != null)
                        CanvasIdleOverlay.Visibility = Visibility.Collapsed;
                }, props.ToArray());
            }
            else if (CanvasIdleOverlay != null)
            {
                CanvasIdleOverlay.Visibility = Visibility.Collapsed;
            }

            if (restartTimer && IsFullscreenCanvasAutoHideActive())
                ResetCanvasControlsTimer();
        }

        private void CanvasAutoHideTimer_Tick(object sender, object e)
        {
            StopCanvasControlsTimer();
            if (!IsFullscreenCanvasAutoHideActive())
            {
                ResetCanvasControlsToVisible(stopTimer: false);
                return;
            }
            if (_isSliderManipulating)
            {
                ResetCanvasControlsTimer();
                return;
            }
            HideCanvasControls();
        }

        private void CanvasStage_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (!IsFullscreenCanvasAutoHideActive()) return;
            if (_canvasControlsAutoHidden)
                ShowCanvasControls(restartTimer: true);
            else
            {
                StopCanvasControlsTimer();
                HideCanvasControls();
            }
        }

        private void CanvasIdleOverlay_Tapped(object sender, Windows.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (!IsFullscreenCanvasAutoHideActive())
            {
                ResetCanvasControlsToVisible(stopTimer: true);
                return;
            }
            ShowCanvasControls(restartTimer: true);
        }

        private void CanvasControls_PointerPressed(object sender, Windows.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            if (!IsFullscreenCanvasAutoHideActive()) return;
            if (_canvasControlsAutoHidden)
                ShowCanvasControls(restartTimer: true);
            else
                ResetCanvasControlsTimer();
        }
    }
}
