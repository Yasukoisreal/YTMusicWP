using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using YTMusicWP.Services;

namespace YTMusicWP.Controls
{
    public static class CommentRichTextHelper
    {
        private static readonly SolidColorBrush LinkBrush = new SolidColorBrush(Color.FromArgb(255, 0x00, 0xB0, 0xFF));

        public static readonly DependencyProperty CommentTextProperty =
            DependencyProperty.RegisterAttached(
                "CommentText",
                typeof(string),
                typeof(CommentRichTextHelper),
                new PropertyMetadata(null, OnCommentTextChanged));

        public static string GetCommentText(DependencyObject obj)
        {
            return (string)obj.GetValue(CommentTextProperty);
        }

        public static void SetCommentText(DependencyObject obj, string value)
        {
            obj.SetValue(CommentTextProperty, value);
        }

        private static void OnCommentTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var rtb = d as RichTextBlock;
            if (rtb == null) return;

            rtb.Blocks.Clear();
            string text = e.NewValue as string;
            if (string.IsNullOrEmpty(text)) return;

            var spans = CommentTextTokenizer.Tokenize(text);
            var paragraph = new Paragraph();
            for (int i = 0; i < spans.Count; i++)
            {
                var span = spans[i];
                if (span.Kind == CommentSpanKind.Text)
                {
                    paragraph.Inlines.Add(new Run { Text = span.Text });
                }
                else
                {
                    var hyperlink = new Hyperlink { Foreground = LinkBrush };
                    hyperlink.Inlines.Add(new Run { Text = span.Text });
                    var captured = span;
                    hyperlink.Click += (sender, args) =>
                    {
                        var sheet = FindParentSheet(rtb);
                        if (sheet != null)
                        {
                            sheet.HandleTextSpanClick(captured);
                        }
                    };
                    paragraph.Inlines.Add(hyperlink);
                }
            }
            rtb.Blocks.Add(paragraph);
        }

        private static CommentsSheet FindParentSheet(DependencyObject start)
        {
            var cur = start;
            while (cur != null)
            {
                var sheet = cur as CommentsSheet;
                if (sheet != null) return sheet;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }
    }

    public sealed partial class CommentsSheet : UserControl
    {
        private readonly ObservableCollection<YouTubeComment> _comments = new ObservableCollection<YouTubeComment>();
        private readonly HashSet<string> _seenCommentIds = new HashSet<string>(StringComparer.Ordinal);

        private string _videoId;
        private string _trackTitle;
        private int _generation;
        private CancellationTokenSource _loadCts;

        private string _nextToken;
        private string _nextLabel;
        private string _createCommentParams;
        private string _headerPlaceholder;
        private bool _isLoadingMore;
        private bool _isSubmitting;
        private YouTubeComment _replyTarget;

        private ScrollViewer _scrollViewer;

        public event EventHandler<double> SeekRequested;
        public event EventHandler SignInRequested;
        public event EventHandler<string> ToastRequested;

        public CommentsSheet()
        {
            this.InitializeComponent();
            CommentsListView.ItemsSource = _comments;
            MotionHelper.EnableSheetDrag(this, Sheet, Close);
        }

        public bool IsOpen
        {
            get { return Visibility == Visibility.Visible; }
        }

        public string CurrentVideoId
        {
            get { return _videoId; }
        }

        public void OpenForTrack(YouTubeTrack track)
        {
            if (track == null) return;
            MotionHelper.ShowSheet(this, Sheet);
            UpdateAuthBarVisibility();

            if (_videoId == track.VideoId && (_comments.Count > 0 || TurnedOffState.Visibility == Visibility.Visible))
            {
                // Already loaded for this track; just refresh track title & auth state.
                _trackTitle = track.Title ?? "";
                CommentsTrackTitle.Text = _trackTitle;
                return;
            }

            var ignored = LoadCommentsForTrackAsync(track);
        }

        public void NotifyTrackChanged(YouTubeTrack track)
        {
            if (track == null) return;
            if (!IsOpen)
            {
                if (_videoId != track.VideoId)
                {
                    _videoId = null;
                    _nextToken = null;
                    _comments.Clear();
                    _seenCommentIds.Clear();
                }
                return;
            }

            if (_videoId != track.VideoId)
            {
                var ignored = LoadCommentsForTrackAsync(track);
            }
        }

