using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FbAutoPoster.Models
{
    public class LeaveGroupItem : INotifyPropertyChanged
    {
        private bool _isSelected;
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

    public class LeaveGroupConfig
    {
        public string SelectedIdentityId { get; set; } = string.Empty;
        public int MinDelaySeconds { get; set; } = 4;
        public int MaxDelaySeconds { get; set; } = 9;
        public bool RemoveFromSavedListAfterLeave { get; set; } = true;
        public string PreferredBrowserChannel { get; set; } = "chrome";
    }

    public class LeaveGroupRunOptions
    {
        public string BrowserChannel { get; set; } = "chrome";
        public int MinDelaySeconds { get; set; } = 4;
        public int MaxDelaySeconds { get; set; } = 9;
        public bool DryRun { get; set; }
    }
}
