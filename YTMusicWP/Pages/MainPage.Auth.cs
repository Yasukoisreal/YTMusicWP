using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace YTMusicWP
{
    public sealed partial class MainPage
    {
        // [OPT] Cached brushes for login status text
        private static readonly SolidColorBrush _authGrayBrush = new SolidColorBrush(Windows.UI.Colors.Gray);
        private static readonly SolidColorBrush _authOrangeBrush = new SolidColorBrush(Windows.UI.Colors.Orange);
        private static readonly SolidColorBrush _authRedBrush = new SolidColorBrush(Windows.UI.Colors.Red);

        // Now Playing visual style (false = Default gradient, true = Apple Music blur)
        private bool _isAppleMusicStyle;

        /// <summary>
        /// Toggle Account section between signed-out and signed-in panels
        /// </summary>
        private void UpdateAccountPanel(bool isLoggedIn, string statusText = null)
        {
            SettingsPanel.AccountSignedOutPanel.Visibility = isLoggedIn ? Visibility.Collapsed : Visibility.Visible;
            SettingsPanel.AccountSignedInPanel.Visibility = isLoggedIn ? Visibility.Visible : Visibility.Collapsed;

            if (isLoggedIn)
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                string userName = settings.ContainsKey("GoogleUserName") ? settings["GoogleUserName"]?.ToString() : null;
                SettingsPanel.AccountUserName.Text = !string.IsNullOrEmpty(userName) ? userName : "Google Account";
                if (statusText != null)
                {
                    SettingsPanel.LoginStatusText.Text = statusText;
                }
            }

            UpdateMixTabVisibility();
        }

        // Built-in OAuth credentials (YouTube TV public client � used by NewPipe, yt-dlp, etc.)
        private const string _builtInClientId = "861556708454-d6dlm3lh05idd8npek18k6be8ba3oc68.apps.googleusercontent.com";
        private const string _builtInClientSecret = "SboVhoG9s0rNafixCSGGKXAT";
        private string DetectOsRegion()
        {
            try
            {
                var region = new Windows.Globalization.GeographicRegion();
                string code = region.CodeTwoLetter.ToUpper();
                // Validate against supported list
                var supported = new System.Collections.Generic.HashSet<string>
                {
                    "DZ","AR","AU","AT","AZ","BH","BD","BY","BE","BO","BA","BR","BG","CA","CL",
                    "CO","CR","HR","CZ","DK","DO","EC","EG","SV","EE","FI","FR","GE","DE","GH",
                    "GR","GT","HN","HK","HU","IS","IN","ID","IQ","IE","IL","IT","JP","JO","KE",
                    "KW","LV","LB","LT","MK","MY","MX","ME","MA","NL","NZ","NG","NO","OM","PE",
                    "PH","PL","PT","PR","QA","RO","RU","SA","SN","RS","SG","SK","SI","ZA","KR",
                    "ES","SE","CH","TW","TH","TN","TR","UG","UA","AE","GB","US","VN","YE"
                };
                return supported.Contains(code) ? code : "US";
            }
            catch { return "US"; }
        }

        /// <summary>
        /// The phone's own language, e.g. "it-IT". ApplicationLanguages.Languages is the device list narrowed down to
        /// the languages this package declares, so an Italian phone reports "it-IT" and a French one (not translated)
        /// reports the default language.
        /// </summary>
        private string DetectOsLanguage()
        {
            try
            {
                var languages = Windows.Globalization.ApplicationLanguages.Languages;
                if (languages != null && languages.Count > 0) return languages[0];
            }
            catch { }
            return "";
        }

        /// <summary>
        /// Content language for the "Auto" setting: the phone's language when the app is translated into it, so an
        /// Italian phone gets Italian titles and labels; otherwise what the trending region implies, as before.
        /// </summary>
        private string AutoContentLanguage(string region)
        {
            return Services.LocaleSupport.AutoContentLanguage(DetectOsLanguage(), InnerTubeClient.DetectLanguageFromRegion(region));
        }

        // Safe helpers to prevent crash when upgrading with stale LocalSettings data
        private static int SafeGetInt(Windows.Foundation.Collections.IPropertySet s, string key, int def)
        {
            try { if (s.ContainsKey(key)) return System.Convert.ToInt32(s[key]); } catch { }
            return def;
        }
        private static bool SafeGetBool(Windows.Foundation.Collections.IPropertySet s, string key, bool def)
        {
            try { if (s.ContainsKey(key)) return System.Convert.ToBoolean(s[key]); } catch { }
            return def;
        }
        private static string SafeGetString(Windows.Foundation.Collections.IPropertySet s, string key, string def)
        {
            try { if (s.ContainsKey(key)) return s[key].ToString(); } catch { }
            return def;
        }

        private void LoadSettings()
        {
            try
            {
                var settings = Windows.Storage.ApplicationData.Current.LocalSettings.Values;
                SettingsPanel.ClientIdTextBox.Text = SafeGetString(settings, "GoogleClientId", "");
                SettingsPanel.ClientSecretTextBox.Text = SafeGetString(settings, "GoogleClientSecret", "");

                string savedRegion = "US";
                if (settings.ContainsKey("TrendingRegion"))
                {
                    string r = settings["TrendingRegion"].ToString();
                    savedRegion = r;
                    bool found = false;
                    for (int i = 0; i < SettingsPanel.RegionComboBox.Items.Count; i++)
                    {
                        var tag = ((ComboBoxItem)SettingsPanel.RegionComboBox.Items[i]).Tag;
                        if (tag != null && tag.ToString() == r)
                        {
                            SettingsPanel.RegionComboBox.SelectedIndex = i;
                            found = true;
                            break;
                        }
                    }
                    if (!found) SettingsPanel.RegionComboBox.SelectedIndex = 0; // Fallback: Auto-detect
                }
                else
                {
                    string detected = DetectOsRegion();
                    settings["TrendingRegion"] = detected;
                    savedRegion = detected;
                    SettingsPanel.RegionComboBox.SelectedIndex = 0;
                }
                InnerTubeClient.SetRegion(savedRegion);

                string savedLang = "AUTO";
                if (settings.ContainsKey("AppLanguage"))
                {
                    savedLang = settings["AppLanguage"].ToString();
                }
                if (SettingsPanel.LanguageComboBox != null)
                {
                    bool langFound = false;
                    for (int i = 0; i < SettingsPanel.LanguageComboBox.Items.Count; i++)
                    {
                        var tag = ((ComboBoxItem)SettingsPanel.LanguageComboBox.Items[i]).Tag;
                        if (tag != null && tag.ToString() == savedLang)
                        {
                            SettingsPanel.LanguageComboBox.SelectedIndex = i;
                            langFound = true;
                            break;
                        }
                    }
                    if (!langFound) SettingsPanel.LanguageComboBox.SelectedIndex = 0; // Fallback: Auto
                }

                string savedUiLang = Services.Loc.SavedLanguage();
                if (SettingsPanel.AppLanguageComboBox != null)
                {
                    for (int i = 0; i < SettingsPanel.AppLanguageComboBox.Items.Count; i++)
                    {
                        var tag = ((ComboBoxItem)SettingsPanel.AppLanguageComboBox.Items[i]).Tag;
                        if (tag != null && tag.ToString() == savedUiLang)
                        {
                            SettingsPanel.AppLanguageComboBox.SelectedIndex = i;
                            break;
                        }
                    }
                }

                if (savedLang == "AUTO")
                    InnerTubeClient.SetLanguage(AutoContentLanguage(savedRegion));
                else
                    InnerTubeClient.SetLanguage(savedLang);

                UpdateLocalizedUI();

                if (settings.ContainsKey("GoogleAccessToken") || YTMusicWP.InnerTubeClient.HasCookieAuth)
                {
                    string status = settings.ContainsKey("GoogleCookieString") ? "Logged in (Cookie)" : "Synced";
                    UpdateAccountPanel(true, status);
                    SettingsPanel.LoginStatusText.Foreground = _greenBrush;
                    // Load cached avatar
                    LoadHomeAvatar();
                }
                else
                {
                    UpdateMixTabVisibility();
                }

                bool isShuffle = SafeGetBool(settings, "ShuffleMode", false);
                ShuffleIcon.Foreground = isShuffle ? _greenBrush : _whiteBrush;
                int repeatMode = SafeGetInt(settings, "RepeatMode", 0);
                UpdateRepeatUI(repeatMode);

                // Playback settings � set values BEFORE attaching handlers to avoid triggering saves on load
                // Quality setting removed since only itag 18 is available

                SettingsPanel.AutoplayToggle.IsOn = SafeGetBool(settings, "Autoplay", true);
                SettingsPanel.GaplessToggle.IsOn = SafeGetBool(settings, "GaplessPlayback", true);
                SettingsPanel.AnimatedArtworkToggle.IsOn = Services.AnimatedArtworkService.IsEnabled;
                if (SettingsPanel.SpotifyCanvasToggle != null)
                    SettingsPanel.SpotifyCanvasToggle.IsOn = Services.SpotifyCanvas.SpotifyCanvasService.IsEnabled;
                if (SettingsPanel.SpotifyCanvasPriorityToggle != null)
                    SettingsPanel.SpotifyCanvasPriorityToggle.IsOn = Services.SpotifyCanvas.SpotifyCanvasService.PreferCanvasFirst;
                if (SettingsPanel.SpotifySpDcTextBox != null)
                    SettingsPanel.SpotifySpDcTextBox.Text = Services.SpotifyCanvas.SpotifyCanvasService.SpDc;
                UpdateSpotifyCanvasStatusUI();
                SettingsPanel.NormalizeVolumeToggle.IsOn = SafeGetBool(settings, "NormalizeVolume", false);
                try { if (settings.ContainsKey("ForceSabr")) settings.Remove("ForceSabr"); } catch { }

                int speedIdx = SafeGetInt(settings, "PlaybackSpeedIndex", 2);
                if (speedIdx >= 0 && speedIdx < _playbackSpeeds.Length)
                {
                    _playbackSpeedIndex = speedIdx;
                    if (NowPlayingMenuDialog.MenuPlaybackSpeedStatus != null)
                    {
                        NowPlayingMenuDialog.MenuPlaybackSpeedStatus.Text = _playbackSpeeds[_playbackSpeedIndex].ToString("0.0#") + "x";
                    }
                }

                object styleVal = settings.ContainsKey("NowPlayingStyle") ? settings["NowPlayingStyle"] : null;
                int npStyle = 0;
                if (styleVal != null)
                {
                    if (styleVal is int) npStyle = (int)styleVal;
                    else if (styleVal is string) int.TryParse((string)styleVal, out npStyle);
                }
                if (SettingsPanel.NowPlayingStyleComboBox != null)
                {
                    SettingsPanel.NowPlayingStyleComboBox.SelectedIndex = (npStyle == 1) ? 1 : 0;
                    SettingsPanel.NowPlayingStyleComboBox.SelectionChanged += NowPlayingStyleComboBox_SelectionChanged;
                }
                _isAppleMusicStyle = (npStyle == 1);

                SettingsPanel.LiveTileToggle.IsOn = YTMusicWP.Services.TileService.IsLiveTileEnabled;
                int tileMode = YTMusicWP.Services.TileService.LiveTileMode;
                if (tileMode >= 0 && tileMode < SettingsPanel.LiveTileModeComboBox.Items.Count)
                    SettingsPanel.LiveTileModeComboBox.SelectedIndex = tileMode;
                int tileSpeed = YTMusicWP.Services.TileService.LiveTileSpeed;
                if (tileSpeed >= 0 && tileSpeed < SettingsPanel.LiveTileSpeedComboBox.Items.Count)
                    SettingsPanel.LiveTileSpeedComboBox.SelectedIndex = tileSpeed;

                if (SettingsPanel.SplashAnimationToggle != null)
                {
                    bool defaultSplash = !Services.MemoryHelper.IsLowMemoryDevice;
                    SettingsPanel.SplashAnimationToggle.IsOn = SafeGetBool(settings, "EnableSplashAnimation", defaultSplash);
                    SettingsPanel.SplashAnimationToggle.Toggled += SplashAnimationToggle_Toggled;
                }

                if (SettingsPanel.SmartDownloadsToggle != null)
                {
                    SettingsPanel.SmartDownloadsToggle.IsOn = SafeGetBool(settings, "SmartDownloads", false);
                    SettingsPanel.SmartDownloadsToggle.Toggled += SmartDownloadsToggle_Toggled;
                }

                if (SettingsPanel.OlmpServerToggle != null)
                {
                    bool olmpEnabled = SafeGetBool(settings, "EnableOlmpServer", false);
                    SettingsPanel.OlmpServerToggle.IsOn = olmpEnabled;
                    SettingsPanel.OlmpServerToggle.Toggled += OlmpServerToggle_Toggled;
                }
                SettingsPanel.RestartOlmpClick += SettingsPanel_RestartOlmpClick;
                RequestOlmpStatus();

                if (SettingsPanel.SettingsVersionText != null)
                {
                    SettingsPanel.SettingsVersionText.Text = Services.Loc.F(
                        "Settings_VersionFormat", "Version {0}", Services.AppUpdateService.GetCurrentVersionString());
                }
                if (HomeFooterCreditText != null)
                {
                    HomeFooterCreditText.Text = "@2026 YTMusicWP v" + Services.AppUpdateService.GetCurrentVersionString() + " Yasukoisreal";
                }
                if (SettingsPanel.AutoCheckUpdateToggle != null)
                {
                    SettingsPanel.AutoCheckUpdateToggle.IsOn = Services.AppUpdateService.AutoCheckEnabled;
                    SettingsPanel.AutoCheckUpdateToggle.Toggled += AutoCheckUpdateToggle_Toggled;
                }
                SettingsPanel.CheckForUpdateClick += SettingsPanel_CheckForUpdateClick;
                UpdateCheckForUpdateStatusUI(isChecking: false);

                // Now attach handlers  changes will save & apply immediately
                // Quality handler removed

                SettingsPanel.AutoplayToggle.Toggled += AutoplayToggle_Toggled;
                SettingsPanel.GaplessToggle.Toggled += GaplessToggle_Toggled;
                SettingsPanel.NormalizeVolumeToggle.Toggled += NormalizeVolumeToggle_Toggled;
                SettingsPanel.AnimatedArtworkToggle.Toggled += AnimatedArtworkToggle_Toggled;
                if (SettingsPanel.SpotifyCanvasToggle != null)
                    SettingsPanel.SpotifyCanvasToggle.Toggled += SpotifyCanvasToggle_Toggled;
                if (SettingsPanel.SpotifyCanvasPriorityToggle != null)
                    SettingsPanel.SpotifyCanvasPriorityToggle.Toggled += SpotifyCanvasPriorityToggle_Toggled;
                SettingsPanel.SpotifySaveSpDcClick += SettingsPanel_SpotifySaveSpDcClick;
                SettingsPanel.SpotifyClearSpDcClick += SettingsPanel_SpotifyClearSpDcClick;
                SettingsPanel.RegionComboBox.SelectionChanged += RegionComboBox_SelectionChanged;
                if (SettingsPanel.LanguageComboBox != null)
                    SettingsPanel.LanguageComboBox.SelectionChanged += LanguageComboBox_SelectionChanged;
                if (SettingsPanel.AppLanguageComboBox != null)
                    SettingsPanel.AppLanguageComboBox.SelectionChanged += AppLanguageComboBox_SelectionChanged;
                SettingsPanel.LiveTileToggle.Toggled += LiveTileToggle_Toggled;
                SettingsPanel.LiveTileModeComboBox.SelectionChanged += LiveTileModeComboBox_SelectionChanged;
                SettingsPanel.LiveTileSpeedComboBox.SelectionChanged += LiveTileSpeedComboBox_SelectionChanged;
            }
            catch { }
        }

        private void OlmpServerToggle_Toggled(object sender, RoutedEventArgs e)
        {
            try
            {
                bool isEnabled = SettingsPanel.OlmpServerToggle.IsOn;
                var settings = ApplicationData.Current.LocalSettings.Values;
                settings["EnableOlmpServer"] = isEnabled;

                var vs = new Windows.Foundation.Collections.ValueSet();
                vs["SetOlmpEnabled"] = isEnabled;
                EnsureBackgroundPlayer();
                BackgroundMediaPlayer.SendMessageToBackground(vs);

                if (!isEnabled)
                {
                    UpdateOlmpStatusUI(false);
                }
                else
                {
                    if (SettingsPanel.OlmpStatusText != null)
                    {
                        SettingsPanel.OlmpStatusText.Text = Services.Loc.T("Settings_OlmpStatusRestarting", "Restarting...");
                    }
                }
            }
            catch { }
        }

        private void SettingsPanel_RestartOlmpClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (SettingsPanel.OlmpStatusText != null)
                {
                    SettingsPanel.OlmpStatusText.Text = Services.Loc.T("Settings_OlmpStatusRestarting", "Restarting...");
                }
                ShowToast(Services.Loc.T("Toast_OlmpRestarting", "Restarting OLMP server..."));

                var vs = new Windows.Foundation.Collections.ValueSet();
                vs["RestartOlmpServer"] = true;
                EnsureBackgroundPlayer();
                BackgroundMediaPlayer.SendMessageToBackground(vs);
            }
            catch { }
        }

        public void RequestOlmpStatus()
        {
            try
            {
                var vs = new Windows.Foundation.Collections.ValueSet();
                vs["GetOlmpStatus"] = true;
                EnsureBackgroundPlayer();
                BackgroundMediaPlayer.SendMessageToBackground(vs);
            }
            catch { }
        }

        private async void RegionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selectedRegion = SettingsPanel.RegionComboBox.SelectedItem as ComboBoxItem;
            if (selectedRegion == null || selectedRegion.Tag == null) return;

            string regionTag = selectedRegion.Tag.ToString();
            if (regionTag == "AUTO")
                regionTag = DetectOsRegion();

            var settings = ApplicationData.Current.LocalSettings.Values;
            string oldRegion = settings.ContainsKey("TrendingRegion") ? settings["TrendingRegion"].ToString() : "";

            // Only reload if region actually changed
            if (regionTag == oldRegion) return;

            settings["TrendingRegion"] = regionTag;
            InnerTubeClient.SetRegion(regionTag);

            string appLang = settings.ContainsKey("AppLanguage") ? settings["AppLanguage"].ToString() : "AUTO";
            if (appLang == "AUTO")
            {
                InnerTubeClient.SetLanguage(AutoContentLanguage(regionTag));
                UpdateLocalizedUI();
            }

            ShowToast(Services.Loc.T("Toast_LocationChanged", "Location changed!"));

            if (IsInternetAvailable())
            {
                homeTracks.Clear();
                HomeDynamicSections.ItemsSource = null;
                InnerTubeClient.ClearHomeCache();
                await LoadHomeRecommendations();
            }
        }

        private async void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SettingsPanel.LanguageComboBox == null) return;
            var selectedLang = SettingsPanel.LanguageComboBox.SelectedItem as ComboBoxItem;
            if (selectedLang == null || selectedLang.Tag == null) return;

            string langTag = selectedLang.Tag.ToString();
            var settings = ApplicationData.Current.LocalSettings.Values;
            string oldLang = settings.ContainsKey("AppLanguage") ? settings["AppLanguage"].ToString() : "AUTO";

            // Only reload if language actually changed
            if (langTag == oldLang) return;

            settings["AppLanguage"] = langTag;
            if (langTag == "AUTO")
            {
                string currentRegion = settings.ContainsKey("TrendingRegion") ? settings["TrendingRegion"].ToString() : DetectOsRegion();
                InnerTubeClient.SetLanguage(AutoContentLanguage(currentRegion));
            }
            else
            {
                InnerTubeClient.SetLanguage(langTag);
            }

            UpdateLocalizedUI();

            ShowToast(Services.Loc.T("Toast_LanguageChanged", "Language changed!"));

            if (IsInternetAvailable())
            {
                homeTracks.Clear();
                HomeDynamicSections.ItemsSource = null;
                InnerTubeClient.ClearHomeCache();
                await LoadHomeRecommendations();
            }
        }

        /// <summary>
        /// App interface language. WP8.1 cannot swap its own resources while the app runs, so this saves the pick and
        /// asks for a restart; the new language is there on the next launch.
        /// </summary>
        private void AppLanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SettingsPanel.AppLanguageComboBox == null) return;
            var selected = SettingsPanel.AppLanguageComboBox.SelectedItem as ComboBoxItem;
            if (selected == null || selected.Tag == null) return;

            string tag = selected.Tag.ToString();
            if (tag == Services.Loc.SavedLanguage()) return;

            Services.Loc.SaveLanguage(tag);
            ShowToast(Services.Loc.T("Toast_AppLanguageRestart", "App language saved — restart the app to apply it"));
        }





        private void AutoplayToggle_Toggled(object sender, RoutedEventArgs e)
        {
            ApplicationData.Current.LocalSettings.Values["Autoplay"] = SettingsPanel.AutoplayToggle.IsOn;
        }

        private void GaplessToggle_Toggled(object sender, RoutedEventArgs e)
        {
            ApplicationData.Current.LocalSettings.Values["GaplessPlayback"] = SettingsPanel.GaplessToggle.IsOn;
        }

        private void AnimatedArtworkToggle_Toggled(object sender, RoutedEventArgs e)
        {
            Services.AnimatedArtworkService.IsEnabled = SettingsPanel.AnimatedArtworkToggle.IsOn;
            _artworkLookedUpId = null;
            UpdateAnimatedArtwork();
        }

        private void SpotifyCanvasToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SettingsPanel.SpotifyCanvasToggle == null) return;
            Services.SpotifyCanvas.SpotifyCanvasService.IsEnabled = SettingsPanel.SpotifyCanvasToggle.IsOn;
            _artworkLookedUpId = null;
            UpdateAnimatedArtwork();
        }

        private void SpotifyCanvasPriorityToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SettingsPanel.SpotifyCanvasPriorityToggle == null) return;
            Services.SpotifyCanvas.SpotifyCanvasService.PreferCanvasFirst = SettingsPanel.SpotifyCanvasPriorityToggle.IsOn;
            _artworkLookedUpId = null;
            _artworkCanvasFailedId = null;
            UpdateAnimatedArtwork();
        }

        private void UpdateSpotifyCanvasStatusUI()
        {
            if (SettingsPanel.SpotifyCanvasStatusText == null) return;
            if (!Services.SpotifyCanvas.SpotifyCanvasService.HasSpDc)
            {
                SettingsPanel.SpotifyCanvasStatusText.Text = "Not configured";
                SettingsPanel.SpotifyCanvasStatusText.Foreground = _authGrayBrush;
            }
            else if (Services.SpotifyCanvas.SpotifyCanvasService.IsSpDcInvalid)
            {
                SettingsPanel.SpotifyCanvasStatusText.Text = "sp_dc expired or invalid — please update";
                SettingsPanel.SpotifyCanvasStatusText.Foreground = _authRedBrush;
            }
            else
            {
                string status = "Connected (sp_dc saved)";
                if (!string.IsNullOrEmpty(Services.SpotifyCanvas.SpotifyCanvasService.LastStatus))
                    status += "\n" + Services.SpotifyCanvas.SpotifyCanvasService.LastStatus;
                SettingsPanel.SpotifyCanvasStatusText.Text = status;
                SettingsPanel.SpotifyCanvasStatusText.Foreground = _greenBrush;
            }
        }

        private async void SettingsPanel_SpotifySaveSpDcClick(object sender, RoutedEventArgs e)
        {
            string raw = SettingsPanel.SpotifySpDcTextBox != null ? SettingsPanel.SpotifySpDcTextBox.Text : "";
            if (string.IsNullOrWhiteSpace(raw))
            {
                ShowToast("Please paste a valid sp_dc cookie");
                return;
            }
            if (SettingsPanel.SpotifySaveSpDcBtn != null) SettingsPanel.SpotifySaveSpDcBtn.IsEnabled = false;
            if (SettingsPanel.SpotifyCanvasStatusText != null)
            {
                SettingsPanel.SpotifyCanvasStatusText.Text = "Verifying sp_dc via TLS 1.2...";
                SettingsPanel.SpotifyCanvasStatusText.Foreground = _authOrangeBrush;
            }
            try
            {
                bool ok = await Services.SpotifyCanvas.SpotifyCanvasService.ValidateSpDcAsync(raw, System.Threading.CancellationToken.None);
                if (ok)
                {
                    Services.SpotifyCanvas.SpotifyCanvasService.SpDc = raw;
                    if (SettingsPanel.SpotifySpDcTextBox != null)
                        SettingsPanel.SpotifySpDcTextBox.Text = Services.SpotifyCanvas.SpotifyCanvasService.SpDc;
                    await Services.SpotifyCanvas.SpotifyCanvasService.ClearAllCacheAsync();
                    _artworkLookedUpId = null;
                    _artworkCanvasFailedId = null;
                    UpdateSpotifyCanvasStatusUI();
                    UpdateAnimatedArtwork();
                    ShowToast("Spotify sp_dc verified!");
                }
                else
                {
                    if (SettingsPanel.SpotifyCanvasStatusText != null)
                    {
                        SettingsPanel.SpotifyCanvasStatusText.Text = "Invalid or expired sp_dc";
                        SettingsPanel.SpotifyCanvasStatusText.Foreground = _authRedBrush;
                    }
                    ShowToast("Invalid or expired sp_dc");
                }
            }
            catch (Exception ex)
            {
                if (SettingsPanel.SpotifyCanvasStatusText != null)
                {
                    SettingsPanel.SpotifyCanvasStatusText.Text = "Verify error: " + ex.Message;
                    SettingsPanel.SpotifyCanvasStatusText.Foreground = _authRedBrush;
                }
                ShowToast("Spotify verify failed");
            }
            finally
            {
                if (SettingsPanel.SpotifySaveSpDcBtn != null) SettingsPanel.SpotifySaveSpDcBtn.IsEnabled = true;
            }
        }

        private async void SettingsPanel_SpotifyClearSpDcClick(object sender, RoutedEventArgs e)
        {
            Services.SpotifyCanvas.SpotifyCanvasService.SpDc = string.Empty;
            await Services.SpotifyCanvas.SpotifyCanvasService.ClearAllCacheAsync();
            if (SettingsPanel.SpotifySpDcTextBox != null) SettingsPanel.SpotifySpDcTextBox.Text = string.Empty;
            _artworkLookedUpId = null;
            _artworkCanvasFailedId = null;
            UpdateSpotifyCanvasStatusUI();
            UpdateAnimatedArtwork();
            ShowToast("Spotify sp_dc cleared");
        }

        private bool _isCheckingForUpdate;

        private void AutoCheckUpdateToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SettingsPanel.AutoCheckUpdateToggle == null) return;
            Services.AppUpdateService.AutoCheckEnabled = SettingsPanel.AutoCheckUpdateToggle.IsOn;
        }

        private void UpdateCheckForUpdateStatusUI(bool isChecking)
        {
            if (SettingsPanel.CheckForUpdateStatusText == null) return;
            if (isChecking)
            {
                SettingsPanel.CheckForUpdateStatusText.Text = Services.Loc.T("Settings_CheckingUpdate", "Checking...");
                return;
            }

            long lastMs = Services.AppUpdateService.LastCheckedAtMs;
            if (lastMs > 0L)
            {
                string formatted = Services.AppUpdateRules.FormatTimestampMs(lastMs);
                SettingsPanel.CheckForUpdateStatusText.Text = Services.Loc.F("Settings_LastCheckedAt", "Last checked: {0}", formatted);
            }
            else
            {
                SettingsPanel.CheckForUpdateStatusText.Text = Services.Loc.T("Settings_NeverChecked", "Not checked yet");
            }
        }

        private async void SettingsPanel_CheckForUpdateClick(object sender, RoutedEventArgs e)
        {
            await CheckForAppUpdateAsync(userInitiated: true);
        }

        private async Task CheckForAppUpdateAsync(bool userInitiated)
        {
            if (_isCheckingForUpdate) return;
            if (!IsInternetAvailable())
            {
                if (userInitiated)
                {
                    ShowToast(Services.Loc.T("Toast_NoInternetConnection", "No Internet connection"));
                }
                return;
            }

            _isCheckingForUpdate = true;
            if (SettingsPanel.CheckForUpdateBtn != null) SettingsPanel.CheckForUpdateBtn.IsEnabled = false;
            UpdateCheckForUpdateStatusUI(isChecking: true);

            try
            {
                Services.AppUpdateCheckResult result = await Services.AppUpdateService.CheckForUpdateAsync(
                    System.Threading.CancellationToken.None);

                UpdateCheckForUpdateStatusUI(isChecking: false);

                if (result != null && result.Success && result.IsUpdateAvailable && result.Release != null)
                {
                    if (AppUpdateDialog != null)
                    {
                        AppUpdateDialog.Show(result.Release);
                    }
                }
                else if (userInitiated)
                {
                    if (result != null && result.Success)
                    {
                        ShowToast(Services.Loc.T("Toast_UpToDate", "You are on the latest version"));
                    }
                    else
                    {
                        string err = (result != null && !string.IsNullOrEmpty(result.ErrorMessage))
                            ? result.ErrorMessage
                            : Services.Loc.T("Err_Unknown", "Unknown error");
                        ShowToast(Services.Loc.F("Toast_UpdateCheckFailed", "Update check failed: {0}", err));
                    }
                }
            }
            catch (Exception ex)
            {
                UpdateCheckForUpdateStatusUI(isChecking: false);
                if (userInitiated)
                {
                    ShowToast(Services.Loc.F("Toast_UpdateCheckFailed", "Update check failed: {0}", ex.Message));
                }
            }
            finally
            {
                _isCheckingForUpdate = false;
                if (SettingsPanel.CheckForUpdateBtn != null) SettingsPanel.CheckForUpdateBtn.IsEnabled = true;
            }
        }

        private void NormalizeVolumeToggle_Toggled(object sender, RoutedEventArgs e)
        {
            ApplicationData.Current.LocalSettings.Values["NormalizeVolume"] = SettingsPanel.NormalizeVolumeToggle.IsOn;
            try { _appMediaPlayer.Volume = SettingsPanel.NormalizeVolumeToggle.IsOn ? 0.75 : 1.0; } catch { }
        }

        private void SplashAnimationToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SettingsPanel.SplashAnimationToggle == null) return;
            var settings = ApplicationData.Current.LocalSettings.Values;
            settings["EnableSplashAnimation"] = SettingsPanel.SplashAnimationToggle.IsOn;
        }

        private async void SmartDownloadsToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (SettingsPanel.SmartDownloadsToggle == null) return;
            var settings = ApplicationData.Current.LocalSettings.Values;
            settings["SmartDownloads"] = SettingsPanel.SmartDownloadsToggle.IsOn;
            if (SettingsPanel.SmartDownloadsToggle.IsOn)
            {
                await TriggerSmartDownloadsAsync();
            }
        }

        private void LiveTileToggle_Toggled(object sender, RoutedEventArgs e)
        {
            YTMusicWP.Services.TileService.IsLiveTileEnabled = SettingsPanel.LiveTileToggle.IsOn;
            if (SettingsPanel.LiveTileToggle.IsOn && homeTracks != null && homeTracks.Count > 0)
            {
                YTMusicWP.Services.TileService.UpdateRecommendations(homeTracks, favoriteTracks, historyTracks);
            }
        }

        private void LiveTileModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            YTMusicWP.Services.TileService.LiveTileMode = SettingsPanel.LiveTileModeComboBox.SelectedIndex;
            if (SettingsPanel.LiveTileModeComboBox.SelectedIndex == 0 && homeTracks != null && homeTracks.Count > 0)
            {
                YTMusicWP.Services.TileService.UpdateRecommendations(homeTracks, favoriteTracks, historyTracks, 5, true);
            }
            else if (SettingsPanel.LiveTileModeComboBox.SelectedIndex == 1)
            {
                YTMusicWP.Services.TileService.ClearLiveTile();
                if (currentTrack != null)
                {
                    YTMusicWP.Services.TileService.UpdateNowPlayingWithQueue(currentTrack.Title, currentTrack.ChannelName, currentTrack.ThumbnailUrl, currentQueueTracks);
                }
            }
            else if (SettingsPanel.LiveTileModeComboBox.SelectedIndex == 2)
            {
                YTMusicWP.Services.TileService.ClearLiveTile();
            }
        }

        private void LiveTileSpeedComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            YTMusicWP.Services.TileService.LiveTileSpeed = SettingsPanel.LiveTileSpeedComboBox.SelectedIndex;
            if (SettingsPanel.LiveTileToggle.IsOn && homeTracks != null && homeTracks.Count > 0)
            {
                YTMusicWP.Services.TileService.UpdateRecommendations(homeTracks, favoriteTracks, historyTracks, 5, true);
            }
        }

        private void NowPlayingStyleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SettingsPanel.NowPlayingStyleComboBox == null) return;
            int idx = SettingsPanel.NowPlayingStyleComboBox.SelectedIndex;
            var item = SettingsPanel.NowPlayingStyleComboBox.SelectedItem as ComboBoxItem;
            string styleTag = (item != null && item.Tag != null) ? item.Tag.ToString() : idx.ToString();
            var settings = Windows.Storage.ApplicationData.Current.LocalSettings;
            settings.Values["NowPlayingStyle"] = styleTag;
            _isAppleMusicStyle = (idx == 1);
            ApplyNowPlayingStyle();
        }

        private async void RefreshStorageStats_Click(object sender, RoutedEventArgs e)
        {
            await UpdateStorageDisplayAsync();
            ShowToast(Services.Loc.T("Toast_StorageRefreshed", "Storage refreshed"));
        }

        private async void CleanAllCache_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int count = await CleanAllCacheInternalAsync();
                await UpdateStorageDisplayAsync();
                ShowToast(Services.Loc.F("Toast_CacheCleaned", "Cleaned {0} cache items", count));
            }
            catch
            {
                ShowToast(Services.Loc.T("Toast_CacheCleanError", "Error cleaning cache"));
            }
        }

        private async void ClearCache_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int count = await CleanImageCacheInternalAsync();
                await UpdateStorageDisplayAsync();
                ShowToast(Services.Loc.F("Toast_ImagesCleared", "Cleared {0} cached images", count));
            }
            catch
            {
                ShowToast(Services.Loc.T("Toast_ImageCacheClearError", "Error clearing image cache"));
            }
        }

        private async void ClearTempStreams_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int count = await CleanTempStreamsInternalAsync();
                await UpdateStorageDisplayAsync();
                ShowToast(Services.Loc.F("Toast_TempStreamsCleared", "Cleared {0} temp stream files", count));
            }
            catch
            {
                ShowToast(Services.Loc.T("Toast_TempStreamsClearError", "Error clearing temp streams"));
            }
        }

        private async void LogoutGoogle_Click(object sender, RoutedEventArgs e)
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            settings.Remove("GoogleAccessToken");
            settings.Remove("GoogleRefreshToken");
            settings.Remove("GoogleClientId");
            settings.Remove("GoogleClientSecret");
            settings.Remove("GoogleTokenExpiry");

            // Clear Cookie Auth
            settings.Remove("GoogleCookieString");
            settings.Remove("GoogleSAPISID");
            settings.Remove("GoogleAuthUser");
            settings.Remove("GooglePageId");
            InnerTubeClient.ClearCookieAuth();
            InnerTubeClient.ClearCachedPlaybackTracking();
            StopPlaybackTrackingSession();
            await Services.AccountStore.ClearAsync();
            RenderAccountList();

            // Clear WebView cookies physically
            try
            {
                var filter = new Windows.Web.Http.Filters.HttpBaseProtocolFilter();
                var cookieManager = filter.CookieManager;
                var cookies = cookieManager.GetCookies(new Uri("https://google.com"));
                foreach (var cookie in cookies) cookieManager.DeleteCookie(cookie);
                cookies = cookieManager.GetCookies(new Uri("https://youtube.com"));
                foreach (var cookie in cookies) cookieManager.DeleteCookie(cookie);
                cookies = cookieManager.GetCookies(new Uri("https://accounts.google.com"));
                foreach (var cookie in cookies) cookieManager.DeleteCookie(cookie);
                cookies = cookieManager.GetCookies(new Uri("https://music.youtube.com"));
                foreach (var cookie in cookies) cookieManager.DeleteCookie(cookie);
                cookies = cookieManager.GetCookies(new Uri("https://www.youtube.com"));
                foreach (var cookie in cookies) cookieManager.DeleteCookie(cookie);
            }
            catch { }

            _youtubeUserPlaylists.Clear();
            _youtubeSubscriptions.Clear();
            _mixedForYouItems.Clear();
            _mixLastFetchedAt = DateTime.MinValue;
            _mixLoadSeq++;
            if (MixForYouPanel != null) MixForYouPanel.Clear();
            favoriteTracks.Clear();
            historyTracks.Clear();

            // Clear all cached YouTube data
            try { var f = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_playlists_cache.json"); await f.DeleteAsync(); } catch { }
            try { var f = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_mixes_cache.json"); await f.DeleteAsync(); } catch { }
            try { var f = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_subs_cache.json"); await f.DeleteAsync(); } catch { }
            try { var f = await ApplicationData.Current.LocalFolder.GetFileAsync("favorites.json"); await f.DeleteAsync(); } catch { }
            try { var f = await ApplicationData.Current.LocalFolder.GetFileAsync("history.json"); await f.DeleteAsync(); } catch { }
            try { await YTMusicWP.Services.DatabaseHelper.ClearHistoryAsync(); } catch { }
            try { await YTMusicWP.Services.DatabaseHelper.ClearFavoritesAsync(); } catch { }

            SettingsPanel.LoginStatusText.Text = "Not logged in";
            SettingsPanel.LoginStatusText.Foreground = _authGrayBrush;
            SettingsPanel.ClientIdTextBox.Text = "";
            SettingsPanel.ClientSecretTextBox.Text = "";
            UpdateAccountPanel(false);

            // Reset avatar to default
            HomeAvatarImage.Visibility = Visibility.Collapsed;
            HomeAvatarFallback.Visibility = Visibility.Visible;
            HomeAvatarLetter.Text = "Y";
            LibraryPanel.LibAvatarImage.Visibility = Visibility.Collapsed;
            LibraryPanel.LibAvatarFallback.Visibility = Visibility.Visible;
            LibraryPanel.LibAvatarLetter.Text = "Y";
            settings.Remove("GoogleAvatarUrl");
            settings.Remove("GoogleUserName");

            RefreshLibraryList();
            
            // Clear home screen UI and force a reload for guest content
            homeTracks.Clear();
            HomeDynamicSections.ItemsSource = null;
            if (IsInternetAvailable())
            {
                InnerTubeClient.ClearHomeCache();
                var _ = LoadHomeRecommendations();
            }

            ShowToast(Services.Loc.T("Toast_LoggedOut", "Logged out successfully"));
        }

        private async void CopyAuthLink_Click(object sender, RoutedEventArgs e)
        {
            string clientId = SettingsPanel.ClientIdTextBox.Text.Trim();
            if (string.IsNullOrEmpty(clientId))
            {
                ShowToast(Services.Loc.T("Toast_EnterClientId", "Please enter Client ID first!"));
                return;
            }

            string authUrl = "https://accounts.google.com/o/oauth2/v2/auth?" +
                             "client_id=" + Uri.EscapeDataString(clientId) +
                             "&redirect_uri=http://localhost" +
                             "&response_type=code" +
                             "&scope=https://www.googleapis.com/auth/youtube" +
                             "&access_type=offline";

            await Windows.System.Launcher.LaunchUriAsync(new Uri(authUrl));
            ShowToast(Services.Loc.T("Toast_OpeningBrowser", "Opening browser! After approving on PC, return here."));
        }
        private string _deviceVerificationUrl = "";
        private string _deviceUserCode = "";
        private bool _deviceCodePolling = false;

        private async void LoginGoogle_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _cookieLoginActive = false;
                if (LoginWebContainer.LoginWebView != null) LoginWebContainer.LoginWebView.Visibility = Visibility.Collapsed;
                if (LoginWebContainer.LoginWebLoading != null) LoginWebContainer.LoginWebLoading.Visibility = Visibility.Collapsed;
                Services.MotionHelper.ShowPage(LoginWebContainer);
                LoginWebContainer.DeviceCodeText.Text = "----";
                LoginWebContainer.DeviceCodeQrImage.Source = null;
                LoginWebContainer.DeviceCodeQrLoading.Visibility = Visibility.Visible;
                LoginWebContainer.DeviceCodeStatus.Text = "Requesting code...";
                LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Visible;

                await StartDeviceCodeFlow();
            }
            catch { }
        }

        private async void OpenDeviceBrowser_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_deviceVerificationUrl))
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri(_deviceVerificationUrl));
            }
            else
            {
                await Windows.System.Launcher.LaunchUriAsync(new Uri("https://www.google.com/device"));
            }
        }

        private async void CloseLoginWeb_Click(object sender, RoutedEventArgs e)
        {
            bool wasCookie = _cookieLoginActive;
            _cookieLoginActive = false;
            _deviceCodePolling = false;
            if (LoginWebContainer.LoginWebView != null) LoginWebContainer.LoginWebView.Visibility = Visibility.Collapsed;
            if (LoginWebContainer.LoginWebLoading != null) LoginWebContainer.LoginWebLoading.Visibility = Visibility.Collapsed;
            Services.MotionHelper.HidePage(LoginWebContainer);
            LoginWebContainer.DeviceCodeQrImage.Source = null;

            if (wasCookie)
            {
                try { await ExtractAndSaveCookiesAsync(""); } catch { }
            }
        }

        private async Task StartDeviceCodeFlow()
        {
            try
            {
                using (var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("client_id", _builtInClientId),
                    new KeyValuePair<string, string>("scope", "https://www.googleapis.com/auth/youtube openid profile")
                }))
                using (var response = await _apiClient.PostAsync("https://oauth2.googleapis.com/device/code", content))
                {
                    string resultJson = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        var json = JObject.Parse(resultJson);
                        string deviceCode = json["device_code"]?.ToString();
                        string userCode = json["user_code"]?.ToString();
                        string verificationUrl = json["verification_url"]?.ToString() ?? "https://www.google.com/device";
                        int expiresIn = json["expires_in"]?.Value<int>() ?? 1800;
                        int interval = json["interval"]?.Value<int>() ?? 5;

                        _deviceUserCode = userCode;
                        _deviceVerificationUrl = verificationUrl;

                        LoginWebContainer.DeviceCodeText.Text = userCode ?? "ERROR";
                        LoginWebContainer.DeviceCodeStatus.Text = "Waiting for you to sign in...";

                        // Generate QR Code bitmap with auto-fill URL
                        string qrUrl = !string.IsNullOrEmpty(userCode)
                            ? ("https://www.google.com/device?user_code=" + userCode)
                            : verificationUrl;

                        var qrBitmap = Services.QrCodeGenerator.GenerateQrBitmap(qrUrl, 4, 3);
                        if (qrBitmap != null)
                        {
                            LoginWebContainer.DeviceCodeQrImage.Source = qrBitmap;
                        }
                        else
                        {
                            LoginWebContainer.DeviceCodeQrImage.Source = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri("https://api.qrserver.com/v1/create-qr-code/?size=250x250&data=" + Uri.EscapeDataString(qrUrl)));
                        }
                        LoginWebContainer.DeviceCodeQrLoading.Visibility = Visibility.Collapsed;

                        // Start polling for user authorization
                        _deviceCodePolling = true;
                        await PollDeviceCodeAsync(deviceCode, interval, expiresIn);
                    }
                    else
                    {
                        LoginWebContainer.DeviceCodeText.Text = "ERROR";
                        LoginWebContainer.DeviceCodeStatus.Text = "Failed to get code. Try again.";
                        LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;
                        LoginWebContainer.DeviceCodeQrLoading.Visibility = Visibility.Collapsed;
                    }
                }
            }
            catch
            {
                LoginWebContainer.DeviceCodeText.Text = "ERROR";
                LoginWebContainer.DeviceCodeStatus.Text = "Network error. Check your connection.";
                LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;
                LoginWebContainer.DeviceCodeQrLoading.Visibility = Visibility.Collapsed;
            }
        }

        private async Task PollDeviceCodeAsync(string deviceCode, int interval, int expiresIn)
        {
            int elapsed = 0;
            while (_deviceCodePolling && elapsed < expiresIn)
            {
                await Task.Delay(interval * 1000);
                if (!_deviceCodePolling) return;
                elapsed += interval;

                try
                {
                    using (var content = new FormUrlEncodedContent(new[]
                    {
                        new KeyValuePair<string, string>("client_id", _builtInClientId),
                        new KeyValuePair<string, string>("client_secret", _builtInClientSecret),
                        new KeyValuePair<string, string>("device_code", deviceCode),
                        new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:device_code")
                    }))
                    using (var response = await _apiClient.PostAsync("https://oauth2.googleapis.com/token", content))
                    {
                        string resultJson = await response.Content.ReadAsStringAsync();
                        var json = JObject.Parse(resultJson);

                        if (response.IsSuccessStatusCode)
                        {
                            // Success! Got tokens
                            _deviceCodePolling = false;
                            string accessToken = json["access_token"]?.ToString();
                            string refreshToken = json["refresh_token"]?.ToString() ?? "";

                            var settings = ApplicationData.Current.LocalSettings.Values;
                            settings["GoogleAccessToken"] = accessToken;
                            SettingsPanel.SyncNowBtn.Visibility = Visibility.Visible;
                            settings["GoogleRefreshToken"] = refreshToken;
                            long expiresInSec = json["expires_in"]?.Value<long>() ?? 3600;
                            settings["GoogleTokenExpiry"] = DateTimeOffset.UtcNow.AddSeconds(expiresInSec - 60).UtcDateTime.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                            SettingsPanel.SyncNowBtn.Visibility = Visibility.Visible;

                            LoginWebContainer.DeviceCodeStatus.Text = "Success! Syncing...";
                            LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;

                            UpdateAccountPanel(true, "Logged In & Syncing...");
                            SettingsPanel.LoginStatusText.Foreground = _greenBrush;
                            ShowToast(Services.Loc.T("Toast_LoginSyncing", "Login successful! Syncing..."));

                            await SyncAllAsync(accessToken);

                            Services.MotionHelper.HidePage(LoginWebContainer);
                            return;
                        }
                        else
                        {
                            string error = json["error"]?.ToString() ?? "";
                            if (error == "authorization_pending")
                            {
                                // User hasn't approved yet, keep polling
                                continue;
                            }
                            else if (error == "slow_down")
                            {
                                interval += 2; // Increase polling interval
                                continue;
                            }
                            else
                            {
                                // access_denied, expired_token, etc.
                                _deviceCodePolling = false;
                                LoginWebContainer.DeviceCodeStatus.Text = "Login failed: " + error;
                                LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;
                                return;
                            }
                        }
                    }
                }
                catch
                {
                    // Network error, retry
                    LoginWebContainer.DeviceCodeStatus.Text = "Network issue, retrying...";
                }
            }

            // Expired
            if (_deviceCodePolling)
            {
                _deviceCodePolling = false;
                LoginWebContainer.DeviceCodeStatus.Text = "Code expired. Please try again.";
                LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;
            }
        }

        // ==========================================
        // COOKIE-BASED LOGIN (WebView → Google → extract cookies)
        // ==========================================
        private bool _cookieLoginActive = false;

        private void LoginCookie_Click(object sender, RoutedEventArgs e)
        {
            _cookieLoginActive = true;
            Services.MotionHelper.ShowPage(LoginWebContainer);

            // Hide the Device Code UI, show WebView instead
            LoginWebContainer.LoginWebView.Visibility = Visibility.Visible;
            LoginWebContainer.LoginWebLoading.Visibility = Visibility.Visible;

            // Hide device code elements
            LoginWebContainer.DeviceCodeStatus.Text = "Signing in via browser...";
            LoginWebContainer.DeviceCodeProgress.Visibility = Visibility.Collapsed;

            // Navigate to Google login → redirect to YouTube Music
            LoginWebContainer.LoginWebView.Navigate(new Uri("https://accounts.google.com/ServiceLogin?continue=https%3A%2F%2Fmusic.youtube.com%2F&hl=en"));
        }

        private void LoginWebView_NavigationStarting(WebView sender, WebViewNavigationStartingEventArgs args)
        {
            if (_cookieLoginActive)
                LoginWebContainer.LoginWebLoading.Visibility = Visibility.Visible;
        }

        private void LoginWebView_NavigationFailed(object sender, WebViewNavigationFailedEventArgs e)
        {
            if (_cookieLoginActive)
            {
                LoginWebContainer.LoginWebLoading.Visibility = Visibility.Collapsed;
                LoginWebContainer.DeviceCodeStatus.Text = "Navigation failed. Check your connection.";
            }
        }

        private async void LoginWebView_NavigationCompleted(WebView sender, WebViewNavigationCompletedEventArgs args)
        {
            LoginWebContainer.LoginWebLoading.Visibility = Visibility.Collapsed;

            if (!_cookieLoginActive) return;

            string currentUrl = sender.Source?.ToString() ?? "";

            // Check if we've landed on YouTube Music (login complete) or if Google threw an "unsupported browser" error
            // Actually, let's just aggressively check for the SAPISID cookie on EVERY navigation complete.
            // If the user logs in but gets stuck on the "browser not supported" page, the cookie is usually already set!
            await ExtractAndSaveCookiesAsync(currentUrl);
        }

        private async Task ExtractAndSaveCookiesAsync(string currentUrl)
        {
            try
            {
                var filter = new Windows.Web.Http.Filters.HttpBaseProtocolFilter();
                var cookieManager = filter.CookieManager;
                var cookies = cookieManager.GetCookies(new Uri("https://music.youtube.com"));

                string sapisid = null;
                var cookieParts = new System.Collections.Generic.List<string>();

                foreach (var cookie in cookies)
                {
                    cookieParts.Add(cookie.Name + "=" + cookie.Value);

                    if (cookie.Name == "SAPISID")
                    {
                        sapisid = cookie.Value; // Always prefer SAPISID over __Secure-3PAPISID
                    }
                    else if (cookie.Name == "__Secure-3PAPISID" && sapisid == null)
                    {
                        sapisid = cookie.Value;
                    }
                }

                // If we don't have the cookie yet, we just wait for the user to finish logging in.
                if (string.IsNullOrEmpty(sapisid) || cookieParts.Count < 3)
                {
                    // If they reached YouTube Music but still no cookie, maybe show an error
                    if (currentUrl.Contains("music.youtube.com") && !currentUrl.Contains("accounts.google.com"))
                    {
                        LoginWebContainer.DeviceCodeStatus.Text = "Login incomplete. Please try again.";
                    }
                    return;
                }

                string cookieString = string.Join("; ", cookieParts);

                // Stop watching navigations first: the account lookup below awaits, and another NavigationCompleted
                // would otherwise register the same session twice
                _cookieLoginActive = false;

                // Every identity of this session (its Google accounts and brand channels) joins the account list;
                // the one the browser had selected becomes active (saved to settings, used by InnerTubeClient)
                var signedIn = await RegisterSessionAccountsAsync(cookieString, sapisid);
                ApplyActiveAccount(signedIn);

                // Hide WebView
                LoginWebContainer.LoginWebView.Visibility = Visibility.Collapsed;
                LoginWebContainer.LoginWebLoading.Visibility = Visibility.Collapsed;
                Services.MotionHelper.HidePage(LoginWebContainer);

                UpdateAccountPanel(true, "Logged in (Cookie)");
                SettingsPanel.LoginStatusText.Foreground = _greenBrush;
                SettingsPanel.SyncNowBtn.Visibility = Visibility.Visible;
                if (CommentsSheetDialog != null) CommentsSheetDialog.RefreshAfterAuthChange();
                ShowToast(Services.Loc.T("Toast_LoginSuccess", "Login successful!"));

                // Fetch user info from cookie session
                await FetchCookieUserInfoAsync();
                await UpdateActiveAccountProfileAsync();
                LoadHomeAvatar();
                RenderAccountList();

                // Run full sync (Library, Liked Songs, etc.); the previously active account's library goes first
                await ResetAccountDataAsync();
                await SyncAllAsync();

                // Reload home with personalized content
                if (IsInternetAvailable())
                {
                    homeTracks.Clear();
                    HomeDynamicSections.ItemsSource = null;
                    InnerTubeClient.ClearHomeCache();
                    await LoadHomeRecommendations();
                }
            }
            catch
            {
                LoginWebContainer.DeviceCodeStatus.Text = "Failed to extract cookies. Try again.";
            }
        }

        private async Task FetchCookieUserInfoAsync()
        {
            try
            {
                // Use cookie auth to get account menu (contains user name + avatar)
                var extraParams = new JObject();
                var data = await InnerTubeClient.CookieInnerTubePostAsync("account/account_menu", extraParams);
                if (data != null && data["_error"] == null)
                {
                    var header = data["actions"]?[0]?["openPopupAction"]?["popup"]?["multiPageMenuRenderer"]?["header"]?["activeAccountHeaderRenderer"];
                    if (header != null)
                    {
                        string name = header["accountName"]?["runs"]?[0]?["text"]?.ToString();
                        string avatarUrl = header["accountPhoto"]?["thumbnails"]?[0]?["url"]?.ToString();

                        var settings = ApplicationData.Current.LocalSettings.Values;
                        if (!string.IsNullOrEmpty(name))
                        {
                            settings["GoogleUserName"] = name;
                            SettingsPanel.AccountUserName.Text = name;
                        }
                        if (!string.IsNullOrEmpty(avatarUrl))
                        {
                            settings["GoogleAvatarUrl"] = avatarUrl;
                        }
                    }
                }
            }
            catch { }
        }

        private async Task ProcessGoogleAuthCode(string authCode)
        {
            string clientId = _builtInClientId;
            string clientSecret = _builtInClientSecret;

            SettingsPanel.LoginStatusText.Text = "Status: Authenticating...";
            SettingsPanel.LoginStatusText.Foreground = _authOrangeBrush;

            try
            {
                using (var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("code", authCode),
                    new KeyValuePair<string, string>("client_id", clientId),
                    new KeyValuePair<string, string>("client_secret", clientSecret),
                    new KeyValuePair<string, string>("redirect_uri", "http://localhost"),
                    new KeyValuePair<string, string>("grant_type", "authorization_code")
                }))
                using (var response = await _apiClient.PostAsync("https://oauth2.googleapis.com/token", content))
                {
                    string resultJson = await response.Content.ReadAsStringAsync();

                    if (response.IsSuccessStatusCode)
                    {
                        var json = JObject.Parse(resultJson);
                        string accessToken = json["access_token"]?.ToString();
                        string refreshToken = json["refresh_token"]?.ToString() ?? "";

                        var settings = ApplicationData.Current.LocalSettings.Values;
                        settings["GoogleAccessToken"] = accessToken;
                        SettingsPanel.SyncNowBtn.Visibility = Visibility.Visible;
                        settings["GoogleRefreshToken"] = refreshToken;
                        settings["GoogleClientId"] = clientId;
                        settings["GoogleClientSecret"] = clientSecret;
                        // Token expiry: expires_in is seconds (typically 3600)
                        long expiresIn = json["expires_in"]?.Value<long>() ?? 3600;
                        settings["GoogleTokenExpiry"] = DateTimeOffset.UtcNow.AddSeconds(expiresIn - 60).UtcDateTime.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

                        ShowToast(Services.Loc.T("Toast_LoginSyncing", "Login successful! Syncing..."));
                        await SyncAllAsync(accessToken);
                    }
                    else
                    {
                        SettingsPanel.LoginStatusText.Text = "Status: Auth Failed";
                        SettingsPanel.LoginStatusText.Foreground = _authRedBrush;
                        ShowToast(Services.Loc.T("Toast_AuthError", "Auth Error! Please try again."));
                    }
                }
            }
            catch
            {
                SettingsPanel.LoginStatusText.Text = "Status: Network Error";
                SettingsPanel.LoginStatusText.Foreground = _authRedBrush;
                ShowToast(Services.Loc.T("Toast_NetworkError", "Network error. Please try again."));
            }
        }

        // ------------------------------------------
        // AUTHENTICATED INNERTUBE HELPER
        // ------------------------------------------
        

        

        // ------------------------------------------
        // SYNC LIKED VIDEOS
        // ------------------------------------------
        // SYNC LIKED VIDEOS (InnerTube browse VLLL)
        // ------------------------------------------
        private string _likedSongsContinuation = null;
        private bool _isLoadingMoreLiked = false;

        private async Task SyncLikedVideosAsync(string accessToken)
        {
            try
            {
                SettingsPanel.LoginStatusText.Text = "Status: Syncing Liked Songs...";
                _likedSongsContinuation = null;

                // Browse "VLLM" (Liked Music) if Cookie Auth, otherwise "VLLL" (Liked Videos)
                string playlistId = InnerTubeClient.HasCookieAuth ? "VLLM" : "VLLL";
                var json = await InnerTubeClient.AuthInnerTubePostAsync("browse", new JObject { ["browseId"] = playlistId }, accessToken);

                if (json["_error"] != null)
                {
                    SettingsPanel.LoginStatusText.Text = "Sync Error: " + json["_error"];
                    SettingsPanel.LoginStatusText.Foreground = _authOrangeBrush;
                    return;
                }

                // Replace the list only once the new one has arrived: clearing before the request emptied
                // Liked Songs whenever it failed (offline start, expired session)
                favoriteTracks.Clear();

                // Save continuation token for lazy loading
                _likedSongsContinuation = json.SelectToken("$..nextContinuationData.continuation")?.ToString()
                    ?? json.SelectToken("$..continuations[0]..continuation")?.ToString();

                ProcessLikedPlaylistResponse(json);
            }
            catch (Exception ex)
            {
                SettingsPanel.LoginStatusText.Text = "Sync Error: " + ex.Message;
                SettingsPanel.LoginStatusText.Foreground = _authRedBrush;
            }
        }

        /// <summary>
        /// Load more liked songs when user scrolls to bottom
        /// </summary>
        public async Task LoadMoreLikedSongsAsync()
        {
            if (_isLoadingMoreLiked || string.IsNullOrEmpty(_likedSongsContinuation)) return;

            _isLoadingMoreLiked = true;
            try
            {
                string token = await GetAccessTokenAsync();
                if (token == null && !InnerTubeClient.HasCookieAuth) return;

                var json = await InnerTubeClient.AuthInnerTubePostAsync("browse", new JObject { ["continuation"] = _likedSongsContinuation }, token);
                if (json["_error"] != null) { _likedSongsContinuation = null; return; }

                _likedSongsContinuation = json.SelectToken("$..nextContinuationData.continuation")?.ToString()
                    ?? json.SelectToken("$..continuations[0]..continuation")?.ToString();

                ProcessLikedPlaylistResponse(json);
            }
            catch { _likedSongsContinuation = null; }
            finally { _isLoadingMoreLiked = false; }
        }

        public bool HasMoreLikedSongs => !string.IsNullOrEmpty(_likedSongsContinuation);

        /// <summary>
        /// Parse InnerTube TVHTML5 playlist browse response (VLLL) to extract liked video metadata.
        /// TV client uses tileRenderer inside playlistVideoListRenderer.contents[]
        /// </summary>
        private void ProcessLikedPlaylistResponse(JObject json)
        {
            bool hasNew = false;
            
            // TVHTML5 returns: tvBrowseRenderer ? tvSurfaceContentRenderer ? twoColumnRenderer
            //   ? rightColumn ? playlistVideoListRenderer ? contents[] ? tileRenderer
            var renderers = json.SelectTokens("$..tileRenderer").ToList();
            
            // Also try other known renderer types as fallback
            if (renderers.Count == 0)
            {
                renderers = json.SelectTokens("$..playlistVideoRenderer")
                    .Union(json.SelectTokens("$..gridVideoRenderer"))
                    .Union(json.SelectTokens("$..playlistPanelVideoRenderer"))
                    .Union(json.SelectTokens("$..musicResponsiveListItemRenderer"))
                    .ToList();
            }

            System.Diagnostics.Debug.WriteLine("[LikedSync] Found " + renderers.Count + " renderers");

            foreach (var renderer in renderers)
            {
                try
                {
                    if (renderer["flexColumns"] != null)
                    {
                        var track = InnerTubeClient.ParseMusicListItem(new JObject { ["musicResponsiveListItemRenderer"] = renderer });
                        if (track != null && !string.IsNullOrEmpty(track.VideoId))
                        {
                            if (!favoriteTracks.Any(t => t.VideoId == track.VideoId))
                            {
                                favoriteTracks.Add(track);
                                hasNew = true;
                            }
                        }
                        continue;
                    }

                    // Extract videoId
                    string videoId = null;
                    try { videoId = renderer.SelectToken("onSelectCommand.watchEndpoint.videoId")?.ToString(); } catch { }
                    if (videoId == null) try { videoId = renderer.SelectToken("navigationEndpoint.watchEndpoint.videoId")?.ToString(); } catch { }
                    if (videoId == null) try { videoId = renderer["videoId"]?.ToString(); } catch { }

                    if (string.IsNullOrEmpty(videoId) || favoriteTracks.Any(t => t.VideoId == videoId)) continue;

                    // Title: metadata ? tileMetadataRenderer ? title ? simpleText
                    string title = null;
                    try { title = renderer.SelectToken("metadata.tileMetadataRenderer.title.simpleText")?.ToString(); } catch { }
                    if (title == null) try { title = renderer.SelectToken("metadata.tileMetadataRenderer.title.runs[0].text")?.ToString(); } catch { }
                    if (title == null) try { title = renderer.SelectToken("title.simpleText")?.ToString(); } catch { }
                    if (title == null) try { title = renderer.SelectToken("title.runs[0].text")?.ToString(); } catch { }

                    // Channel: metadata ? tileMetadataRenderer ? lines[0] ? lineRenderer ? items[0] ? lineItemRenderer ? text ? runs[0] ? text
                    string channel = "";
                    try { channel = renderer.SelectToken("metadata.tileMetadataRenderer.lines[0].lineRenderer.items[0].lineItemRenderer.text.runs[0].text")?.ToString(); } catch { }
                    if (string.IsNullOrEmpty(channel)) try { channel = renderer.SelectToken("shortBylineText.runs[0].text")?.ToString(); } catch { }
                    if (string.IsNullOrEmpty(channel)) try { channel = renderer.SelectToken("longBylineText.runs[0].text")?.ToString(); } catch { }

                    // Channel ID
                    string chId = "";
                    try { chId = renderer.SelectToken("metadata.tileMetadataRenderer.lines[0].lineRenderer.items[0].lineItemRenderer.text.runs[0].navigationEndpoint.browseEndpoint.browseId")?.ToString() ?? ""; } catch { }

                    // Thumbnail: header ? tileHeaderRenderer ? thumbnail ? thumbnails
                    string thumbUrl = "";
                    try
                    {
                        var thumbArr = renderer.SelectToken("header.tileHeaderRenderer.thumbnail.thumbnails");
                        if (thumbArr != null)
                        {
                            foreach (var t in thumbArr)
                            {
                                string u = t["url"]?.ToString();
                                if (!string.IsNullOrEmpty(u)) thumbUrl = u;
                            }
                        }
                    }
                    catch { }

                    if (string.IsNullOrEmpty(title)) title = "Video " + videoId;
                    if (title == "[Deleted video]" || title == "Deleted video" || title == "Private video") continue;
                    channel = CleanChannelName(channel ?? "");

                    favoriteTracks.Add(new YouTubeTrack
                    {
                        VideoId = videoId,
                        Title = title,
                        ChannelName = channel,
                        ChannelId = chId,
                        ThumbnailUrl = GetSquareThumbnail(thumbUrl)
                    });
                    hasNew = true;
                }
                catch { continue; }
            }

            if (hasNew) SaveFavoritesAsync();

            SettingsPanel.LoginStatusText.Text = "Synced! " + favoriteTracks.Count + (HasMoreLikedSongs ? "+" : "") + " liked songs";
            SettingsPanel.LoginStatusText.Foreground = _greenBrush;

            // Update track count display if viewing liked songs
            try { PlaylistDetailsTrackCount.Text = favoriteTracks.Count + (HasMoreLikedSongs ? "+" : "") + " songs"; } catch { }
        }

        // ------------------------------------------
        // SYNC ALL � Called after login and on app resume
        // ------------------------------------------
        private async Task SyncAllAsync(string accessToken = null)
        {
            await SyncLikedVideosAsync(accessToken);
            await LoadYouTubePlaylistsCacheAsync();
            await SyncPlaylistsAsync(accessToken);
            await SyncMixedForYouAsync();
            await SyncSubscriptionsAsync(accessToken);
            // Fetch YouTube profile avatar
            await FetchAndCacheAvatarAsync(accessToken);
            // Refresh Library UI to show synced playlists/subs
            await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () => RefreshLibraryList());
        }

        // ------------------------------------------
        // MIX FOR YOU (FEmusic_mixed_for_you)
        // ------------------------------------------
        private List<InnerTubeClient.MixPlaylistItem> _mixedForYouItems = new List<InnerTubeClient.MixPlaylistItem>();
        private DateTime _mixLastFetchedAt = DateTime.MinValue;
        private int _mixLoadSeq = 0;

        private async Task LoadMixesCacheAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_mixes_cache.json");
                string json = await FileIO.ReadTextAsync(file);
                var arr = JArray.Parse(json);
                var loaded = new List<InnerTubeClient.MixPlaylistItem>();
                foreach (var item in arr)
                {
                    string plId = item["PlaylistId"]?.ToString() ?? "";
                    string title = item["Title"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(plId) || string.IsNullOrEmpty(title)) continue;
                    loaded.Add(new InnerTubeClient.MixPlaylistItem
                    {
                        PlaylistId = plId,
                        Title = title,
                        Subtitle = item["Subtitle"]?.ToString() ?? "",
                        ThumbnailUrl = item["ThumbnailUrl"]?.ToString() ?? ""
                    });
                }
                _mixedForYouItems = loaded;
            }
            catch { }
        }

        private async void SaveMixesCacheAsync()
        {
            try
            {
                var snapshot = _mixedForYouItems.ToList();
                var arr = new JArray();
                foreach (var item in snapshot)
                {
                    arr.Add(new JObject
                    {
                        ["PlaylistId"] = item.PlaylistId,
                        ["Title"] = item.Title,
                        ["Subtitle"] = item.Subtitle ?? "",
                        ["ThumbnailUrl"] = item.ThumbnailUrl ?? ""
                    });
                }
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("yt_mixes_cache.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, arr.ToString());
            }
            catch { }
        }

        private async Task SyncMixedForYouAsync()
        {
            if (!InnerTubeClient.HasCookieAuth) return;
            int seq = ++_mixLoadSeq;
            try
            {
                var fresh = await InnerTubeClient.BrowseMixedForYouAsync();
                if (seq != _mixLoadSeq || !InnerTubeClient.HasCookieAuth) return;

                if (fresh != null && fresh.Count > 0)
                {
                    _mixedForYouItems = fresh;
                    _mixLastFetchedAt = DateTime.UtcNow;
                    SaveMixesCacheAsync();

                    await Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
                    {
                        if (_currentTab == MixTab && MixForYouPanel != null)
                        {
                            MixForYouPanel.SetItems(_mixedForYouItems);
                        }
                    });
                }
            }
            catch { }
        }

        private async Task OpenMixTabAsync(bool forceRefresh)
        {
            if (MixForYouPanel == null) return;
            if (!InnerTubeClient.HasCookieAuth)
            {
                MixForYouPanel.SetLoading(false);
                MixForYouPanel.SetItems(null);
                return;
            }

            if (_mixedForYouItems.Count > 0)
            {
                MixForYouPanel.SetLoading(false);
                MixForYouPanel.SetItems(_mixedForYouItems);
            }

            bool isStale = (DateTime.UtcNow - _mixLastFetchedAt).TotalMinutes >= 30;
            if (!forceRefresh && _mixedForYouItems.Count > 0 && !isStale)
                return;

            int seq = ++_mixLoadSeq;
            MixForYouPanel.SetLoading(_mixedForYouItems.Count == 0 || forceRefresh);
            try
            {
                var fresh = await InnerTubeClient.BrowseMixedForYouAsync();
                if (seq != _mixLoadSeq || !InnerTubeClient.HasCookieAuth) return;

                if (fresh != null && fresh.Count > 0)
                {
                    _mixedForYouItems = fresh;
                    _mixLastFetchedAt = DateTime.UtcNow;
                    SaveMixesCacheAsync();
                }

                MixForYouPanel.SetLoading(false);
                MixForYouPanel.SetItems(_mixedForYouItems);
            }
            catch
            {
                if (seq == _mixLoadSeq)
                {
                    MixForYouPanel.SetLoading(false);
                    MixForYouPanel.SetItems(_mixedForYouItems);
                }
            }
        }

        private void MixForYou_ItemClick(object sender, InnerTubeClient.MixPlaylistItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.PlaylistId)) return;
            OpenYouTubePlaylist(item.PlaylistId, item.Title, item.ThumbnailUrl);
        }

        private async void MixForYou_RefreshClick(object sender, RoutedEventArgs e)
        {
            await OpenMixTabAsync(forceRefresh: true);
        }

        // ------------------------------------------
        // SYNC USER PLAYLISTS  Fetch from YouTube
        // ------------------------------------------
        private async Task SyncPlaylistsAsync(string accessToken)
        {
            try
            {
                if (!InnerTubeClient.HasCookieAuth) return;

                var extra = new JObject { ["browseId"] = "FEmusic_liked_playlists" };
                var json = await InnerTubeClient.CookieInnerTubePostAsync("browse", extra, "WEB_REMIX", "1.20260304.03.00");

                if (json["_error"] != null)
                {
                    System.Diagnostics.Debug.WriteLine("[PlaylistSync] FEmusic_liked_playlists error: " + json["_error"]);
                    return;
                }

                // Rebuilt from the server list: renames, new covers, new counts and playlists deleted on YouTube
                // all show up (only unseen ids used to be appended, so none of those ever changed)
                var fresh = new List<YouTubePlaylistInfo>();
                var items = json.SelectTokens("$..musicTwoRowItemRenderer").ToList();

                foreach (var renderer in items)
                {
                    try
                    {
                        string playlistId = renderer.SelectToken("navigationEndpoint.browseEndpoint.browseId")?.ToString();
                        if (string.IsNullOrEmpty(playlistId)) continue;
                        
                        if (playlistId.StartsWith("VL")) playlistId = playlistId.Substring(2);
                        if (!playlistId.StartsWith("PL") && !playlistId.StartsWith("UC") && !playlistId.StartsWith("RD") && !playlistId.StartsWith("LM")) continue;

                        if (fresh.Any(p => p.PlaylistId == playlistId)) continue;

                        string title = renderer.SelectToken("title.runs[0].text")?.ToString() 
                                    ?? renderer.SelectToken("title.simpleText")?.ToString();
                        if (string.IsNullOrEmpty(title)) continue;

                        string thumbUrl = "";
                        var thumbArr = renderer.SelectToken("thumbnailRenderer.musicThumbnailRenderer.thumbnail.thumbnails");
                        if (thumbArr != null && thumbArr.Count() > 0)
                        {
                            thumbUrl = thumbArr.Last()["url"]?.ToString() ?? "";
                        }

                        // The count is the LAST number of the whole subtitle ("Yasuko • 1,234 songs"): runs[0] alone is
                        // the author, whose name may itself contain digits
                        int trackCount = 0;
                        var subtitleRuns = renderer.SelectToken("subtitle.runs") as JArray;
                        string subtitle = subtitleRuns != null
                            ? string.Concat(subtitleRuns.Select(r => r["text"]?.ToString() ?? ""))
                            : renderer.SelectToken("subtitle.simpleText")?.ToString() ?? "";
                        var numbers = System.Text.RegularExpressions.Regex.Matches(subtitle, @"\d[\d.,]*");
                        if (numbers.Count > 0)
                        {
                            string digits = new string(numbers[numbers.Count - 1].Value.Where(char.IsDigit).ToArray());
                            int.TryParse(digits, out trackCount);
                        }

                        fresh.Add(new YouTubePlaylistInfo
                        {
                            PlaylistId = playlistId,
                            Title = title,
                            TrackCount = trackCount,
                            ThumbnailUrl = GetSquareThumbnail(thumbUrl)
                        });
                    }
                    catch { continue; }
                }

                // An answer with no playlists at all is more likely a changed response format than an empty library:
                // keep what is there rather than wiping it
                if (fresh.Count > 0)
                {
                    _youtubeUserPlaylists.Clear();
                    foreach (var pl in fresh) _youtubeUserPlaylists.Add(pl);
                    SaveYouTubePlaylistsCacheAsync();
                }
                System.Diagnostics.Debug.WriteLine("[PlaylistSync] Total playlists: " + _youtubeUserPlaylists.Count);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[PlaylistSync] Exception: " + ex.Message);
            }
        }

        // ------------------------------------------
        // GET ACCESS TOKEN  Auto-refresh if expired
        // ------------------------------------------
        private async Task<string> GetAccessTokenAsync()
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (!settings.ContainsKey("GoogleAccessToken")) return null;

            // Check expiry
            if (settings.ContainsKey("GoogleTokenExpiry"))
            {
                double expiry = 0;
                try { expiry = Convert.ToDouble(settings["GoogleTokenExpiry"]); } catch { }
                if (expiry > 0)
                {
                    double now = DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                    if (now >= expiry)
                    {
                        // Token expired – refresh
                        string newToken = await RefreshGoogleTokenAsync();
                        return newToken;
                    }
                }
            }
            return settings["GoogleAccessToken"].ToString();
        }

        private async Task<string> RefreshGoogleTokenAsync()
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            if (!settings.ContainsKey("GoogleRefreshToken")) return null;

            try
            {
                using (var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("client_id", _builtInClientId),
                    new KeyValuePair<string, string>("client_secret", _builtInClientSecret),
                    new KeyValuePair<string, string>("refresh_token", settings["GoogleRefreshToken"].ToString()),
                    new KeyValuePair<string, string>("grant_type", "refresh_token")
                }))
                using (var response = await _apiClient.PostAsync("https://oauth2.googleapis.com/token", content))
                {
                    if (response.IsSuccessStatusCode)
                    {
                        string resultJson = await response.Content.ReadAsStringAsync();
                        var json = JObject.Parse(resultJson);
                        string newToken = json["access_token"]?.ToString();
                        long expiresIn = json["expires_in"]?.Value<long>() ?? 3600;
                        settings["GoogleAccessToken"] = newToken;
                        settings["GoogleTokenExpiry"] = DateTimeOffset.UtcNow.AddSeconds(expiresIn - 60).UtcDateTime.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                        return newToken;
                    }
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------
        // USER PLAYLISTS � Local only (no YouTube sync)
        // ------------------------------------------
        private ObservableCollection<YouTubePlaylistInfo> _youtubeUserPlaylists = new ObservableCollection<YouTubePlaylistInfo>();


        private async void SaveYouTubePlaylistsCacheAsync()
        {
            try
            {
                var arr = new JArray();
                foreach (var pl in _youtubeUserPlaylists)
                {
                    arr.Add(new JObject
                    {
                        ["PlaylistId"] = pl.PlaylistId,
                        ["Title"] = pl.Title,
                        ["TrackCount"] = pl.TrackCount,
                        ["ThumbnailUrl"] = pl.ThumbnailUrl ?? ""
                    });
                }
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("yt_playlists_cache.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, arr.ToString());
            }
            catch { }
        }

        private async Task LoadYouTubePlaylistsCacheAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_playlists_cache.json");
                string json = await FileIO.ReadTextAsync(file);
                var arr = JArray.Parse(json);
                _youtubeUserPlaylists.Clear();
                foreach (var item in arr)
                {
                    _youtubeUserPlaylists.Add(new YouTubePlaylistInfo
                    {
                        PlaylistId = item["PlaylistId"]?.ToString() ?? "",
                        Title = item["Title"]?.ToString() ?? "",
                        TrackCount = item["TrackCount"]?.Value<int>() ?? 0,
                        ThumbnailUrl = item["ThumbnailUrl"]?.ToString() ?? ""
                    });
                }
            }
            catch { }
        }
        // ------------------------------------------
        // LOCAL PLAYLIST TRACK STORAGE
        // ------------------------------------------
        private string GetLocalPlaylistFileName(string playlistId)
        {
            return "pl_tracks_" + playlistId.Replace("LOCAL_", "") + ".json";
        }

        private async Task AddTrackToLocalPlaylistAsync(string playlistId, YouTubeTrack track)
        {
            try
            {
                var tracks = await LoadLocalPlaylistTracksAsync(playlistId);
                if (tracks.Any(t => t.VideoId == track.VideoId)) return;
                tracks.Add(track);
                await SaveLocalPlaylistTracksAsync(playlistId, tracks);
            }
            catch { }
        }

        private async Task<List<YouTubeTrack>> LoadLocalPlaylistTracksAsync(string playlistId)
        {
            var result = new List<YouTubeTrack>();
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync(GetLocalPlaylistFileName(playlistId));
                string json = await FileIO.ReadTextAsync(file);
                var arr = JArray.Parse(json);
                foreach (var item in arr)
                {
                    result.Add(new YouTubeTrack
                    {
                        VideoId = item["VideoId"]?.ToString() ?? "",
                        Title = item["Title"]?.ToString() ?? "",
                        ChannelName = item["ChannelName"]?.ToString() ?? "",
                        ThumbnailUrl = item["ThumbnailUrl"]?.ToString() ?? ""
                    });
                }
            }
            catch { }
            return result;
        }

        private async Task SaveLocalPlaylistTracksAsync(string playlistId, List<YouTubeTrack> tracks)
        {
            try
            {
                var arr = new JArray();
                foreach (var t in tracks)
                {
                    arr.Add(new JObject
                    {
                        ["VideoId"] = t.VideoId,
                        ["Title"] = t.Title,
                        ["ChannelName"] = t.ChannelName,
                        ["ThumbnailUrl"] = t.ThumbnailUrl ?? ""
                    });
                }
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(
                    GetLocalPlaylistFileName(playlistId), CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, arr.ToString());
            }
            catch { }
        }

        // ------------------------------------------
        // SYNC SUBSCRIPTIONS
        // ------------------------------------------
        private ObservableCollection<YouTubeSubscription> _youtubeSubscriptions = new ObservableCollection<YouTubeSubscription>();

        private async Task SyncSubscriptionsAsync(string accessToken)
        {
            try
            {
                // Fetch first and replace the list only on success: clearing up front (and deleting the cache) emptied
                // the Library's artists whenever the request failed, e.g. when starting offline
                var fresh = new List<YouTubeSubscription>();

                // Fetch YouTube Music library artists directly
                var json = await InnerTubeClient.AuthInnerTubePostAsync("browse", new JObject { ["browseId"] = "FEmusic_library_corpus_artists" }, accessToken, "WEB_REMIX", "1.20260304.03.00");
                if (json == null || json["_error"] != null || json["error"] != null) return;

                var renderers = json.SelectTokens("$..musicTwoRowItemRenderer").ToList();
                if (renderers.Count == 0)
                {
                    renderers = json.SelectTokens("$..musicListItemRenderer").ToList();
                }
                if (renderers.Count == 0)
                {
                    renderers = json.SelectTokens("$..musicResponsiveListItemRenderer").ToList();
                }

                foreach (var renderer in renderers)
                {
                    string title = renderer.SelectToken("title.runs[0].text")?.ToString() 
                        ?? renderer.SelectToken("flexColumns[0].musicResponsiveListItemFlexColumnRenderer.text.runs[0].text")?.ToString() 
                        ?? "";
                    if (string.IsNullOrEmpty(title)) continue;

                    string browseId = renderer.SelectToken("navigationEndpoint.browseEndpoint.browseId")?.ToString() 
                        ?? renderer.SelectToken("flexColumns[0].musicResponsiveListItemFlexColumnRenderer.text.runs[0].navigationEndpoint.browseEndpoint.browseId")?.ToString();
                    if (string.IsNullOrEmpty(browseId)) continue;

                    string avatarUrl = renderer.SelectToken("thumbnailRenderer.musicThumbnailRenderer.thumbnail.thumbnails[0].url")?.ToString() 
                        ?? renderer.SelectToken("thumbnail.musicThumbnailRenderer.thumbnail.thumbnails[0].url")?.ToString() 
                        ?? "";
                        
                    if (avatarUrl.StartsWith("//")) avatarUrl = "https:" + avatarUrl;

                    var sub = new YouTubeSubscription
                    {
                        ChannelId = browseId,
                        Title = title,
                        ThumbnailUrl = avatarUrl
                    };
                    fresh.Add(sub);
                }

                _youtubeSubscriptions.Clear();
                foreach (var sub in fresh) _youtubeSubscriptions.Add(sub);
                // Cache subscriptions locally
                SaveYouTubeSubscriptionsCacheAsync();
            }
            catch { }
        }

        private async void SaveYouTubeSubscriptionsCacheAsync()
        {
            try
            {
                var arr = new JArray();
                foreach (var sub in _youtubeSubscriptions)
                {
                    arr.Add(new JObject
                    {
                        ["ChannelId"] = sub.ChannelId,
                        ["Title"] = sub.Title,
                        ["ThumbnailUrl"] = sub.ThumbnailUrl ?? ""
                    });
                }
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync("yt_subs_cache.json", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(file, arr.ToString());
            }
            catch { }
        }

        private async Task LoadYouTubeSubscriptionsCacheAsync()
        {
            try
            {
                var file = await ApplicationData.Current.LocalFolder.GetFileAsync("yt_subs_cache.json");
                string json = await FileIO.ReadTextAsync(file);
                var arr = JArray.Parse(json);
                _youtubeSubscriptions.Clear();
                foreach (var item in arr)
                {
                    _youtubeSubscriptions.Add(new YouTubeSubscription
                    {
                        ChannelId = item["ChannelId"]?.ToString() ?? "",
                        Title = item["Title"]?.ToString() ?? "",
                        ThumbnailUrl = item["ThumbnailUrl"]?.ToString() ?? ""
                    });
                }
            }
            catch { }
        }

        // ------------------------------------------
        // LIKE / DISLIKE VIDEO
        // ------------------------------------------
        private async Task<bool> RateVideoAsync(string videoId, string rating)
        {
            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth) return false;

            try
            {
                string endpoint = rating == "like" ? "like/like" : (rating == "dislike" ? "like/dislike" : "like/removelike");
                var json = await InnerTubeClient.AuthInnerTubePostAsync(endpoint, new JObject { ["target"] = new JObject { ["videoId"] = videoId } }, token);
                return json != null && json["_error"] == null && json["error"] == null;
            }
            catch { return false; }
        }

        // ------------------------------------------
        // WATCH LATER
        // ------------------------------------------
        private async Task<bool> AddToWatchLaterAsync(string videoId)
        {
            return (await AddToYouTubePlaylistAsync("WL", videoId)) != null;
        }

        private async Task<string> AddToYouTubePlaylistAsync(string playlistId, string videoId)
        {
            if (playlistId.StartsWith("LOCAL_")) return "SUCCESS";

            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth) return null;

            try
            {
                return await InnerTubeClient.AddToYouTubePlaylistAsync(playlistId, videoId, token);
            }
            catch { return null; }
        }

        private async Task<string> CreateYouTubePlaylistAsync(string title)
        {
            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth)
            {
                // Fallback to local if not logged in
                return "LOCAL_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            }

            try
            {
                string plId = await InnerTubeClient.CreateYouTubePlaylistAsync(title, token);
                if (string.IsNullOrEmpty(plId))
                    return "LOCAL_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                return plId;
            }
            catch { return "LOCAL_" + Guid.NewGuid().ToString("N").Substring(0, 12); }
        }

        private async Task<bool> DeleteYouTubePlaylistAsync(string playlistId)
        {
            if (playlistId.StartsWith("LOCAL_")) return true;

            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth) return false;

            try
            {
                return await InnerTubeClient.DeleteYouTubePlaylistAsync(playlistId, token);
            }
            catch { return false; }
        }

        private async Task<bool> RemoveFromYouTubePlaylistAsync(string playlistId, string videoId, string setVideoId = "")
        {
            if (playlistId.StartsWith("LOCAL_")) return true;

            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth) return false;

            try
            {
                return await InnerTubeClient.RemoveFromYouTubePlaylistAsync(playlistId, videoId, setVideoId, token);
            }
            catch { return false; }
        }

        private async Task<bool> MoveItemYouTubePlaylistAsync(string playlistId, string setVideoId, string movedSetVideoIdSuccessor)
        {
            if (string.IsNullOrEmpty(playlistId) || playlistId.StartsWith("LOCAL_")) return true;

            string token = await GetAccessTokenAsync();
            if (string.IsNullOrEmpty(token) && !InnerTubeClient.HasCookieAuth) return false;

            try
            {
                return await InnerTubeClient.MoveItemYouTubePlaylistAsync(playlistId, setVideoId, movedSetVideoIdSuccessor, token);
            }
            catch { return false; }
        }

        private async Task RefreshGoogleTokenAndSyncAsync()
        {
            string token = await RefreshGoogleTokenAsync();
            if (!string.IsNullOrEmpty(token))
                await SyncAllAsync(token);
        }

        private async void SyncNow_Click(object sender, RoutedEventArgs e)
        {
            SettingsPanel.SyncNowBtn.IsEnabled = false;
            try
            {
                string accessToken = await GetAccessTokenAsync();
                if (!string.IsNullOrEmpty(accessToken) || InnerTubeClient.HasCookieAuth)
                {
                    SettingsPanel.LoginStatusText.Text = "Syncing...";
                    SettingsPanel.LoginStatusText.Foreground = _authOrangeBrush;
                    await SyncAllAsync(accessToken);
                }
                else
                {
                    SettingsPanel.LoginStatusText.Text = "Not logged in";
                    SettingsPanel.LoginStatusText.Foreground = _authRedBrush;
                }
            }
            catch (Exception ex)
            {
                SettingsPanel.LoginStatusText.Text = "Sync error: " + ex.Message;
                SettingsPanel.LoginStatusText.Foreground = _authRedBrush;
            }
            finally
            {
                SettingsPanel.SyncNowBtn.IsEnabled = true;
            }
        }

        // ------------------------------------------
        // YOUTUBE PROFILE AVATAR
        // ------------------------------------------
        private void LoadHomeAvatar()
        {
            try
            {
                var settings = ApplicationData.Current.LocalSettings.Values;
                string avatarUrl = SafeGetString(settings, "GoogleAvatarUrl", "");
                string userName = SafeGetString(settings, "GoogleUserName", "");

                if (!string.IsNullOrEmpty(avatarUrl))
                {
                    var bmp = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                    bmp.DecodePixelWidth = 64; // 32dp � 2 for sharp rendering
                    bmp.UriSource = new Uri(avatarUrl, UriKind.Absolute);

                    // Home avatar
                    HomeAvatarBrush.ImageSource = bmp;
                    HomeAvatarImage.Visibility = Visibility.Visible;
                    HomeAvatarFallback.Visibility = Visibility.Collapsed;

                    // Library avatar
                    var bmp2 = new Windows.UI.Xaml.Media.Imaging.BitmapImage();
                    bmp2.DecodePixelWidth = 64;
                    bmp2.UriSource = new Uri(avatarUrl, UriKind.Absolute);
                    LibraryPanel.LibAvatarBrush.ImageSource = bmp2;
                    LibraryPanel.LibAvatarImage.Visibility = Visibility.Visible;
                    LibraryPanel.LibAvatarFallback.Visibility = Visibility.Collapsed;
                }

                // Show user's first initial instead of "Y"
                if (!string.IsNullOrEmpty(userName))
                {
                    string initial = userName.Substring(0, 1).ToUpper();
                    HomeAvatarLetter.Text = initial;
                    LibraryPanel.LibAvatarLetter.Text = initial;
                }
            }
            catch { }
        }

        private async Task FetchAndCacheAvatarAsync(string accessToken)
        {
            if (string.IsNullOrEmpty(accessToken)) return;
            try
            {
                // Method 0: Google userinfo (works if openid+profile scope is available)
                using (var userinfoReq = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v3/userinfo"))
                {
                    userinfoReq.Headers.Add("Authorization", "Bearer " + accessToken);
                    using (var userinfoResp = await _apiClient.SendAsync(userinfoReq))
                    {
                        if (userinfoResp.IsSuccessStatusCode)
                        {
                            string uiJson = await userinfoResp.Content.ReadAsStringAsync();
                            var uiData = JObject.Parse(uiJson);
                            string name = uiData["name"]?.ToString() ?? "";
                            string pic = uiData["picture"]?.ToString() ?? "";
                            // Request higher res
                            if (!string.IsNullOrEmpty(pic) && pic.Contains("=s96-c"))
                                pic = pic.Replace("=s96-c", "=s128-c");
                            if (SaveAvatarData(name, pic)) return;
                        }
                    }
                }

                // Method 1: YouTube Data API channels?mine=true
                using (var request = new HttpRequestMessage(HttpMethod.Get,
                    "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true&fields=items(snippet(title,thumbnails))"))
                {
                    request.Headers.Add("Authorization", "Bearer " + accessToken);
                    using (var response = await _apiClient.SendAsync(request))
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            string resultJson = await response.Content.ReadAsStringAsync();
                            var json = JObject.Parse(resultJson);
                            var items = json["items"] as JArray;
                            if (items != null && items.Count > 0)
                            {
                                var snippet = items[0]["snippet"];
                                string name = snippet?["title"]?.ToString() ?? "";
                                string avatarUrl = snippet?.SelectToken("thumbnails.high.url")?.ToString()
                                    ?? snippet?.SelectToken("thumbnails.medium.url")?.ToString()
                                    ?? snippet?.SelectToken("thumbnails.default.url")?.ToString() ?? "";

                                if (SaveAvatarData(name, avatarUrl)) return;
                            }
                        }
                    }
                }

                // Method 2: InnerTube account_menu with WEB client
                var body = new JObject
                {
                    ["context"] = new JObject
                    {
                        ["client"] = new JObject
                        {
                            ["clientName"] = "WEB",
                            ["clientVersion"] = "2.20241016.00.00",
                            ["hl"] = InnerTubeClient.CurrentLanguage,
                            ["gl"] = InnerTubeClient.CurrentRegion
                        }
                    }
                };

                string menuUrl = "https://www.youtube.com/youtubei/v1/account/account_menu?prettyPrint=false";
                using (var menuReq = new HttpRequestMessage(HttpMethod.Post, menuUrl))
                {
                    menuReq.Content = new StringContent(body.ToString(), System.Text.Encoding.UTF8, "application/json");
                    menuReq.Headers.Add("Authorization", "Bearer " + accessToken);

                    using (var menuResp = await _apiClient.SendAsync(menuReq))
                    {
                        if (menuResp.IsSuccessStatusCode)
                        {
                            string menuJson = await menuResp.Content.ReadAsStringAsync();
                            var menuData = JObject.Parse(menuJson);

                            string name = menuData.SelectToken("$..accountName..text")?.ToString() ?? "";

                            // Iterate thumbnails to get largest
                            string avatarUrl = "";
                            var thumbs = menuData.SelectTokens("$..accountPhoto..thumbnails[*]");
                            foreach (var t in thumbs)
                            {
                                string u = t["url"]?.ToString();
                                if (!string.IsNullOrEmpty(u)) avatarUrl = u;
                            }

                            // Also try header renderer
                            if (string.IsNullOrEmpty(avatarUrl))
                            {
                                thumbs = menuData.SelectTokens("$..thumbnail..thumbnails[*]");
                                foreach (var t in thumbs)
                                {
                                    string u = t["url"]?.ToString();
                                    if (!string.IsNullOrEmpty(u)) avatarUrl = u;
                                }
                            }

                            SaveAvatarData(name, avatarUrl);
                        }
                    }
                }
            }
            catch { }
        }

        private bool SaveAvatarData(string name, string avatarUrl)
        {
            if (string.IsNullOrEmpty(avatarUrl)) return false;

            // Ensure https
            if (avatarUrl.StartsWith("//"))
                avatarUrl = "https:" + avatarUrl;

            var settings = ApplicationData.Current.LocalSettings.Values;
            settings["GoogleAvatarUrl"] = avatarUrl;
            if (!string.IsNullOrEmpty(name))
                settings["GoogleUserName"] = name;

            LoadHomeAvatar();
            return true;
        }

    }

    // ------------------------------------------
    // MODEL CLASSES
    // ------------------------------------------
    public class YouTubePlaylistInfo
    {
        public string PlaylistId { get; set; }
        public string Title { get; set; }
        public int TrackCount { get; set; }
        public string ThumbnailUrl { get; set; }
    }

    public class YouTubeSubscription
    {
        public string ChannelId { get; set; }
        public string Title { get; set; }
        public string ThumbnailUrl { get; set; }
    }
}


