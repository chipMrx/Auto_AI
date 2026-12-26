using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace FbAutoPoster.Models
{
    public class YouTubeChannelIdentity
    {
        public string Id { get; set; } = "yt_primary";
        public string Name { get; set; } = "Kênh YouTube chính";
        public string Handle { get; set; } = string.Empty;
        public string ChannelUrl { get; set; } = "https://www.youtube.com/";
        public bool IsPrimary { get; set; } = true;

        [JsonIgnore]
        public string DisplayName
        {
            get
            {
                string prefix = IsPrimary ? "[Kênh chính]" : "[Kênh phụ]";
                return string.IsNullOrWhiteSpace(Handle)
                    ? $"{prefix} {Name}"
                    : $"{prefix} {Name} ({Handle})";
            }
        }
    }

    public class YouTubeSubscriptionItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private string _statusText = string.Empty;
        private string _sourceLabel = "Đã đăng ký";

        public string ChannelId { get; set; } = string.Empty;
        public string ChannelName { get; set; } = string.Empty;
        public string ChannelUrl { get; set; } = string.Empty;

        public string SourceLabel
        {
            get => _sourceLabel;
            set
            {
                if (_sourceLabel != value)
                {
                    _sourceLabel = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        [JsonIgnore]
        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class YouTubeWorkspaceData
    {
        public List<YouTubeChannelIdentity> Channels { get; set; } = new();
        public Dictionary<string, List<YouTubeSubscriptionItem>> SubscriptionsByChannel { get; set; } = new();
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public bool IsYouTubeLoggedIn { get; set; }
        public string YouTubeAccountName { get; set; } = string.Empty;

        public List<YouTubeSubscriptionItem> GetSubscriptionsForChannel(string? channelId)
        {
            if (!string.IsNullOrWhiteSpace(channelId) &&
                SubscriptionsByChannel != null &&
                SubscriptionsByChannel.TryGetValue(channelId, out var list) &&
                list != null)
            {
                return list.Select(CloneSub).ToList();
            }

            return new List<YouTubeSubscriptionItem>();
        }

        public void SetSubscriptionsForChannel(string? channelId, IEnumerable<YouTubeSubscriptionItem> items)
        {
            if (string.IsNullOrWhiteSpace(channelId)) return;
            SubscriptionsByChannel ??= new Dictionary<string, List<YouTubeSubscriptionItem>>();
            SubscriptionsByChannel[channelId] = items.Select(CloneSub).ToList();
        }

        public int GetTotalUniqueSubscriptionCount()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (SubscriptionsByChannel != null)
            {
                foreach (var list in SubscriptionsByChannel.Values)
                {
                    if (list == null) continue;
                    foreach (var s in list)
                    {
                        if (!string.IsNullOrWhiteSpace(s.ChannelUrl))
                            seen.Add(s.ChannelUrl);
                    }
                }
            }
            return seen.Count;
        }

        private static YouTubeSubscriptionItem CloneSub(YouTubeSubscriptionItem s) => new()
        {
            ChannelId = s.ChannelId,
            ChannelName = s.ChannelName,
            ChannelUrl = s.ChannelUrl,
            SourceLabel = s.SourceLabel
        };
    }

    public class YouTubeUploadVideoItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private string _title = string.Empty;
        private string _statusText = "Chờ đăng";

        public string FilePath { get; set; } = string.Empty;
        public string FileName => System.IO.Path.GetFileName(FilePath);

        public string Title
        {
            get => _title;
            set
            {
                if (_title != value)
                {
                    _title = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnPropertyChanged();
                }
            }
        }

        [JsonIgnore]
        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class YouTubeUploadConfig
    {
        public string SelectedChannelId { get; set; } = string.Empty;
        public string TitleTemplate { get; set; } = "{filename}";
        public string Description { get; set; } = string.Empty;
        public string Tags { get; set; } = string.Empty;
        public string ThumbnailPath { get; set; } = string.Empty;
        public bool IsShorts { get; set; } = true;
        public bool MadeForKids { get; set; }
        public string Visibility { get; set; } = "private"; // public | unlisted | private
        public int MinDelaySeconds { get; set; } = 30;
        public int MaxDelaySeconds { get; set; } = 60;
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public List<YouTubeUploadVideoItem> Videos { get; set; } = new();
    }

    public class YouTubeUploadRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public string Description { get; set; } = string.Empty;
        public string Tags { get; set; } = string.Empty;
        public string ThumbnailPath { get; set; } = string.Empty;
        public bool IsShorts { get; set; } = true;
        public bool MadeForKids { get; set; }
        public string Visibility { get; set; } = "private";
        public int MinDelaySeconds { get; set; } = 30;
        public int MaxDelaySeconds { get; set; } = 60;
        public bool DryRun { get; set; } = true;
    }

    public class YouTubeStrollConfig
    {
        public string SelectedChannelId { get; set; } = string.Empty;
        public string SourceMode { get; set; } = "keywords"; // keywords | urls | shorts | home
        public string TargetsText { get; set; } = "pokemon tcg vietnam\nunboxing pokemon cards";
        public string CommentTemplatesText { get; set; } =
            "Video chất lượng quá bạn ơi!\nCảm ơn bạn đã chia sẻ, xem cuốn thật sự 👍\nHay quá, ủng hộ kênh bạn phát triển nhé!";
        public bool DoLike { get; set; } = true;
        public bool DoSubscribe { get; set; }
        public bool DoComment { get; set; }
        public bool LikeVisibleComments { get; set; } = true;
        public int MaxVideosPerTarget { get; set; } = 6;
        public int MinWatchSeconds { get; set; } = 20;
        public int MaxWatchSeconds { get; set; } = 45;
        public int CommentEveryMinVideos { get; set; } = 2;
        public int CommentEveryMaxVideos { get; set; } = 4;
        public int MinVideoDelaySeconds { get; set; } = 5;
        public int MaxVideoDelaySeconds { get; set; } = 12;
        public string PreferredBrowserChannel { get; set; } = "chrome";
    }

    public class YouTubeStrollRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public string SourceMode { get; set; } = "keywords";
        public List<string> Targets { get; set; } = new();
        public List<string> Comments { get; set; } = new();
        public bool DoLike { get; set; } = true;
        public bool DoSubscribe { get; set; }
        public bool DoComment { get; set; }
        public bool LikeVisibleComments { get; set; } = true;
        public int MaxVideosPerTarget { get; set; } = 6;
        public int MinWatchSeconds { get; set; } = 20;
        public int MaxWatchSeconds { get; set; } = 45;
        public int CommentEveryMinVideos { get; set; } = 2;
        public int CommentEveryMaxVideos { get; set; } = 4;
        public int MinVideoDelaySeconds { get; set; } = 5;
        public int MaxVideoDelaySeconds { get; set; } = 12;
        public bool DryRun { get; set; }
    }

    public class YouTubeVisitConfig
    {
        public string SelectedChannelId { get; set; } = string.Empty;
        public bool IncludeSubscriptions { get; set; } = true;
        public bool IncludeNotifications { get; set; } = true;
        public int MaxChannelsPerSource { get; set; } = 20;
        public int LikesPerChannel { get; set; } = 2;
        public int MinWatchSeconds { get; set; } = 15;
        public int MaxWatchSeconds { get; set; } = 30;
        public int MinChannelDelaySeconds { get; set; } = 8;
        public int MaxChannelDelaySeconds { get; set; } = 16;
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public List<YouTubeSubscriptionItem> Targets { get; set; } = new();
    }

    public class YouTubeVisitScanOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public bool IncludeSubscriptions { get; set; } = true;
        public bool IncludeNotifications { get; set; } = true;
        public int MaxChannelsPerSource { get; set; } = 20;
    }

    public class YouTubeVisitRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public int LikesPerChannel { get; set; } = 2;
        public int MinWatchSeconds { get; set; } = 15;
        public int MaxWatchSeconds { get; set; } = 30;
        public int MinChannelDelaySeconds { get; set; } = 8;
        public int MaxChannelDelaySeconds { get; set; } = 16;
        public bool DryRun { get; set; }
    }

    public class YouTubeUnsubscribeConfig
    {
        public string SelectedChannelId { get; set; } = string.Empty;
        public string ExcludeNamesText { get; set; } = string.Empty;
        public int MinDelaySeconds { get; set; } = 3;
        public int MaxDelaySeconds { get; set; } = 7;
        public bool RemoveFromSavedListAfterUnsubscribe { get; set; } = true;
        public string PreferredBrowserChannel { get; set; } = "chrome";
    }

    public class YouTubeUnsubscribeRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public List<string> ExcludeNames { get; set; } = new();
        public int MinDelaySeconds { get; set; } = 3;
        public int MaxDelaySeconds { get; set; } = 7;
        public bool DryRun { get; set; }
    }

    public class YouTubeSyncResult
    {
        public List<YouTubeChannelIdentity> Channels { get; set; } = new();
        public Dictionary<string, List<YouTubeSubscriptionItem>> SubscriptionsByChannel { get; set; } = new();
    }
}
