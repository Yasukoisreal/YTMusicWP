using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using YTMusicWP.Services;

namespace YTMusicWP.Controls
{
    public sealed class MixCardItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public InnerTubeClient.MixPlaylistItem Source { get; set; }
        public string PlaylistId { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string ThumbnailUrl { get; set; }

        private double _cardWidth = 108.0;
        public double CardWidth
        {
            get { return _cardWidth; }
            set
            {
                if (Math.Abs(_cardWidth - value) > 0.2)
                {
                    _cardWidth = value;
                    Notify("CardWidth");
                }
            }
        }

        private double _coverSize = 96.0;
        public double CoverSize
        {
            get { return _coverSize; }
            set
            {
                if (Math.Abs(_coverSize - value) > 0.2)
                {
                    _coverSize = value;
                    Notify("CoverSize");
                }
            }
        }

        private double _cardHeight = 160.0;
        public double CardHeight
        {
            get { return _cardHeight; }
            set
            {
                if (Math.Abs(_cardHeight - value) > 0.2)
                {
                    _cardHeight = value;
                    Notify("CardHeight");
                }
            }
        }

        private void Notify(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    public sealed partial class MixForYouView : UserControl
    {
        private readonly ObservableCollection<MixCardItem> _cards = new ObservableCollection<MixCardItem>();
        private MixGridMetrics _metrics = MixForYouRules.ComputeGridMetrics(360.0);
        private ScrollViewer _gridScrollViewer;
        private bool _scrollHooked = false;
        private int _ambientSeq = 0;
        private string _ambientThumbUrl;
        private Storyboard _ambientStoryboard;

        public event EventHandler<InnerTubeClient.MixPlaylistItem> MixItemClick;
        public event RoutedEventHandler RefreshClick;

        public MixForYouView()
        {
            this.InitializeComponent();
            MixGridView.ItemsSource = _cards;
        }

        public void SetLoading(bool isLoading)
        {
            MixLoadingBar.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (MixRefreshBtn != null) MixRefreshBtn.IsEnabled = !isLoading;
            if (isLoading) MixEmptyState.Visibility = Visibility.Collapsed;
        }

        public void SetItems(IList<InnerTubeClient.MixPlaylistItem> items)
        {
            _cards.Clear();
            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i];
                    if (it == null) continue;
                    _cards.Add(new MixCardItem
                    {
                        Source = it,
                        PlaylistId = it.PlaylistId,
                        Title = it.Title,
                        Subtitle = it.Subtitle,
                        ThumbnailUrl = it.ThumbnailUrl,
                        CardWidth = _metrics.CellWidth,
                        CoverSize = _metrics.CoverSize,
                        CardHeight = _metrics.CellHeight
                    });
                }
            }

            MixEmptyState.Visibility = (_cards.Count == 0 && MixLoadingBar.Visibility != Visibility.Visible)
                ? Visibility.Visible
                : Visibility.Collapsed;

            string firstThumb = (_cards.Count > 0) ? _cards[0].ThumbnailUrl : null;
            if (!string.IsNullOrEmpty(firstThumb))
            {
                if (!string.Equals(_ambientThumbUrl, firstThumb, StringComparison.Ordinal))
                {
                    _ambientThumbUrl = firstThumb;
                    var ignored = UpdateAmbientGlowAsync(firstThumb);
                }
            }
            else
            {
                ClearAmbientGlow();
            }
        }

        public void Clear()
        {
            _ambientSeq++;
            _ambientThumbUrl = null;
            _cards.Clear();
            MixLoadingBar.Visibility = Visibility.Collapsed;
            MixEmptyState.Visibility = Visibility.Collapsed;
            ClearAmbientGlow();
        }

        private void ClearAmbientGlow()
        {
            if (_ambientStoryboard != null)
            {
                _ambientStoryboard.Stop();
                _ambientStoryboard = null;
            }
            AmbientGlowLayer.Opacity = 0;
            AmbientGlowTransform.Y = 0;
        }

        private async Task UpdateAmbientGlowAsync(string thumbnailUrl)
        {
            int seq = ++_ambientSeq;
            try
            {
                byte[] bytes = await InnerTubeClient.FetchThumbnailBytesAsync(thumbnailUrl);
                if (seq != _ambientSeq || bytes == null || bytes.Length == 0) return;

                MixRgb rgb;
                using (var ms = new MemoryStream(bytes, false))
                {
                    rgb = await LumiaBlurHelper.SampleAmbientColorAsync(ms);
                }
                if (seq != _ambientSeq || rgb == null) return;

                Color topColor = Color.FromArgb(255, rgb.R, rgb.G, rgb.B);
                Color midColor = Color.FromArgb(255, (byte)(rgb.R * 0.55), (byte)(rgb.G * 0.55), (byte)(rgb.B * 0.55));
                AnimateAmbientGlow(topColor, midColor);
            }
            catch { }
        }

        private void AnimateAmbientGlow(Color topColor, Color midColor)
        {
            if (_ambientStoryboard != null)
            {
                _ambientStoryboard.Stop();
                _ambientStoryboard = null;
            }

            AmbientTopStop.Color = topColor;
            AmbientMidStop.Color = midColor;

            var sb = new Storyboard();
            var fade = new DoubleAnimation
            {
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(420),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, AmbientGlowLayer);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(fade);
            _ambientStoryboard = sb;
            sb.Begin();
        }

        private void MixGridView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Width <= 0) return;
            _metrics = MixForYouRules.ComputeGridMetrics(e.NewSize.Width);

            var wrap = MixGridView.ItemsPanelRoot as ItemsWrapGrid;
            if (wrap != null)
            {
                wrap.ItemWidth = _metrics.CellWidth;
                wrap.ItemHeight = _metrics.CellHeight;
            }

            for (int i = 0; i < _cards.Count; i++)
            {
                _cards[i].CardWidth = _metrics.CellWidth;
                _cards[i].CoverSize = _metrics.CoverSize;
                _cards[i].CardHeight = _metrics.CellHeight;
            }
        }

        private void MixGridView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_scrollHooked) return;
            _gridScrollViewer = FindScrollViewer(MixGridView);
            if (_gridScrollViewer != null)
            {
                _gridScrollViewer.ViewChanging -= GridScrollViewer_ViewChanging;
                _gridScrollViewer.ViewChanging += GridScrollViewer_ViewChanging;
                _scrollHooked = true;
            }
        }

        private void GridScrollViewer_ViewChanging(object sender, ScrollViewerViewChangingEventArgs e)
        {
            double offset = e.NextView.VerticalOffset;
            if (offset < 0) offset = 0;
            AmbientGlowTransform.Y = -Math.Min(offset, 290.0);
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            var sv = root as ScrollViewer;
            if (sv != null) return sv;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private void MixGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var card = e.ClickedItem as MixCardItem;
            var h = MixItemClick;
            if (card != null && card.Source != null && h != null)
            {
                h(this, card.Source);
            }
        }

        private void MixRefresh_Click(object sender, RoutedEventArgs e)
        {
            var h = RefreshClick;
            if (h != null) h(this, e);
        }
    }
}
