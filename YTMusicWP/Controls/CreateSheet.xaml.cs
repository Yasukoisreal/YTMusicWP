using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using YTMusicWP.Services;

namespace YTMusicWP.Controls
{
    /// <summary>
    /// Floating "Create" menu above the bottom nav bar. MainPage animates it together with the
    /// nav "+" button, so this control only exposes the slide transform and raises one event per option.
    /// </summary>
    public sealed partial class CreateSheet : UserControl
    {
        public event RoutedEventHandler PlaylistClick;
        public event RoutedEventHandler RadioClick;
        public event RoutedEventHandler ListenTogetherClick;

        public CreateSheet()
        {
            this.InitializeComponent();
        }

        public bool IsOpen
        {
            get { return Visibility == Visibility.Visible; }
        }

        /// <summary>Vertical slide of the menu card (0 = shown, 200 = hidden below).</summary>
        public TranslateTransform SheetTransform
        {
            get { return CreateSheetTransform; }
        }

        public void SetListenTogetherLive(bool live)
        {
            if (ListenTogetherLiveDot != null)
            {
                ListenTogetherLiveDot.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            }
            if (ListenTogetherDescText != null)
            {
                ListenTogetherDescText.Text = live
                    ? Loc.T("Create_ListenTogetherLive", "Your room is live")
                    : Loc.T("Create_ListenTogetherDefault", "Listen to music together with friends in real-time");
            }
        }

        private void Playlist_Click(object sender, RoutedEventArgs e)
        {
            if (PlaylistClick != null) PlaylistClick(sender, e);
        }

        private void Radio_Click(object sender, RoutedEventArgs e)
        {
            if (RadioClick != null) RadioClick(sender, e);
        }

        private void ListenTogether_Click(object sender, RoutedEventArgs e)
        {
            if (ListenTogetherClick != null) ListenTogetherClick(sender, e);
        }
    }
}
