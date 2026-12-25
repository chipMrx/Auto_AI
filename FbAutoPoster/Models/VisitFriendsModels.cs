using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace FbAutoPoster.Models
{
    public class VisitTargetItem : INotifyPropertyChanged
    {
        private bool _isSelected = true;
        private string _statusText = string.Empty;
        private string _sourceLabel = string.Empty;

        public string ProfileId { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string ProfileUrl { get; set; } = string.Empty;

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

    public class VisitFriendsConfig
    {
        public string SelectedIdentityId { get; set; } = string.Empty;
        public bool IncludeRecentInteractions { get; set; } = true;
        public bool IncludeFriends { get; set; } = true;
        public bool IncludeFollowing { get; set; } = true;
        public bool IncludeFollowers { get; set; } = true;
        public int MaxProfilesPerSource { get; set; } = 20;
        public int LikesPerProfile { get; set; } = 2;
        public int MinLikeDelaySeconds { get; set; } = 3;
        public int MaxLikeDelaySeconds { get; set; } = 7;
        public int MinProfileDelaySeconds { get; set; } = 10;
        public int MaxProfileDelaySeconds { get; set; } = 20;
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public List<VisitTargetItem> Targets { get; set; } = new();
    }

    public class VisitFriendsScanOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public bool IncludeRecentInteractions { get; set; } = true;
        public bool IncludeFriends { get; set; } = true;
        public bool IncludeFollowing { get; set; } = true;
        public bool IncludeFollowers { get; set; } = true;
        public int MaxProfilesPerSource { get; set; } = 20;
    }

    public class VisitFriendsRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public int LikesPerProfile { get; set; } = 2;
        public int MinLikeDelaySeconds { get; set; } = 3;
        public int MaxLikeDelaySeconds { get; set; } = 7;
        public int MinProfileDelaySeconds { get; set; } = 10;
        public int MaxProfileDelaySeconds { get; set; } = 20;
        public bool DryRun { get; set; }
    }
}