        public void RefreshAfterAuthChange()
        {
            UpdateAuthBarVisibility();
            if (IsOpen && !string.IsNullOrEmpty(_videoId) && !_videoId.StartsWith("LOCAL:", StringComparison.Ordinal))
            {
                var ignored = LoadCommentsInternalAsync(_videoId, _trackTitle);
            }
        }

        public void Close()
        {
            CancelPendingLoad();
            CancelReply_Click(null, null);
            MotionHelper.HideSheet(this, Sheet);
        }

        internal async void HandleTextSpanClick(CommentTextSpan span)
        {
            if (span == null || string.IsNullOrEmpty(span.Text)) return;

            if (span.Kind == CommentSpanKind.Timestamp)
            {
                double seconds;
                if (TrackDurationParser.TryParseDuration(span.Text, out seconds))
                {
                    if (SeekRequested != null) SeekRequested(this, seconds);
                }
            }
            else if (span.Kind == CommentSpanKind.Url)
            {
                try
                {
                    Uri uri;
                    if (Uri.TryCreate(span.Text, UriKind.Absolute, out uri)
                        && (uri.Scheme == "http" || uri.Scheme == "https"))
                    {
                        await Launcher.LaunchUriAsync(uri);
                    }
                }
                catch { }
            }
        }

        private Task LoadCommentsForTrackAsync(YouTubeTrack track)
        {
            return LoadCommentsInternalAsync(track.VideoId, track.Title ?? "");
        }

        private async Task LoadCommentsInternalAsync(string videoId, string title)
        {
            CancelPendingLoad();
            int myGen = ++_generation;
            _videoId = videoId;
            _trackTitle = title ?? "";
            CommentsTrackTitle.Text = _trackTitle;

            _comments.Clear();
            _seenCommentIds.Clear();
            _nextToken = null;
            _nextLabel = null;
            _createCommentParams = null;
            _headerPlaceholder = null;
            CancelReply_Click(null, null);

            CommentsCountBadge.Visibility = Visibility.Collapsed;
            CommentsCountText.Text = "";
            UpdateLoadMoreFooter(false, false);

            if (string.IsNullOrEmpty(videoId) || videoId.StartsWith("LOCAL:", StringComparison.Ordinal))
            {
                TurnedOffText.Text = Loc.T("Comments_UnavailableLocal", "Comments are unavailable for local files.");
                SetViewState(CommentsLoadStatus.TurnedOff, isEmpty: false);
                UpdateAuthBarVisibility();
                return;
            }

            SetViewState(CommentsLoadStatus.Loading, isEmpty: false);
            UpdateAuthBarVisibility();

            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            YouTubeCommentsPage page;
            try
            {
                page = await InnerTubeClient.GetCommentsAsync(videoId, ct);
            }
            catch
            {
                page = new YouTubeCommentsPage { Status = CommentsLoadStatus.Error };
            }

            if (myGen != _generation || ct.IsCancellationRequested) return;

            if (page.Status == CommentsLoadStatus.TurnedOff)
            {
                TurnedOffText.Text = Loc.T("Comments_TurnedOff", "Comments are turned off for this song.");
                SetViewState(CommentsLoadStatus.TurnedOff, isEmpty: false);
                UpdateAuthBarVisibility();
                return;
            }

            if (page.Status == CommentsLoadStatus.Error)
            {
                SetViewState(CommentsLoadStatus.Error, isEmpty: false);
                UpdateAuthBarVisibility();
                return;
            }

            if (page.Header != null)
            {
                string count = !string.IsNullOrEmpty(page.Header.CountShort)
                    ? page.Header.CountShort
                    : page.Header.CountText;
                if (!string.IsNullOrEmpty(count))
                {
                    CommentsCountText.Text = count;
                    CommentsCountBadge.Visibility = Visibility.Visible;
                }
                _createCommentParams = page.Header.CreateParams;
                _headerPlaceholder = page.Header.Placeholder;
                ApplyHeaderAvatar(page.Header.UserAvatarUrl);
                if (!string.IsNullOrEmpty(_headerPlaceholder) && _replyTarget == null)
                {
                    CommentInputBox.PlaceholderText = _headerPlaceholder;
                }
            }

            AppendUniqueComments(page.Comments);
            _nextToken = page.NextToken;
            _nextLabel = page.NextLabel;

            if (_scrollViewer != null)
            {
                _scrollViewer.ChangeView(null, 0, null, true);
            }

            bool isEmpty = _comments.Count == 0 && string.IsNullOrEmpty(_nextToken);
            SetViewState(CommentsLoadStatus.Loaded, isEmpty);
            UpdateLoadMoreFooter(false, !string.IsNullOrEmpty(_nextToken));
            UpdateAuthBarVisibility();
        }

