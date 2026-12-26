using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FbAutoPoster.Models
{
    public enum FeaturePlatform
    {
        Facebook,
        TikTok,
        YouTube,
        Utilities
    }

    public class PlatformAuthState
    {
        public bool IsLoggedIn { get; set; }
        public string AccountName { get; set; } = string.Empty;
    }

    public class FeaturePlatformGroup
    {
        public FeaturePlatform Platform { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string IconGlyph { get; set; } = string.Empty;
        public string AccentColor { get; set; } = "#2563EB";
        public string BadgeBackground { get; set; } = "#EFF6FF";
        public string BadgeForeground { get; set; } = "#1D4ED8";
        public string CountText { get; set; } = string.Empty;

        // Ẩn cụm Đăng nhập / Đăng xuất / Đồng bộ đối với danh mục không cần tài khoản (vd: Tiện ích)
        public bool ShowAuthControls { get; set; } = true;

        // Trạng thái đăng nhập & điều khiển ngay trên thanh tiêu đề nhóm nền tảng
        public bool IsLoggedIn { get; set; }
        public string LoginStatusText { get; set; } = "○ Chưa đăng nhập";
        public string LoginBadgeBackground { get; set; } = "#F3F4F6";
        public string LoginBadgeForeground { get; set; } = "#6B7280";
        public string LoginStatusToolTip { get; set; } = string.Empty;
        public string LoginButtonText { get; set; } = "Đăng nhập";
        public string SyncButtonText { get; set; } = "Đồng bộ nhóm";
        public bool CanLogin { get; set; } = true;
        public bool CanLogout { get; set; }
        public bool CanSync { get; set; } = true;

        public List<FeatureItem> Features { get; set; } = new();
    }

    public class FeatureItem : INotifyPropertyChanged
    {
        private bool _isEnabled = true;
        private string _statusText = "Sẵn sàng";
        private string _statusBackground = "#ECFDF5";
        private string _statusForeground = "#047857";
        private string _summaryInfo = string.Empty;

        public string Id { get; set; } = string.Empty;
        public FeaturePlatform Platform { get; set; } = FeaturePlatform.Facebook;
        public string Name { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = "Facebook";
        public string IconGlyph { get; set; } = "⚡";
        public string AccentColor { get; set; } = "#2563EB";
        public string AccentLightColor { get; set; } = "#EFF6FF";
        public bool IsAvailable { get; set; } = true;

        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (_isEnabled != value)
                {
                    _isEnabled = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanOpen));
                    OnPropertyChanged(nameof(ActionButtonText));
                }
            }
        }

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

        public string StatusBackground
        {
            get => _statusBackground;
            set
            {
                if (_statusBackground != value)
                {
                    _statusBackground = value;
                    OnPropertyChanged();
                }
            }
        }

        public string StatusForeground
        {
            get => _statusForeground;
            set
            {
                if (_statusForeground != value)
                {
                    _statusForeground = value;
                    OnPropertyChanged();
                }
            }
        }

        public string SummaryInfo
        {
            get => _summaryInfo;
            set
            {
                if (_summaryInfo != value)
                {
                    _summaryInfo = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool CanOpen => IsAvailable && IsEnabled;

        public string ActionButtonText => !IsAvailable
            ? "Đang phát triển"
            : (IsEnabled ? "Mở tính năng →" : "Đang tạm tắt");

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
