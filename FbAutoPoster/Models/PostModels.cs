using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace FbAutoPoster.Models
{
    public enum IdentityType
    {
        PersonalAccount,
        FanPage
    }

    public class PostingIdentity
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string ProfileUrl { get; set; } = string.Empty;
        public IdentityType Type { get; set; } = IdentityType.PersonalAccount;

        [JsonIgnore]
        public string DisplayName => Type == IdentityType.FanPage
            ? $"[Fanpage] {Name}"
            : $"[Cá nhân] {Name}";
    }

    public class FacebookGroupItem : INotifyPropertyChanged
    {
        private bool _isSelected;
        private string _lastPostStatus = string.Empty;

        public string GroupId { get; set; } = string.Empty;
        public string GroupName { get; set; } = string.Empty;
        public string GroupUrl { get; set; } = string.Empty;

        [JsonIgnore]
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
        public string LastPostStatus
        {
            get => _lastPostStatus;
            set
            {
                if (_lastPostStatus != value)
                {
                    _lastPostStatus = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class PostImageItem : INotifyPropertyChanged
    {
        private int _order;

        public string FilePath { get; set; } = string.Empty;
        public string FileName => System.IO.Path.GetFileName(FilePath);

        public int Order
        {
            get => _order;
            set
            {
                if (_order != value)
                {
                    _order = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public class PostTemplate : INotifyPropertyChanged
    {
        private bool _isSelectedForBatch;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string TemplateName { get; set; } = "Mẫu bài đăng mới";
        public string SelectedIdentityId { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string SourceFolderPath { get; set; } = string.Empty;
        public List<string> OrderedImagePaths { get; set; } = new();
        public List<string> SelectedGroupIds { get; set; } = new();
        public DateTime UpdatedAt { get; set; } = DateTime.Now;

        public bool IsSelectedForBatch
        {
            get => _isSelectedForBatch;
            set
            {
                if (_isSelectedForBatch != value)
                {
                    _isSelectedForBatch = value;
                    OnPropertyChanged();
                }
            }
        }

        [JsonIgnore]
        public string SummaryText => $"{SelectedGroupIds.Count} nhóm • {OrderedImagePaths.Count} ảnh";

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    /// <summary>
    /// Bản chụp (snapshot) bất biến cho dữ liệu của 1 lượt đăng Auto Poster.
    /// Đảm bảo lượt đang chạy giữ nguyên dữ liệu cũ, chỉ áp dụng dữ liệu mới khi người dùng bấm Lưu mẫu rồi Tiếp tục.
    /// </summary>
    public sealed class AutoPostRunPayload
    {
        public int Revision { get; init; } = 1;
        public string TemplateId { get; init; } = string.Empty;
        public string TemplateName { get; init; } = string.Empty;
        public string Content { get; init; } = string.Empty;
        public IReadOnlyList<string> OrderedImagePaths { get; init; } = Array.Empty<string>();
        public int MinDelaySeconds { get; init; } = 35;
        public int MaxDelaySeconds { get; init; } = 75;
        public bool DryRun { get; init; }
    }

    /// <summary>
    /// Một mục bài đăng trong hàng đợi đăng tuần tự / tự động lặp lại nhiều mẫu.
    /// Mỗi bài giữ danh sách nhóm và tư cách đăng riêng theo mẫu bài đó.
    /// </summary>
    public sealed class AutoPostBatchEntry
    {
        public string TemplateId { get; init; } = string.Empty;
        public string TemplateName { get; init; } = string.Empty;
        public PostingIdentity Identity { get; init; } = new();
        public List<FacebookGroupItem> TargetGroups { get; init; } = new();
        public AutoPostRunPayload Payload { get; init; } = new();
    }

    public class AccountWorkspaceData
    {
        public List<PostingIdentity> Identities { get; set; } = new();
        public List<FacebookGroupItem> Groups { get; set; } = new();
        public Dictionary<string, List<FacebookGroupItem>> GroupsByIdentity { get; set; } = new();
        public string PreferredBrowserChannel { get; set; } = "chrome";
        public int MinDelaySeconds { get; set; } = 35;
        public int MaxDelaySeconds { get; set; } = 75;
        public bool AutoRepeatTemplates { get; set; }
        public int RepeatIntervalMinutes { get; set; } = 5;
        public bool IsFacebookLoggedIn { get; set; }
        public string FacebookAccountName { get; set; } = string.Empty;

        public List<FacebookGroupItem> GetGroupsForIdentity(string? identityId)
        {
            if (!string.IsNullOrWhiteSpace(identityId) &&
                GroupsByIdentity != null &&
                GroupsByIdentity.TryGetValue(identityId, out var scopedGroups) &&
                scopedGroups != null)
            {
                return scopedGroups.Select(CloneGroup).ToList();
            }

            // Tương thích ngược với workspace.json cũ (chỉ có danh sách Groups chung cho tài khoản cá nhân)
            var target = Identities.FirstOrDefault(x => string.Equals(x.Id, identityId, StringComparison.OrdinalIgnoreCase));
            if (target == null || target.Type == IdentityType.PersonalAccount)
            {
                return (Groups ?? new List<FacebookGroupItem>()).Select(CloneGroup).ToList();
            }

            return new List<FacebookGroupItem>();
        }

        public void SetGroupsForIdentity(string? identityId, IEnumerable<FacebookGroupItem> groups)
        {
            if (string.IsNullOrWhiteSpace(identityId)) return;

            GroupsByIdentity ??= new Dictionary<string, List<FacebookGroupItem>>();
            var cleanList = groups.Select(CloneGroup).ToList();
            GroupsByIdentity[identityId] = cleanList;

            var target = Identities.FirstOrDefault(x => string.Equals(x.Id, identityId, StringComparison.OrdinalIgnoreCase));
            if (target == null || target.Type == IdentityType.PersonalAccount)
            {
                Groups = cleanList.Select(CloneGroup).ToList();
            }
        }

        public int GetTotalUniqueGroupCount()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (GroupsByIdentity != null && GroupsByIdentity.Count > 0)
            {
                foreach (var list in GroupsByIdentity.Values)
                {
                    if (list == null) continue;
                    foreach (var g in list)
                    {
                        if (!string.IsNullOrWhiteSpace(g.GroupId))
                            seen.Add(g.GroupId);
                    }
                }
            }

            if (seen.Count == 0 && Groups != null)
            {
                foreach (var g in Groups)
                {
                    if (!string.IsNullOrWhiteSpace(g.GroupId))
                        seen.Add(g.GroupId);
                }
            }

            return seen.Count;
        }

        private static FacebookGroupItem CloneGroup(FacebookGroupItem g) => new()
        {
            GroupId = g.GroupId,
            GroupName = g.GroupName,
            GroupUrl = g.GroupUrl
        };
    }
}