        private async Task LoadMoreCommentsAsync()
        {
            if (_isLoadingMore || string.IsNullOrEmpty(_nextToken)) return;

            _isLoadingMore = true;
            int myGen = _generation;
            UpdateLoadMoreFooter(true, true);

            try
            {
                var ct = _loadCts != null ? _loadCts.Token : CancellationToken.None;
                var page = await InnerTubeClient.GetCommentsPageAsync(_nextToken, ct);
                if (myGen != _generation || ct.IsCancellationRequested) return;

                if (page != null && page.Status == CommentsLoadStatus.Loaded)
                {
                    AppendUniqueComments(page.Comments);
                    _nextToken = page.NextToken;
                    _nextLabel = page.NextLabel;
                }
                else
                {
                    _nextToken = null;
                }
            }
            catch
            {
                _nextToken = null;
            }
            finally
            {
                if (myGen == _generation)
                {
                    _isLoadingMore = false;
                    UpdateLoadMoreFooter(false, !string.IsNullOrEmpty(_nextToken));
                }
            }
        }

        private async Task LoadRepliesAsync(YouTubeComment comment, string token, int myGen)
        {
            if (comment == null || string.IsNullOrEmpty(token) || comment.RepliesLoading) return;

            comment.RepliesLoading = true;
            comment.NotifyPropertyChanged("HasMoreReplies");

            try
            {
                var ct = _loadCts != null ? _loadCts.Token : CancellationToken.None;
                var page = await InnerTubeClient.GetCommentsPageAsync(token, ct);
                if (myGen != _generation || ct.IsCancellationRequested) return;

                if (page != null && page.Status == CommentsLoadStatus.Loaded)
                {
                    for (int i = 0; i < page.Comments.Count; i++)
                    {
                        var r = page.Comments[i];
                        if (r == null) continue;
                        bool exists = false;
                        if (!string.IsNullOrEmpty(r.Id))
                        {
                            for (int j = 0; j < comment.Replies.Count; j++)
                            {
                                if (comment.Replies[j].Id == r.Id) { exists = true; break; }
                            }
                        }
                        if (!exists) comment.Replies.Add(r);
                    }
                    comment.RepliesNextToken = page.NextToken;
                    comment.RepliesNextLabel = page.NextLabel;
                }
                else
                {
                    comment.RepliesNextToken = null;
                    comment.RepliesNextLabel = null;
                }
            }
            catch
            {
                comment.RepliesNextToken = null;
                comment.RepliesNextLabel = null;
            }
            finally
            {
                if (myGen == _generation)
                {
                    comment.RepliesLoading = false;
                    comment.NotifyPropertyChanged("HasMoreReplies");
                }
            }
        }

        private void AppendUniqueComments(List<YouTubeComment> incoming)
        {
            if (incoming == null) return;
            for (int i = 0; i < incoming.Count; i++)
            {
                var item = incoming[i];
                if (item == null) continue;
                if (!string.IsNullOrEmpty(item.Id) && !_seenCommentIds.Add(item.Id))
                {
                    continue;
                }
                _comments.Add(item);
            }
        }

