using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace YTMusicWP
{
    public enum CommentLikeState
    {
        None = 0,
        Liked = 1,
        Disliked = 2
    }

    public enum CommentsLoadStatus
    {
        Loading = 0,
        Loaded = 1,
        TurnedOff = 2,
        Error = 3
    }

    public class YouTubeComment : INotifyPropertyChanged
    {
        public string Id { get; set; }
        public string Author { get; set; }
        public string AuthorAvatarUrl { get; set; }
        public string AuthorChannelId { get; set; }
        public bool IsVerified { get; set; }
        public bool IsCreator { get; set; }
        public string Text { get; set; }
        public string PublishedTime { get; set; }
        public string LikeCount { get; set; }
        public string LikeCountLiked { get; set; }
        public bool IsHearted { get; set; }
        public bool IsPinned { get; set; }

        public string RepliesLabel { get; set; }
        public string RepliesToken { get; set; }

        public string LikeAction { get; set; }
        public string UnlikeAction { get; set; }
        public string DislikeAction { get; set; }
        public string UndislikeAction { get; set; }
        public string ReplyParams { get; set; }
        public string ReplyPlaceholder { get; set; }

        public string AuthorMetaText
        {
            get
            {
                if (!string.IsNullOrEmpty(Author) && !string.IsNullOrEmpty(PublishedTime))
                    return Author + " · " + PublishedTime;
                return !string.IsNullOrEmpty(Author) ? Author : (PublishedTime ?? "");
            }
        }

        public bool HasAuthorAvatar { get { return !string.IsNullOrEmpty(AuthorAvatarUrl); } }
        public bool HasRepliesLink { get { return !string.IsNullOrEmpty(RepliesLabel) && !string.IsNullOrEmpty(RepliesToken); } }

        private CommentLikeState _likeState = CommentLikeState.None;
        public CommentLikeState LikeState
        {
            get { return _likeState; }
            set
            {
                if (_likeState != value)
                {
                    _likeState = value;
                    OnPropertyChanged("LikeState");
                    OnPropertyChanged("IsLiked");
                    OnPropertyChanged("IsDisliked");
                    OnPropertyChanged("DisplayLikeCount");
                }
            }
        }

        public bool IsLiked { get { return _likeState == CommentLikeState.Liked; } }
        public bool IsDisliked { get { return _likeState == CommentLikeState.Disliked; } }

        public string DisplayLikeCount
        {
            get
            {
                return _likeState == CommentLikeState.Liked
                    ? (LikeCountLiked ?? LikeCount ?? "")
                    : (LikeCount ?? "");
            }
        }

        private bool _isExpanded;
        public bool IsExpanded
        {
            get { return _isExpanded; }
            set
            {
                if (_isExpanded != value)
                {
                    _isExpanded = value;
                    OnPropertyChanged("IsExpanded");
                    OnPropertyChanged("ToggleExpandLabel");
                }
            }
        }

        public bool CanExpand
        {
            get { return Services.CommentTextTokenizer.NeedsExpandToggle(Text); }
        }

        public string ToggleExpandLabel
        {
            get
            {
                return _isExpanded
                    ? Services.Loc.T("Comments_Less", "Less")
                    : Services.Loc.T("Comments_More", "More");
            }
        }

        private bool _repliesOpen;
        public bool RepliesOpen
        {
            get { return _repliesOpen; }
            set
            {
                if (_repliesOpen != value)
                {
                    _repliesOpen = value;
                    OnPropertyChanged("RepliesOpen");
                }
            }
        }

        private bool _repliesLoading;
        public bool RepliesLoading
        {
            get { return _repliesLoading; }
            set
            {
                if (_repliesLoading != value)
                {
                    _repliesLoading = value;
                    OnPropertyChanged("RepliesLoading");
                }
            }
        }

        private string _repliesNextToken;
        public string RepliesNextToken
        {
            get { return _repliesNextToken; }
            set
            {
                if (_repliesNextToken != value)
                {
                    _repliesNextToken = value;
                    OnPropertyChanged("RepliesNextToken");
                    OnPropertyChanged("HasMoreReplies");
                }
            }
        }

        private string _repliesNextLabel;
        public string RepliesNextLabel
        {
            get { return _repliesNextLabel; }
            set
            {
                if (_repliesNextLabel != value)
                {
                    _repliesNextLabel = value;
                    OnPropertyChanged("RepliesNextLabel");
                    OnPropertyChanged("HasMoreReplies");
                }
            }
        }

        public bool HasMoreReplies
        {
            get { return !_repliesLoading && !string.IsNullOrEmpty(_repliesNextToken) && !string.IsNullOrEmpty(_repliesNextLabel); }
        }

        private ObservableCollection<YouTubeComment> _replies;
        public ObservableCollection<YouTubeComment> Replies
        {
            get
            {
                if (_replies == null) _replies = new ObservableCollection<YouTubeComment>();
                return _replies;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void NotifyPropertyChanged(string name)
        {
            OnPropertyChanged(name);
        }

        protected void OnPropertyChanged(string name)
        {
            if (PropertyChanged != null)
            {
                PropertyChanged(this, new PropertyChangedEventArgs(name));
            }
        }
    }

    public class YouTubeCommentsHeader
    {
        public string CountText { get; set; }
        public string CountShort { get; set; }
        public string CreateParams { get; set; }
        public string Placeholder { get; set; }
        public string UserAvatarUrl { get; set; }
    }

    public class YouTubeCommentsPage
    {
        public CommentsLoadStatus Status { get; set; }
        public YouTubeCommentsHeader Header { get; set; }
        public List<YouTubeComment> Comments { get; set; } = new List<YouTubeComment>();
        public string NextToken { get; set; }
        public string NextLabel { get; set; }
    }
}
