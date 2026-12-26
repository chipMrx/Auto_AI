using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace FbAutoPoster.Models
{
    public class StrollGroupItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private bool _doLike = true;
        private bool _doFollow;
        private bool _doComment;
        private string _statusText = string.Empty;

        public string GroupId { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
        public string GroupUrl { get; set; } = string.Empty;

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

        public bool DoLike
        {
            get => _doLike;
            set
            {
                if (_doLike != value)
                {
                    _doLike = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool DoFollow
        {
            get => _doFollow;
            set
            {
                if (_doFollow != value)
                {
                    _doFollow = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool DoComment
        {
            get => _doComment;
            set
            {
                if (_doComment != value)
                {
                    _doComment = value;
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

    public class StrollGroupSetting
    {
        public string GroupId { get; set; } = string.Empty;
        public bool IsSelected { get; set; }
        public bool DoLike { get; set; } = true;
        public bool DoFollow { get; set; }
        public bool DoComment { get; set; }
    }

    public class StrollConfig
    {
        public string SelectedIdentityId { get; set; } = string.Empty;
        public string CommentTemplatesText { get; set; } =
            "Bài viết hay quá ạ!\nChấm hóng bài chất lượng 👍\nCảm ơn bác đã chia sẻ thông tin hữu ích ạ!";
        public int MinMinutesPerGroup { get; set; } = 3;
        public int MaxMinutesPerGroup { get; set; } = 5;
        public int MaxPostsPerGroup { get; set; } = 10;
        public int CommentEveryMinPosts { get; set; } = 2;
        public int CommentEveryMaxPosts { get; set; } = 4;
        public int MinPostDelaySeconds { get; set; } = 5;
        public int MaxPostDelaySeconds { get; set; } = 12;
        public int MinGroupDelaySeconds { get; set; } = 15;
        public int MaxGroupDelaySeconds { get; set; } = 35;
        public bool InteractVisibleComments { get; set; } = true;
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public List<StrollGroupSetting> GroupSettings { get; set; } = new();
    }

    public class StrollRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public int MinMinutesPerGroup { get; set; } = 3;
        public int MaxMinutesPerGroup { get; set; } = 5;
        public int MaxPostsPerGroup { get; set; } = 10;
        public int CommentEveryMinPosts { get; set; } = 2;
        public int CommentEveryMaxPosts { get; set; } = 4;
        public int MinPostDelaySeconds { get; set; } = 5;
        public int MaxPostDelaySeconds { get; set; } = 12;
        public int MinGroupDelaySeconds { get; set; } = 15;
        public int MaxGroupDelaySeconds { get; set; } = 35;
        public bool InteractVisibleComments { get; set; } = true;
        public bool DryRun { get; set; }
        public List<string> Comments { get; set; } = new();
    }
}