        private void SetViewState(CommentsLoadStatus status, bool isEmpty)
        {
            LoadingState.Visibility = status == CommentsLoadStatus.Loading ? Visibility.Visible : Visibility.Collapsed;
            TurnedOffState.Visibility = status == CommentsLoadStatus.TurnedOff ? Visibility.Visible : Visibility.Collapsed;
            ErrorState.Visibility = status == CommentsLoadStatus.Error ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Visibility = (status == CommentsLoadStatus.Loaded && isEmpty) ? Visibility.Visible : Visibility.Collapsed;
            CommentsListView.Visibility = (status == CommentsLoadStatus.Loaded && !isEmpty) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateLoadMoreFooter(bool loading, bool hasMore)
        {
            if (!loading && !hasMore)
            {
                CommentsFooterPanel.Visibility = Visibility.Collapsed;
                LoadMoreSpinner.IsActive = false;
                LoadMoreSpinner.Visibility = Visibility.Collapsed;
                LoadMoreBtn.Visibility = Visibility.Collapsed;
                return;
            }

            CommentsFooterPanel.Visibility = Visibility.Visible;
            LoadMoreSpinner.IsActive = loading;
            LoadMoreSpinner.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            LoadMoreBtn.Visibility = (!loading && hasMore) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateAuthBarVisibility()
        {
            bool hasCookie = InnerTubeClient.HasCookieAuth;
            bool canShowCompose = hasCookie && TurnedOffState.Visibility != Visibility.Visible;

            if (hasCookie)
            {
                ComposeBar.Visibility = canShowCompose ? Visibility.Visible : Visibility.Collapsed;
                SignInPromptBar.Visibility = Visibility.Collapsed;

                bool canPost = !string.IsNullOrEmpty(_createCommentParams) || _replyTarget != null;
                CommentInputBox.IsEnabled = canPost && !_isSubmitting;
                SendCommentBtn.IsEnabled = canPost && !_isSubmitting;
                ApplyHeaderAvatar(null);
            }
            else
            {
                ComposeBar.Visibility = Visibility.Collapsed;
                SignInPromptBar.Visibility = TurnedOffState.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private void ApplyHeaderAvatar(string headerAvatarUrl)
        {
            try
            {
                string url = headerAvatarUrl;
                if (string.IsNullOrEmpty(url))
                {
                    var ls = ApplicationData.Current.LocalSettings.Values;
                    if (ls.ContainsKey("GoogleAvatarUrl"))
                    {
                        url = ls["GoogleAvatarUrl"] != null ? ls["GoogleAvatarUrl"].ToString() : null;
                    }
                }
                if (string.IsNullOrEmpty(url)) return;
                if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;

                var bmp = new BitmapImage();
                bmp.DecodePixelWidth = 64;
                bmp.UriSource = new Uri(url, UriKind.Absolute);
                ComposerAvatarBrush.ImageSource = bmp;
                ComposerAvatarEllipse.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void CancelPendingLoad()
        {
            if (_loadCts != null)
            {
                try { _loadCts.Cancel(); } catch { }
                try { _loadCts.Dispose(); } catch { }
                _loadCts = null;
            }
        }

        private void RaiseToast(string message)
        {
            if (ToastRequested != null && !string.IsNullOrEmpty(message))
            {
                ToastRequested(this, message);
            }
        }

        private YouTubeComment BuildLocalFallbackComment(string text)
        {
            var ls = ApplicationData.Current.LocalSettings.Values;
            string userName = ls.ContainsKey("GoogleUserName") && ls["GoogleUserName"] != null
                ? ls["GoogleUserName"].ToString() : Loc.T("Comments_You", "You");
            string avatar = ls.ContainsKey("GoogleAvatarUrl") && ls["GoogleAvatarUrl"] != null
                ? ls["GoogleAvatarUrl"].ToString() : null;

            return new YouTubeComment
            {
                Id = "local_" + Guid.NewGuid().ToString("N"),
                Author = userName,
                AuthorAvatarUrl = avatar,
                Text = text,
                PublishedTime = Loc.T("Comments_JustNow", "Just now")
            };
        }

        // ── Event Handlers ──────────────────────────────────────────────────────────

        private void CommentsListView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_scrollViewer != null) return;
            _scrollViewer = FindChildScrollViewer(CommentsListView);
            if (_scrollViewer != null)
            {
                _scrollViewer.ViewChanged += CommentsScrollViewer_ViewChanged;
            }
        }

        private void CommentsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            var sv = sender as ScrollViewer;
            if (sv == null || _isLoadingMore || string.IsNullOrEmpty(_nextToken)) return;

            if (sv.ScrollableHeight > 0 && sv.VerticalOffset >= sv.ScrollableHeight - 240)
            {
                var ignored = LoadMoreCommentsAsync();
            }
        }

        private static ScrollViewer FindChildScrollViewer(DependencyObject parent)
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                var sv = child as ScrollViewer;
                if (sv != null) return sv;
                var nested = FindChildScrollViewer(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_videoId))
            {
                var ignored = LoadCommentsInternalAsync(_videoId, _trackTitle);
            }
        }

        private void LoadMore_Click(object sender, RoutedEventArgs e)
        {
            var ignored = LoadMoreCommentsAsync();
        }

        private void ToggleExpand_Click(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var comment = fe != null ? fe.Tag as YouTubeComment : null;
            if (comment != null)
            {
                comment.IsExpanded = !comment.IsExpanded;
            }
        }

        private async void LikeComment_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var fe = sender as FrameworkElement;
                var comment = fe != null ? fe.Tag as YouTubeComment : null;
                if (comment == null) return;

                if (!InnerTubeClient.HasCookieAuth)
                {
                    RaiseToast(Loc.T("Comments_SignInRequired", "Sign in via WebView in Settings to react or comment."));
                    return;
                }

                CommentLikeState prevState = comment.LikeState;
                bool wasLiked = comment.IsLiked;
                string action = wasLiked ? comment.UnlikeAction : comment.LikeAction;
                if (string.IsNullOrEmpty(action)) return;

                comment.LikeState = wasLiked ? CommentLikeState.None : CommentLikeState.Liked;
                bool ok = await InnerTubeClient.PerformCommentActionAsync(action);
                if (!ok)
                {
                    comment.LikeState = prevState;
                    RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                }
            }
            catch { }
        }

