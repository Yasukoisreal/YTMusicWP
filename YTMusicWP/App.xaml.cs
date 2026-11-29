using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace YTMusicWP
{
    public sealed partial class App : Application
    {
        private TransitionCollection transitions;

        public App()
        {
            // Before anything is loaded: the language picked in Settings decides which Strings\<language>
            // resources the app reads (AUTO = follow the phone's language)
            Services.Loc.ApplySavedLanguage();
            this.InitializeComponent();
            Services.MemoryHelper.Initialize();
            this.Suspending += this.OnSuspending;
            this.UnhandledException += App_UnhandledException;
        }

        private async void App_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            // Prevent app crash — especially important for OOM on 512MB WP8.1 devices
            e.Handled = true;
            string msg = e.Exception != null ? e.Exception.Message : "Unknown error";
            string stack = e.Exception != null ? e.Exception.StackTrace : "No stack trace";
            string err = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}\r\nStack: {2}\r\n\r\n", DateTime.Now, msg, stack);
            System.Diagnostics.Debug.WriteLine("[CRASH PREVENTED] " + err);
            try
            {
                var folder = Windows.Storage.ApplicationData.Current.LocalFolder;
                Windows.Storage.StorageFile file = null;
                try { file = await folder.GetFileAsync("crash.log"); } catch { }
                if (file != null)
                {
                    var props = await file.GetBasicPropertiesAsync();
                    if (props.Size > 256 * 1024)
                    {
                        file = await folder.CreateFileAsync("crash.log", Windows.Storage.CreationCollisionOption.ReplaceExisting);
                    }
                }
                else
                {
                    file = await folder.CreateFileAsync("crash.log", Windows.Storage.CreationCollisionOption.OpenIfExists);
                }
                await Windows.Storage.FileIO.AppendTextAsync(file, err);
            }
            catch { }
        }

        private Frame EnsureRootFrameAndMainPage(string launchArgs, bool isColdLaunch)
        {
            Frame rootFrame = Window.Current.Content as Frame;

            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.CacheSize = 1;
                Window.Current.Content = rootFrame;
            }

            if (rootFrame.Content == null)
            {
                if (rootFrame.ContentTransitions != null)
                {
                    this.transitions = new TransitionCollection();
                    foreach (var c in rootFrame.ContentTransitions)
                    {
                        this.transitions.Add(c);
                    }
                }

                rootFrame.ContentTransitions = null;
                rootFrame.Navigated += this.RootFrame_FirstNavigated;

                if (!rootFrame.Navigate(typeof(MainPage), launchArgs))
                {
                    throw new Exception("Failed to create initial page");
                }
            }
            else if (isColdLaunch && !string.IsNullOrEmpty(launchArgs))
            {
                var mainPage = rootFrame.Content as MainPage;
                if (mainPage != null)
                {
                    mainPage.HandleTileDeepLink(launchArgs);
                }
            }

            return rootFrame;
        }

        private static void ApplyChromeSetup()
        {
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

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
#if DEBUG
            if (System.Diagnostics.Debugger.IsAttached)
            {
                this.DebugSettings.EnableFrameRateCounter = false;
            }
#endif

            EnsureRootFrameAndMainPage(e.Arguments, isColdLaunch: true);

            Window.Current.Activate();
            ApplyChromeSetup();
        }

        private void RootFrame_FirstNavigated(object sender, NavigationEventArgs e)
        {
            var rootFrame = sender as Frame;
            if (rootFrame != null)
            {
                rootFrame.ContentTransitions = this.transitions ?? new TransitionCollection() { new NavigationThemeTransition() };
                rootFrame.Navigated -= this.RootFrame_FirstNavigated;
            }
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            // TODO: Save application state and stop any background activity if needed
            deferral.Complete();
        }

        protected override void OnActivated(IActivatedEventArgs args)
        {
            base.OnActivated(args);

            var rootFrame = EnsureRootFrameAndMainPage("", isColdLaunch: false);
            var page = rootFrame != null ? rootFrame.Content as MainPage : null;
            if (page != null)
            {
                // FileSavePicker continuation
                if (args.Kind == ActivationKind.PickSaveFileContinuation)
                {
                    var saveArgs = args as FileSavePickerContinuationEventArgs;
                    if (saveArgs != null && saveArgs.File != null)
                    {
                        page.HandleFileSaveContinuation(saveArgs.File);
                    }
                }
                // FileOpenPicker continuation
                else if (args.Kind == ActivationKind.PickFileContinuation)
                {
                    var openArgs = args as FileOpenPickerContinuationEventArgs;
                    if (openArgs != null && openArgs.Files != null && openArgs.Files.Count > 0)
                    {
                        page.HandleFileOpenContinuation(openArgs.Files[0]);
                    }
                }
                // Web sign-in (Last.fm) continuation
                else if (args.Kind == ActivationKind.WebAuthenticationBrokerContinuation)
                {
                    var webArgs = args as Windows.ApplicationModel.Activation.WebAuthenticationBrokerContinuationEventArgs;
                    if (webArgs != null)
                    {
                        page.HandleLastFmSignInContinuation(webArgs.WebAuthenticationResult);
                    }
                }
            }

            Window.Current.Activate();
            ApplyChromeSetup();
        }
    }
}