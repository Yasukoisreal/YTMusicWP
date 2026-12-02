using System;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using YTMusicWP.Services;

namespace YTMusicWP.Controls
{
    public sealed partial class UpdateDialog : UserControl
    {
        private string _targetUrl;

        public UpdateDialog()
        {
            this.InitializeComponent();
            MotionHelper.EnableSheetDrag(this, Sheet, Close);
        }

        public bool IsOpen
        {
            get { return Visibility == Visibility.Visible; }
        }

        public void Show(AppReleaseInfo release)
        {
            if (release == null) return;

            string verLabel = !string.IsNullOrEmpty(release.TagName) ? release.TagName : (release.Name ?? "");
            string dateLabel = AppUpdateRules.FormatReleaseDate(release.PublishedAt);
            UpdateSubtitleText.Text = !string.IsNullOrEmpty(dateLabel)
                ? Loc.F("Update_ReleaseMeta", "{0} • Released {1}", verLabel, dateLabel)
                : verLabel;

            string notes = AppUpdateRules.CleanReleaseNotes(release.Body);
            UpdateNotesText.Text = !string.IsNullOrEmpty(notes)
                ? notes
                : Loc.T("Update_NoReleaseNotes", "No release notes provided.");

            _targetUrl = !string.IsNullOrEmpty(release.HtmlUrl)
                ? release.HtmlUrl
                : AppUpdateRules.ReleasesPageUrl;

            MotionHelper.ShowSheet(this, Sheet);
        }

        public void Close()
        {
            MotionHelper.HideSheet(this, Sheet);
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            string url = !string.IsNullOrEmpty(_targetUrl) ? _targetUrl : AppUpdateRules.ReleasesPageUrl;
            Close();
            try
            {
                Uri uri;
                if (Uri.TryCreate(url, UriKind.Absolute, out uri))
                {
                    await Launcher.LaunchUriAsync(uri);
                }
            }
            catch { }
        }
    }
}