        private async void DislikeComment_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var fe = sender as FrameworkElement;
                var comment = fe != null ? fe.Tag as YouTubeComment : null;
                if (comment == null) return;

                if (!InnerTubeClient.HasCookieAuth)
                {
                    RaiseToast(Loc.T("Comments_SignInRequired", "Sign in via WebView in Settings to react or comment."));
                    return;
                }

                CommentLikeState prevState = comment.LikeState;
                bool wasDisliked = comment.IsDisliked;
                string action = wasDisliked ? comment.UndislikeAction : comment.DislikeAction;
                if (string.IsNullOrEmpty(action)) return;

                comment.LikeState = wasDisliked ? CommentLikeState.None : CommentLikeState.Disliked;
                bool ok = await InnerTubeClient.PerformCommentActionAsync(action);
                if (!ok)
                {
                    comment.LikeState = prevState;
                    RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                }
            }
            catch { }
        }

        private void StartReply_Click(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var comment = fe != null ? fe.Tag as YouTubeComment : null;
            if (comment == null) return;

            if (!InnerTubeClient.HasCookieAuth)
            {
                RaiseToast(Loc.T("Comments_SignInRequired", "Sign in via WebView in Settings to react or comment."));
                return;
            }

            if (string.IsNullOrEmpty(comment.ReplyParams))
            {
                RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                return;
            }

            _replyTarget = comment;
            ReplyBanner.Visibility = Visibility.Visible;
            ReplyBannerText.Text = Loc.F("Comments_ReplyingTo", "Replying to {0}", comment.Author ?? "");
            CommentInputBox.PlaceholderText = !string.IsNullOrEmpty(comment.ReplyPlaceholder)
                ? comment.ReplyPlaceholder
                : Loc.T("Comments_ReplyPlaceholder", "Add a reply...");
            UpdateAuthBarVisibility();
            CommentInputBox.Focus(FocusState.Programmatic);
        }

        private void CancelReply_Click(object sender, RoutedEventArgs e)
        {
            _replyTarget = null;
            ReplyBanner.Visibility = Visibility.Collapsed;
            CommentInputBox.PlaceholderText = !string.IsNullOrEmpty(_headerPlaceholder)
                ? _headerPlaceholder
                : Loc.T("Comments_AddPlaceholder", "Add a comment...");
            UpdateAuthBarVisibility();
        }

        private void ToggleReplies_Click(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var comment = fe != null ? fe.Tag as YouTubeComment : null;
            if (comment == null) return;

            if (comment.RepliesOpen)
            {
                comment.RepliesOpen = false;
                return;
            }

            comment.RepliesOpen = true;
            if (comment.Replies.Count == 0 && !string.IsNullOrEmpty(comment.RepliesToken))
            {
                var ignored = LoadRepliesAsync(comment, comment.RepliesToken, _generation);
            }
        }

        private void LoadMoreReplies_Click(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var comment = fe != null ? fe.Tag as YouTubeComment : null;
            if (comment == null || string.IsNullOrEmpty(comment.RepliesNextToken)) return;

            var ignored = LoadRepliesAsync(comment, comment.RepliesNextToken, _generation);
        }

        private void CommentInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SendComment_Click(sender, null);
            }
        }

        private async void SendComment_Click(object sender, RoutedEventArgs e)
        {
            if (_isSubmitting) return;
            string text = (CommentInputBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(text)) return;

            if (!InnerTubeClient.HasCookieAuth)
            {
                RaiseToast(Loc.T("Comments_SignInRequired", "Sign in via WebView in Settings to react or comment."));
                return;
            }

            _isSubmitting = true;
            SendIconPath.Visibility = Visibility.Collapsed;
            SendSpinner.IsActive = true;
            SendSpinner.Visibility = Visibility.Visible;
            UpdateAuthBarVisibility();

            int myGen = _generation;
            var replyTarget = _replyTarget;

            try
            {
                if (replyTarget != null)
                {
                    var res = await InnerTubeClient.CreateCommentReplyAsync(replyTarget.ReplyParams, text);
                    if (myGen != _generation) return;

                    if (res.Item1)
                    {
                        var created = res.Item2 ?? BuildLocalFallbackComment(text);
                        bool dup = false;
                        for (int i = 0; i < replyTarget.Replies.Count; i++)
                        {
                            if (replyTarget.Replies[i].Id == created.Id) { dup = true; break; }
                        }
                        if (!dup) replyTarget.Replies.Add(created);
                        replyTarget.RepliesOpen = true;

                        CommentInputBox.Text = "";
                        CancelReply_Click(null, null);
                        RaiseToast(Loc.T("Comments_Posted", "Comment posted"));
                    }
                    else
                    {
                        RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                    }
                }
                else
                {
                    if (string.IsNullOrEmpty(_createCommentParams))
                    {
                        RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                        return;
                    }

                    var res = await InnerTubeClient.CreateCommentAsync(_createCommentParams, text);
                    if (myGen != _generation) return;

                    if (res.Item1)
                    {
                        var created = res.Item2 ?? BuildLocalFallbackComment(text);
                        if (string.IsNullOrEmpty(created.Id) || _seenCommentIds.Add(created.Id))
                        {
                            int insertIdx = (_comments.Count > 0 && _comments[0].IsPinned) ? 1 : 0;
                            _comments.Insert(insertIdx, created);
                        }

                        SetViewState(CommentsLoadStatus.Loaded, isEmpty: false);
                        CommentInputBox.Text = "";
                        RaiseToast(Loc.T("Comments_Posted", "Comment posted"));
                    }
                    else
                    {
                        RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
                    }
                }
            }
            catch
            {
                RaiseToast(Loc.T("Comments_ActionFailed", "Action failed. Try again."));
            }
            finally
            {
                _isSubmitting = false;
                SendSpinner.IsActive = false;
                SendSpinner.Visibility = Visibility.Collapsed;
                SendIconPath.Visibility = Visibility.Visible;
                UpdateAuthBarVisibility();
            }
        }

        private void SignIn_Click(object sender, RoutedEventArgs e)
        {
            if (SignInRequested != null)
            {
                SignInRequested(this, EventArgs.Empty);
            }
        }
    }
}
