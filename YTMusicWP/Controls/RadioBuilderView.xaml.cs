using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;
using YTMusicWP.Services;

namespace YTMusicWP.Controls
{
    public sealed partial class RadioBuilderView : UserControl
    {
        private const int GridColumns = 3;
        private const int MaxRenderedSeeds = 48;

        private static readonly Color[] GenrePalette = new Color[]
        {
            Color.FromArgb(255, 140, 47, 57),
            Color.FromArgb(255, 45, 106, 79),
            Color.FromArgb(255, 58, 90, 140),
            Color.FromArgb(255, 107, 76, 140),
            Color.FromArgb(255, 156, 82, 33),
            Color.FromArgb(255, 42, 111, 115),
            Color.FromArgb(255, 122, 62, 101),
            Color.FromArgb(255, 74, 107, 62)
        };

        private RadioBuilderPageData _pageData;
        private readonly List<RadioSeed> _displaySeeds = new List<RadioSeed>();
        private readonly HashSet<string> _pickedTokens = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, RadioSeed> _seedsByToken = new Dictionary<string, RadioSeed>(StringComparer.Ordinal);
        private readonly Dictionary<string, Border> _selectionRings = new Dictionary<string, Border>(StringComparer.Ordinal);
        private readonly Dictionary<string, Border> _selectionBadges = new Dictionary<string, Border>(StringComparer.Ordinal);
        private readonly Dictionary<string, Grid> _selectionOverlays = new Dictionary<string, Grid>(StringComparer.Ordinal);
        private readonly Dictionary<RadioChipGroup, string> _selectedChipsByGroup = new Dictionary<RadioChipGroup, string>();
        private readonly List<BitmapImage> _activeBitmaps = new List<BitmapImage>();

        private bool _isTuningStep;
        private double _lastCellSize;

        public event EventHandler BackRequested;
        public event EventHandler RetryRequested;
        public event EventHandler<RadioCreatedEventArgs> RadioDoneRequested;

        public bool IsTuningStep
        {
            get { return _isTuningStep; }
        }

        public RadioBuilderView()
        {
            InitializeComponent();
            SizeChanged += RadioBuilderView_SizeChanged;
        }

        private void RadioBuilderView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_pageData == null || _isTuningStep || SeedsGrid.Children.Count == 0) return;
            double cellSize = ComputeTileSize();
            if (Math.Abs(cellSize - _lastCellSize) > 4.0)
            {
                RenderSeedsGrid();
            }
        }

        public void ShowLoading()
        {
            ClearState(keepHeader: true);
            _isTuningStep = false;
            HeaderTitle.Text = Loc.T("RadioBuilder_Title", "Radio");
            LoadingPanel.Visibility = Visibility.Visible;
        }

        public void ShowError(string message = null)
        {
            ClearState(keepHeader: true);
            _isTuningStep = false;
            HeaderTitle.Text = Loc.T("RadioBuilder_Title", "Radio");
            ErrorText.Text = string.IsNullOrEmpty(message)
                ? Loc.T("RadioBuilder_LoadError", "Couldn't load music seeds. Check your connection and try again.")
                : message;
            ErrorPanel.Visibility = Visibility.Visible;
        }

        public void LoadPage(RadioBuilderPageData page)
        {
            ClearState(keepHeader: false);
            if (page == null || page.Seeds == null || page.Seeds.Count == 0)
            {
                ShowError();
                return;
            }

            _pageData = page;
            _isTuningStep = false;

            int cap = Math.Min(page.Seeds.Count, MaxRenderedSeeds);
            for (int i = 0; i < cap; i++)
            {
                var seed = page.Seeds[i];
                if (seed == null || string.IsNullOrEmpty(seed.Token)) continue;
                _displaySeeds.Add(seed);
                if (!_seedsByToken.ContainsKey(seed.Token))
                {
                    _seedsByToken[seed.Token] = seed;
                }
            }

            if (page.Sections != null)
            {
                for (int s = 0; s < page.Sections.Count; s++)
                {
                    var sec = page.Sections[s];
                    if (sec == null || sec.Groups == null) continue;
                    for (int g = 0; g < sec.Groups.Count; g++)
                    {
                        var grp = sec.Groups[g];
                        if (grp == null || grp.Chips == null || grp.Chips.Count == 0) continue;

                        string initialId = grp.InitialChipId;
                        if (string.IsNullOrEmpty(initialId) && grp.Required)
                        {
                            initialId = grp.Chips[0].Id;
                        }
                        if (!string.IsNullOrEmpty(initialId))
                        {
                            _selectedChipsByGroup[grp] = initialId;
                        }
                    }
                }
            }

            DoneButtonText.Text = !string.IsNullOrEmpty(page.DoneLabel)
                ? page.DoneLabel
                : Loc.T("RadioBuilder_Done", "Done");

            ShowSeedsStep();
        }

        public void ShowSeedsStep()
        {
            if (_pageData == null) return;
            _isTuningStep = false;
            HeaderTitle.Text = !string.IsNullOrEmpty(_pageData.Title)
                ? _pageData.Title
                : Loc.T("RadioBuilder_Title", "Radio");

            TuningScrollViewer.Visibility = Visibility.Collapsed;
            SeedsScrollViewer.Visibility = Visibility.Visible;
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;

            if (SeedsGrid.Children.Count == 0)
            {
                RenderSeedsGrid();
            }
            UpdateBottomBar();
        }

        public void Clear()
        {
            ClearState(keepHeader: false);
            HeaderTitle.Text = string.Empty;
        }

        private void ClearState(bool keepHeader)
        {
            SeedsGrid.Children.Clear();
            SeedsGrid.RowDefinitions.Clear();
            TuningHost.Children.Clear();

            for (int i = 0; i < _activeBitmaps.Count; i++)
            {
                try { _activeBitmaps[i].UriSource = null; } catch { }
            }
            _activeBitmaps.Clear();

            _displaySeeds.Clear();
            _pickedTokens.Clear();
            _seedsByToken.Clear();
            _selectionRings.Clear();
            _selectionBadges.Clear();
            _selectionOverlays.Clear();
            _selectedChipsByGroup.Clear();
            _pageData = null;

            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Collapsed;
            SeedsScrollViewer.Visibility = Visibility.Collapsed;
            TuningScrollViewer.Visibility = Visibility.Collapsed;
            BottomActionBar.Visibility = Visibility.Collapsed;
            SelectionBadge.Visibility = Visibility.Collapsed;
            if (!keepHeader)
            {
                HeaderTitle.Text = string.Empty;
            }
        }

        private double ComputeTileSize()
        {
            double width = ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width;
            double cell = Math.Floor((width - 32.0 - 24.0) / GridColumns);
            if (cell < 72.0) cell = 96.0;
            if (cell > 160.0) cell = 160.0;
            return cell;
        }

        private void RenderSeedsGrid()
        {
            SeedsGrid.Children.Clear();
            SeedsGrid.RowDefinitions.Clear();
            _selectionRings.Clear();
            _selectionBadges.Clear();
            _selectionOverlays.Clear();

            for (int i = 0; i < _activeBitmaps.Count; i++)
            {
                try { _activeBitmaps[i].UriSource = null; } catch { }
            }
            _activeBitmaps.Clear();

            List<RadioSeed> trimmed = RadioBuilderRules.TrimToFullRows(_displaySeeds, GridColumns, _pickedTokens);
            double tileSize = ComputeTileSize();
            _lastCellSize = tileSize;

            int rowCount = (trimmed.Count + GridColumns - 1) / GridColumns;
            for (int r = 0; r < rowCount; r++)
            {
                SeedsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }

            for (int i = 0; i < trimmed.Count; i++)
            {
                var seed = trimmed[i];
                if (seed == null) continue;

                FrameworkElement tile = CreateSeedTile(seed, tileSize);
                Grid.SetRow(tile, i / GridColumns);
                Grid.SetColumn(tile, i % GridColumns);
                SeedsGrid.Children.Add(tile);
            }
        }

        private FrameworkElement CreateSeedTile(RadioSeed seed, double tileSize)
        {
            var container = new StackPanel
            {
                Margin = new Thickness(4, 6, 4, 10),
                HorizontalAlignment = HorizontalAlignment.Center,
                Width = tileSize
            };

            var artGrid = new Grid
            {
                Width = tileSize,
                Height = tileSize
            };

            bool isArtist = seed.Kind == RadioSeedKind.Artist;
            bool isGenre = seed.Kind == RadioSeedKind.Genre;

            if (isGenre)
            {
                Color bgColor = GenrePalette[GetPositiveHash(seed.Token) % GenrePalette.Length];
                var genreBorder = new Border
                {
                    Width = tileSize,
                    Height = tileSize,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(bgColor),
                    Padding = new Thickness(10)
                };

                var inner = new Grid();
                var waveIcon = new Viewbox
                {
                    Width = 20,
                    Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Opacity = 0.75,
                    Child = new Path
                    {
                        Fill = new SolidColorBrush(Colors.White),
                        Stretch = Stretch.Uniform,
                        Data = (Geometry)Windows.UI.Xaml.Markup.XamlReader.Load(
                            "<Geometry xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>M4,9 L6,9 L6,15 L4,15 Z M8,5 L10,5 L10,19 L8,19 Z M12,2 L14,2 L14,22 L12,22 Z M16,7 L18,7 L18,17 L16,17 Z M20,9 L22,9 L22,15 L20,15 Z</Geometry>")
                    }
                };

                var genreTitle = new TextBlock
                {
                    Text = seed.Title ?? string.Empty,
                    FontFamily = (FontFamily)Application.Current.Resources["MontserratBold"],
                    FontWeight = FontWeights.Bold,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Colors.White),
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Bottom
                };

                inner.Children.Add(waveIcon);
                inner.Children.Add(genreTitle);
                genreBorder.Child = inner;
                artGrid.Children.Add(genreBorder);
            }
            else
            {
                var placeholder = new Border
                {
                    Width = tileSize,
                    Height = tileSize,
                    CornerRadius = isArtist ? new CornerRadius(tileSize / 2.0) : new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(255, 34, 34, 34))
                };
                artGrid.Children.Add(placeholder);

                ImageBrush brush = CreateThumbnailBrush(seed.ThumbnailUrl);
                if (isArtist)
                {
                    var ellipse = new Ellipse
                    {
                        Width = tileSize,
                        Height = tileSize
                    };
                    if (brush != null) ellipse.Fill = brush;
                    artGrid.Children.Add(ellipse);
                }
                else
                {
                    var rect = new Rectangle
                    {
                        Width = tileSize,
                        Height = tileSize,
                        RadiusX = 12,
                        RadiusY = 12
                    };
                    if (brush != null) rect.Fill = brush;
                    artGrid.Children.Add(rect);
                }
            }

            bool picked = _pickedTokens.Contains(seed.Token);

            var overlay = new Grid
            {
                Width = tileSize,
                Height = tileSize,
                Visibility = picked ? Visibility.Visible : Visibility.Collapsed
            };
            if (isArtist)
            {
                overlay.Children.Add(new Ellipse
                {
                    Width = tileSize,
                    Height = tileSize,
                    Fill = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0))
                });
            }
            else
            {
                overlay.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0))
                });
            }
            artGrid.Children.Add(overlay);
            _selectionOverlays[seed.Token] = overlay;

            var ring = new Border
            {
                Width = tileSize,
                Height = tileSize,
                CornerRadius = isArtist ? new CornerRadius(tileSize / 2.0) : new CornerRadius(12),
                BorderThickness = new Thickness(2.5),
                BorderBrush = new SolidColorBrush(Colors.White),
                Visibility = picked ? Visibility.Visible : Visibility.Collapsed
            };
            artGrid.Children.Add(ring);
            _selectionRings[seed.Token] = ring;

            var checkBadge = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = new SolidColorBrush(Colors.White),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 6, 6, 0),
                Visibility = picked ? Visibility.Visible : Visibility.Collapsed,
                Child = new Viewbox
                {
                    Width = 13,
                    Height = 13,
                    Child = new Path
                    {
                        Fill = new SolidColorBrush(Color.FromArgb(255, 18, 18, 18)),
                        Stretch = Stretch.Uniform,
                        Data = (Geometry)Windows.UI.Xaml.Markup.XamlReader.Load(
                            "<Geometry xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>M9,16.17 L4.83,12 L3.41,13.41 L9,19 L21,7 L19.59,5.59 Z</Geometry>")
                    }
                }
            };
            artGrid.Children.Add(checkBadge);
            _selectionBadges[seed.Token] = checkBadge;

            container.Children.Add(artGrid);

            if (!isGenre)
            {
                var label = new TextBlock
                {
                    Text = seed.Title ?? string.Empty,
                    FontFamily = (FontFamily)Application.Current.Resources["MontserratSemiBold"],
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Colors.White),
                    TextAlignment = isArtist ? TextAlignment.Center : TextAlignment.Left,
                    HorizontalAlignment = isArtist ? HorizontalAlignment.Center : HorizontalAlignment.Left,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(2, 6, 2, 0)
                };
                container.Children.Add(label);
            }

            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["IconButtonStyle"],
                Padding = new Thickness(0),
                Margin = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Top,
                Tag = seed,
                Content = container
            };
            btn.Click += SeedTile_Click;
            return btn;
        }

        private ImageBrush CreateThumbnailBrush(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;
            try
            {
                var bmp = new BitmapImage();
                bmp.DecodePixelWidth = 120;
                bmp.UriSource = uri;
                _activeBitmaps.Add(bmp);
                return new ImageBrush
                {
                    ImageSource = bmp,
                    Stretch = Stretch.UniformToFill
                };
            }
            catch
            {
                return null;
            }
        }

        private void SeedTile_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var seed = btn != null ? btn.Tag as RadioSeed : null;
            if (seed == null || string.IsNullOrEmpty(seed.Token)) return;

            bool nowPicked;
            if (_pickedTokens.Contains(seed.Token))
            {
                _pickedTokens.Remove(seed.Token);
                nowPicked = false;
            }
            else
            {
                _pickedTokens.Add(seed.Token);
                nowPicked = true;
            }

            UpdateSeedTileVisual(seed.Token, nowPicked);

            if (nowPicked && _pageData != null && _pageData.Related != null &&
                _displaySeeds.Count < MaxRenderedSeeds)
            {
                List<RadioSeed> relList;
                if (_pageData.Related.TryGetValue(seed.Token, out relList) && relList != null && relList.Count > 0)
                {
                    int inserted = 0;
                    int baseIdx = _displaySeeds.IndexOf(seed);
                    int insertPos = baseIdx >= 0 ? baseIdx + 1 : _displaySeeds.Count;
                    for (int i = 0; i < relList.Count && inserted < 3 && _displaySeeds.Count < MaxRenderedSeeds; i++)
                    {
                        var rel = relList[i];
                        if (rel == null || string.IsNullOrEmpty(rel.Token) || _seedsByToken.ContainsKey(rel.Token))
                            continue;

                        if (insertPos > _displaySeeds.Count) insertPos = _displaySeeds.Count;
                        _displaySeeds.Insert(insertPos, rel);
                        _seedsByToken[rel.Token] = rel;
                        insertPos++;
                        inserted++;
                    }
                    if (inserted > 0)
                    {
                        RenderSeedsGrid();
                    }
                }
            }

            UpdateBottomBar();
        }

        private void UpdateSeedTileVisual(string token, bool picked)
        {
            Visibility vis = picked ? Visibility.Visible : Visibility.Collapsed;
            Border ring;
            if (_selectionRings.TryGetValue(token, out ring)) ring.Visibility = vis;
            Border badge;
            if (_selectionBadges.TryGetValue(token, out badge)) badge.Visibility = vis;
            Grid overlay;
            if (_selectionOverlays.TryGetValue(token, out overlay)) overlay.Visibility = vis;
        }

        private void UpdateBottomBar()
        {
            BottomActionBar.Visibility = _pageData != null ? Visibility.Visible : Visibility.Collapsed;
            bool hasSelection = _pickedTokens.Count > 0;

            bool hasTuning = _pageData != null && _pageData.Sections != null && _pageData.Sections.Count > 0;
            TuneButton.Visibility = hasTuning ? Visibility.Visible : Visibility.Collapsed;
            if (hasTuning)
            {
                TuneCircle.Background = new SolidColorBrush(_isTuningStep
                    ? Color.FromArgb(255, 30, 75, 96)
                    : Color.FromArgb(255, 38, 38, 38));
                TuneIconPath.Fill = new SolidColorBrush(_isTuningStep
                    ? Color.FromArgb(255, 194, 232, 255)
                    : Colors.White);
            }

            DoneButton.IsEnabled = hasSelection;
            DonePill.Background = new SolidColorBrush(hasSelection
                ? Colors.White
                : Color.FromArgb(255, 38, 38, 38));
            DoneButtonText.Foreground = new SolidColorBrush(hasSelection
                ? Color.FromArgb(255, 18, 18, 18)
                : Color.FromArgb(140, 255, 255, 255));

            if (hasSelection)
            {
                SelectionCountText.Text = _pickedTokens.Count.ToString();
                SelectionBadge.Visibility = Visibility.Visible;
            }
            else
            {
                SelectionBadge.Visibility = Visibility.Collapsed;
            }
        }

        private void Tune_Click(object sender, RoutedEventArgs e)
        {
            if (_pageData == null || _pageData.Sections == null || _pageData.Sections.Count == 0) return;
            if (_isTuningStep)
            {
                ShowSeedsStep();
                return;
            }

            _isTuningStep = true;
            HeaderTitle.Text = !string.IsNullOrEmpty(_pageData.TuningTitle)
                ? _pageData.TuningTitle
                : (!string.IsNullOrEmpty(_pageData.TuneLabel) ? _pageData.TuneLabel : Loc.T("RadioBuilder_Title", "Radio"));

            SeedsScrollViewer.Visibility = Visibility.Collapsed;
            TuningScrollViewer.Visibility = Visibility.Visible;
            RenderTuningSections();
            UpdateBottomBar();
        }

        private void RenderTuningSections()
        {
            TuningHost.Children.Clear();
            if (_pageData == null || _pageData.Sections == null) return;

            for (int s = 0; s < _pageData.Sections.Count; s++)
            {
                var section = _pageData.Sections[s];
                if (section == null || section.Groups == null || section.Groups.Count == 0) continue;

                if (!string.IsNullOrEmpty(section.Title))
                {
                    TuningHost.Children.Add(new TextBlock
                    {
                        Text = section.Title,
                        FontFamily = (FontFamily)Application.Current.Resources["MontserratMedium"],
                        FontSize = 14,
                        Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)),
                        Margin = new Thickness(0, s == 0 ? 4 : 24, 0, 12)
                    });
                }

                if (section.Style == RadioTuningStyle.Segmented)
                {
                    for (int g = 0; g < section.Groups.Count; g++)
                    {
                        var group = section.Groups[g];
                        if (group == null || group.Chips == null || group.Chips.Count == 0) continue;
                        TuningHost.Children.Add(BuildSegmentedGroup(group));
                    }
                }
                else if (section.Style == RadioTuningStyle.Circles)
                {
                    for (int g = 0; g < section.Groups.Count; g++)
                    {
                        var group = section.Groups[g];
                        if (group == null || group.Chips == null || group.Chips.Count == 0) continue;
                        TuningHost.Children.Add(BuildCirclesGroup(group));
                    }
                }
                else
                {
                    TuningHost.Children.Add(BuildWrapChipsSection(section.Groups));
                }
            }
        }

        private UIElement BuildSegmentedGroup(RadioChipGroup group)
        {
            var container = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 38, 38, 38)),
                CornerRadius = new CornerRadius(24),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var grid = new Grid();
            string selectedId;
            _selectedChipsByGroup.TryGetValue(group, out selectedId);

            for (int i = 0; i < group.Chips.Count; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var chip = group.Chips[i];
                bool selected = string.Equals(chip.Id, selectedId, StringComparison.Ordinal);

                var pill = new Border
                {
                    Background = new SolidColorBrush(selected ? Colors.White : Colors.Transparent),
                    CornerRadius = new CornerRadius(20),
                    Height = 40,
                    Padding = new Thickness(8, 0, 8, 0)
                };
                pill.Child = new TextBlock
                {
                    Text = chip.Label ?? string.Empty,
                    FontFamily = (FontFamily)Application.Current.Resources["MontserratSemiBold"],
                    FontSize = 13,
                    Foreground = new SolidColorBrush(selected ? Color.FromArgb(255, 18, 18, 18) : Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };

                var btn = new Button
                {
                    Style = (Style)Application.Current.Resources["IconButtonStyle"],
                    MinHeight = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(0),
                    Content = pill,
                    Tag = new ChipTag { Group = group, Chip = chip }
                };
                btn.Click += TuningChip_Click;
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            container.Child = grid;
            return container;
        }

        private UIElement BuildCirclesGroup(RadioChipGroup group)
        {
            var grid = new Grid
            {
                Margin = new Thickness(0, 0, 0, 6)
            };
            string selectedId;
            _selectedChipsByGroup.TryGetValue(group, out selectedId);

            double avail = ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width;
            double circleSize = Math.Min(92.0, Math.Floor((avail - 32.0 - 24.0) / 3.0 * 0.90));
            if (circleSize < 64.0) circleSize = 78.0;

            Color activeContainer = Color.FromArgb(255, 30, 75, 96);
            Color activeGlyph = Color.FromArgb(255, 194, 232, 255);
            Color inactiveBorder = Color.FromArgb(72, 255, 255, 255);
            Color inactiveGlyph = Color.FromArgb(204, 255, 255, 255);

            for (int i = 0; i < group.Chips.Count; i++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var chip = group.Chips[i];
                bool selected = string.Equals(chip.Id, selectedId, StringComparison.Ordinal);

                var stack = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0)
                };

                var circle = new Border
                {
                    Width = circleSize,
                    Height = circleSize,
                    CornerRadius = new CornerRadius(circleSize / 2.0),
                    Background = new SolidColorBrush(selected ? activeContainer : Colors.Transparent),
                    BorderBrush = new SolidColorBrush(selected ? activeContainer : inactiveBorder),
                    BorderThickness = new Thickness(selected ? 0 : 1),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                circle.Child = CreateDiscoveryGlyph(chip.Icon, circleSize, selected ? activeGlyph : inactiveGlyph);
                stack.Children.Add(circle);

                stack.Children.Add(new TextBlock
                {
                    Text = chip.Label ?? string.Empty,
                    FontFamily = (FontFamily)Application.Current.Resources[selected ? "MontserratBold" : "MontserratRegular"],
                    FontWeight = selected ? FontWeights.Bold : FontWeights.Normal,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(selected ? Colors.White : Color.FromArgb(190, 255, 255, 255)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    Margin = new Thickness(0, 8, 0, 0)
                });

                var btn = new Button
                {
                    Style = (Style)Application.Current.Resources["IconButtonStyle"],
                    MinHeight = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    Padding = new Thickness(0),
                    Content = stack,
                    Tag = new ChipTag { Group = group, Chip = chip }
                };
                btn.Click += TuningChip_Click;
                Grid.SetColumn(btn, i);
                grid.Children.Add(btn);
            }

            return grid;
        }

        private UIElement BuildWrapChipsSection(List<RadioChipGroup> groups)
        {
            double maxRowWidth = (ActualWidth > 0 ? ActualWidth : Window.Current.Bounds.Width) - 32.0;
            if (maxRowWidth < 200.0) maxRowWidth = 340.0;

            var rowsHost = new StackPanel();
            var currentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            double rowWidth = 0;

            for (int g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                if (group == null || group.Chips == null) continue;

                string selectedId;
                _selectedChipsByGroup.TryGetValue(group, out selectedId);

                for (int c = 0; c < group.Chips.Count; c++)
                {
                    var chip = group.Chips[c];
                    string label = chip.Label ?? string.Empty;
                    double estimatedWidth = Math.Max(60.0, label.Length * 7.6 + 26.0);

                    if (rowWidth > 0 && rowWidth + estimatedWidth > maxRowWidth)
                    {
                        rowsHost.Children.Add(currentRow);
                        currentRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
                        rowWidth = 0;
                    }

                    bool selected = string.Equals(chip.Id, selectedId, StringComparison.Ordinal);
                    var pill = new Border
                    {
                        Background = new SolidColorBrush(selected ? Colors.White : Color.FromArgb(255, 38, 38, 38)),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 8, 12, 8),
                        Margin = new Thickness(0, 0, 8, 0)
                    };
                    pill.Child = new TextBlock
                    {
                        Text = label,
                        FontFamily = (FontFamily)Application.Current.Resources["MontserratMedium"],
                        FontSize = 13,
                        Foreground = new SolidColorBrush(selected ? Color.FromArgb(255, 18, 18, 18) : Colors.White)
                    };

                    var btn = new Button
                    {
                        Style = (Style)Application.Current.Resources["IconButtonStyle"],
                        MinHeight = 0,
                        Padding = new Thickness(0),
                        Content = pill,
                        Tag = new ChipTag { Group = group, Chip = chip }
                    };
                    btn.Click += TuningChip_Click;

                    currentRow.Children.Add(btn);
                    rowWidth += estimatedWidth + 8.0;
                }
            }

            if (currentRow.Children.Count > 0)
            {
                rowsHost.Children.Add(currentRow);
            }
            return rowsHost;
        }

        private void TuningChip_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            var tag = btn != null ? btn.Tag as ChipTag : null;
            if (tag == null || tag.Group == null || tag.Chip == null) return;

            string currentId;
            _selectedChipsByGroup.TryGetValue(tag.Group, out currentId);

            if (string.Equals(currentId, tag.Chip.Id, StringComparison.Ordinal))
            {
                if (!tag.Group.Required)
                {
                    _selectedChipsByGroup.Remove(tag.Group);
                }
            }
            else
            {
                _selectedChipsByGroup[tag.Group] = tag.Chip.Id;
            }

            RenderTuningSections();
        }

        /// <summary>
        /// Draws YouTube Music's radial discovery glyphs matching SimpMusic's DiscoveryGlyph:
        /// Familiar (side arcs around center dot), Blend (offset arcs rotated per ring),
        /// and Discover (6 spiraling open rings).
        /// </summary>
        private static UIElement CreateDiscoveryGlyph(RadioChipIcon icon, double diameter, Color strokeColor)
        {
            var canvas = new Canvas { Width = diameter, Height = diameter };
            var brush = new SolidColorBrush(strokeColor);
            double cx = diameter / 2.0;
            double cy = diameter / 2.0;
            double unit = diameter / 2.0;
            double strokeWidth = Math.Max(1.4, unit * 0.038);

            if (icon == RadioChipIcon.Familiar || icon == RadioChipIcon.Blend || icon == RadioChipIcon.None)
            {
                double r0 = unit * 0.08;
                var centerDot = new Ellipse
                {
                    Width = r0 * 2.0,
                    Height = r0 * 2.0,
                    Stroke = brush,
                    StrokeThickness = strokeWidth
                };
                Canvas.SetLeft(centerDot, cx - r0);
                Canvas.SetTop(centerDot, cy - r0);
                canvas.Children.Add(centerDot);
            }

            var geometry = new PathGeometry();
            if (icon == RadioChipIcon.Discover)
            {
                for (int k = 1; k <= 6; k++)
                {
                    AddArcFigure(geometry, cx, cy, unit * 0.12 * k, k * 55.0, 300.0);
                }
            }
            else if (icon == RadioChipIcon.Blend)
            {
                for (int k = 2; k <= 6; k++)
                {
                    double r = unit * 0.12 * k;
                    double turn = k * 25.0;
                    AddArcFigure(geometry, cx, cy, r, 120.0 + turn, 110.0);
                    AddArcFigure(geometry, cx, cy, r, -60.0 + turn, 110.0);
                }
            }
            else
            {
                // Familiar (also safe default for None)
                for (int k = 2; k <= 6; k++)
                {
                    double r = unit * 0.12 * k;
                    AddArcFigure(geometry, cx, cy, r, 145.0, 70.0);
                    AddArcFigure(geometry, cx, cy, r, -35.0, 70.0);
                }
            }

            canvas.Children.Add(new Path
            {
                Stroke = brush,
                StrokeThickness = strokeWidth,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Data = geometry
            });
            return canvas;
        }

        private static void AddArcFigure(PathGeometry geometry, double cx, double cy, double radius, double startDeg, double sweepDeg)
        {
            double startRad = startDeg * Math.PI / 180.0;
            double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;
            var startPt = new Point(cx + radius * Math.Cos(startRad), cy + radius * Math.Sin(startRad));
            var endPt = new Point(cx + radius * Math.Cos(endRad), cy + radius * Math.Sin(endRad));

            var fig = new PathFigure
            {
                StartPoint = startPt,
                IsClosed = false,
                IsFilled = false
            };
            fig.Segments.Add(new ArcSegment
            {
                Point = endPt,
                Size = new Size(radius, radius),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = sweepDeg > 180.0
            });
            geometry.Figures.Add(fig);
        }

        private static int GetPositiveHash(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            unchecked
            {
                int hash = 23;
                for (int i = 0; i < text.Length; i++)
                {
                    hash = hash * 31 + text[i];
                }
                return hash & 0x7FFFFFFF;
            }
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (_isTuningStep)
            {
                ShowSeedsStep();
                return;
            }
            if (BackRequested != null) BackRequested(this, EventArgs.Empty);
        }

        private void Retry_Click(object sender, RoutedEventArgs e)
        {
            if (RetryRequested != null) RetryRequested(this, EventArgs.Empty);
        }

        private void Done_Click(object sender, RoutedEventArgs e)
        {
            if (_pickedTokens.Count == 0) return;

            var seedList = new List<string>(_pickedTokens.Count);
            var titleNames = new List<string>();
            string firstCoverUrl = null;
            foreach (string tok in _pickedTokens)
            {
                seedList.Add(tok);
                RadioSeed s;
                if (_seedsByToken.TryGetValue(tok, out s))
                {
                    if (!string.IsNullOrEmpty(s.Title) && titleNames.Count < 3)
                    {
                        titleNames.Add(s.Title);
                    }
                    if (string.IsNullOrEmpty(firstCoverUrl) && !string.IsNullOrEmpty(s.ThumbnailUrl))
                    {
                        firstCoverUrl = s.ThumbnailUrl;
                    }
                }
            }

            var selectedChipIds = new List<string>();
            if (_pageData != null && _pageData.Sections != null)
            {
                for (int s = 0; s < _pageData.Sections.Count; s++)
                {
                    var sec = _pageData.Sections[s];
                    if (sec == null || sec.Groups == null) continue;
                    for (int g = 0; g < sec.Groups.Count; g++)
                    {
                        var grp = sec.Groups[g];
                        string chipId;
                        if (grp != null && _selectedChipsByGroup.TryGetValue(grp, out chipId) && !string.IsNullOrEmpty(chipId))
                        {
                            selectedChipIds.Add(chipId);
                        }
                    }
                }
            }

            string radioId = RadioBuilderRules.BuildRadioId(seedList, selectedChipIds);
            if (string.IsNullOrEmpty(radioId)) return;

            string title = titleNames.Count > 0
                ? string.Join(", ", titleNames)
                : Loc.T("RadioBuilder_Title", "Radio");
            if (_pickedTokens.Count > 3 && titleNames.Count > 0)
            {
                title = title + " +" + (_pickedTokens.Count - 3);
            }

            if (RadioDoneRequested != null)
            {
                RadioDoneRequested(this, new RadioCreatedEventArgs(radioId, title, firstCoverUrl));
            }
        }

        private sealed class ChipTag
        {
            public RadioChipGroup Group;
            public RadioChip Chip;
        }
    }

    public sealed class RadioCreatedEventArgs : EventArgs
    {
        public string RadioPlaylistId { get; private set; }
        public string Title { get; private set; }
        public string CoverUrl { get; private set; }

        public RadioCreatedEventArgs(string radioPlaylistId, string title, string coverUrl)
        {
            RadioPlaylistId = radioPlaylistId;
            Title = title;
            CoverUrl = coverUrl;
        }
    }
}
