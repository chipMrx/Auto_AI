using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using FbAutoPoster.Views;

namespace FbAutoPoster
{
    public partial class MainWindow : Window
    {
        private const string AppDisplayName = "Auto Poster";
        private const string AutoPosterFeatureId = "auto_poster";
        private const string GroupStrollFeatureId = "group_stroll";
        private const string UnfollowAllFeatureId = "unfollow_all";
        private const string LeaveGroupsFeatureId = "leave_groups";

        private readonly FeatureHubView _featureHubView = new();
        private readonly List<FeatureItem> _features = new();
        private readonly FeatureItem _autoPosterFeature;
        private readonly FeatureItem _strollFeature;
        private readonly FeatureItem _unfollowFeature;
        private readonly FeatureItem _leaveGroupsFeature;

        private AutoPosterView? _autoPosterView;
        private StrollView? _strollView;
        private UnfollowView? _unfollowView;
        private LeaveGroupsView? _leaveGroupsView;

        public MainWindow()
        {
            InitializeComponent();

            // ====== NHÓM TÍNH NĂNG FACEBOOK ======
            _autoPosterFeature = new FeatureItem
            {
                Id = AutoPosterFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Auto Poster",
                Subtitle = "Đăng bài tự động lên Nhóm & Fanpage",
                Description = "Quản lý mẫu bài đăng, sắp xếp ảnh kéo-thả 4 cột, đồng bộ nhóm/Fanpage thực tế và tự động vượt các bước xác nhận khi đăng bài.",
                IconGlyph = "📢",
                AccentColor = "#2563EB",
                AccentLightColor = "#EFF6FF",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _strollFeature = new FeatureItem
            {
                Id = GroupStrollFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Đi dạo",
                Subtitle = "Like • Follow • Comment dạo từng nhóm",
                Description = "Tự động ghé từng nhóm, tùy chọn tích Like / Follow / Comment theo từng dòng. Lướt 3–5 phút hoặc 10 bài đầu rồi tự chuyển sang nhóm tiếp theo.",
                IconGlyph = "🚶",
                AccentColor = "#059669",
                AccentLightColor = "#ECFDF5",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _unfollowFeature = new FeatureItem
            {
                Id = UnfollowAllFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Unfollow hàng loạt",
                Subtitle = "Bỏ theo dõi toàn bộ danh sách Following",
                Description = "Tự động mở danh sách đang theo dõi (/me/following) của Cá nhân hoặc Fanpage và lần lượt bỏ theo dõi toàn bộ (có hỗ trợ danh sách ngoại lệ).",
                IconGlyph = "🚫",
                AccentColor = "#DC2626",
                AccentLightColor = "#FEF2F2",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _leaveGroupsFeature = new FeatureItem
            {
                Id = LeaveGroupsFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Rời nhóm hàng loạt",
                Subtitle = "Lọc & chọn những nhóm cần rời khỏi nhóm",
                Description = "Lọc nhanh nhóm theo nhiều từ khóa/URL, tích chọn các nhóm muốn rời và tự động thực hiện Đã tham gia → Rời nhóm → Xác nhận tuần tự.",
                IconGlyph = "🚪",
                AccentColor = "#EA580C",
                AccentLightColor = "#FFF7ED",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _features.Add(_autoPosterFeature);
            _features.Add(_strollFeature);
            _features.Add(_unfollowFeature);
            _features.Add(_leaveGroupsFeature);

            // ====== NHÓM TÍNH NĂNG TIKTOK ======
            _features.Add(new FeatureItem
            {
                Id = "tiktok_upcoming",
                Platform = FeaturePlatform.TikTok,
                Category = "TikTok",
                Name = "Auto TikTok",
                Subtitle = "Đăng video & tương tác tự động TikTok",
                Description = "Khu vực dành sẵn cho nhóm tính năng TikTok (tự động đăng video ngắn, tương tác kênh, quản lý tài khoản TikTok...).",
                IconGlyph = "🎵",
                AccentColor = "#111827",
                AccentLightColor = "#FDF2F8",
                StatusText = "Sắp ra mắt",
                StatusBackground = "#F3F4F6",
                StatusForeground = "#6B7280",
                SummaryInfo = "Sẵn sàng tích hợp các module TikTok mới",
                IsAvailable = false,
                IsEnabled = false
            });

            // ====== NHÓM TÍNH NĂNG YOUTUBE ======
            _features.Add(new FeatureItem
            {
                Id = "youtube_upcoming",
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Auto YouTube",
                Subtitle = "Đăng video / Shorts & quản lý kênh YouTube",
                Description = "Khu vực dành sẵn cho nhóm tính năng YouTube (tự động tải lên Video/Shorts, điền mô tả/hashtag, tương tác kênh...).",
                IconGlyph = "▶️",
                AccentColor = "#DC2626",
                AccentLightColor = "#FEF2F2",
                StatusText = "Sắp ra mắt",
                StatusBackground = "#F3F4F6",
                StatusForeground = "#6B7280",
                SummaryInfo = "Sẵn sàng tích hợp các module YouTube mới",
                IsAvailable = false,
                IsEnabled = false
            });

            _featureHubView.FeatureSelected += OnFeatureSelected;
            _featureHubView.SetFeatures(_features);

            ShowFeatureHub();
        }

        private void ShowFeatureHub()
        {
            RefreshFeatureSummaries();

            MainContentHost.Content = _featureHubView;
            BtnBackToHub.Visibility = Visibility.Collapsed;
            TxtCurrentSection.Text = "Quản lý tính năng";
            Title = $"{AppDisplayName} — Quản lý tính năng";

            _featureHubView.RefreshView();
        }

        private void RefreshFeatureSummaries()
        {
            var storage = new StorageService();
            var workspace = storage.LoadWorkspace();

            if (_autoPosterView != null)
            {
                var stats = _autoPosterView.GetSummaryStats();
                _autoPosterFeature.SummaryInfo = $"{stats.TemplateCount} mẫu bài đăng  •  {stats.GroupCount} nhóm  •  {stats.IdentityCount} tư cách đăng";
            }
            else
            {
                var templates = storage.LoadTemplates();
                _autoPosterFeature.SummaryInfo = $"{templates.Count} mẫu bài đăng  •  {workspace.Groups.Count} nhóm  •  {workspace.Identities.Count} tư cách đăng";
            }

            if (_strollView != null)
            {
                var stats = _strollView.GetSummaryStats();
                _strollFeature.SummaryInfo = $"Đã chọn {stats.SelectedGroupCount}/{stats.TotalGroupCount} nhóm  •  3–5 phút hoặc 10 bài/nhóm";
            }
            else
            {
                var strollCfg = storage.LoadStrollConfig();
                int selectedCount = strollCfg.GroupSettings.Count(x => x.IsSelected);
                _strollFeature.SummaryInfo =
                    $"Đã chọn {selectedCount}/{workspace.Groups.Count} nhóm  •  {strollCfg.MinMinutesPerGroup}–{strollCfg.MaxMinutesPerGroup} phút hoặc {strollCfg.MaxPostsPerGroup} bài/nhóm";
            }

            if (_unfollowView != null && _unfollowView.LastUnfollowedCount > 0)
            {
                _unfollowFeature.SummaryInfo = $"Phiên gần nhất đã bỏ theo dõi {_unfollowView.LastUnfollowedCount} tài khoản/trang";
            }
            else
            {
                var ufCfg = storage.LoadUnfollowConfig();
                string limitText = ufCfg.MaxUnfollowCount > 0 ? $"Tối đa {ufCfg.MaxUnfollowCount}/lượt" : "Unfollow toàn bộ";
                _unfollowFeature.SummaryInfo = $"{limitText}  •  Nghỉ {ufCfg.MinDelaySeconds}–{ufCfg.MaxDelaySeconds}s giữa mỗi lần";
            }

            if (_leaveGroupsView != null)
            {
                var stats = _leaveGroupsView.GetSummaryStats();
                _leaveGroupsFeature.SummaryInfo = _leaveGroupsView.LastLeftCount > 0
                    ? $"Còn {stats.TotalCount} nhóm  •  Phiên gần nhất đã rời {_leaveGroupsView.LastLeftCount} nhóm"
                    : $"Đã chọn rời {stats.SelectedCount}/{stats.TotalCount} nhóm";
            }
            else
            {
                _leaveGroupsFeature.SummaryInfo = $"Hiện có {workspace.Groups.Count} nhóm đã đồng bộ sẵn để lọc và chọn rời";
            }
        }

        private void OnFeatureSelected(FeatureItem feature)
        {
            if (feature.Id == AutoPosterFeatureId)
            {
                OpenAutoPoster();
            }
            else if (feature.Id == GroupStrollFeatureId)
            {
                OpenStroll();
            }
            else if (feature.Id == UnfollowAllFeatureId)
            {
                OpenUnfollow();
            }
            else if (feature.Id == LeaveGroupsFeatureId)
            {
                OpenLeaveGroups();
            }
        }

        private void OpenAutoPoster()
        {
            if (_autoPosterView == null)
            {
                _autoPosterView = new AutoPosterView();
                _autoPosterView.BusyStateChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _autoPosterView;
            BtnBackToHub.Visibility = Visibility.Visible;
            TxtCurrentSection.Text = $"Facebook  ›  {_autoPosterFeature.Name}";
            Title = $"{AppDisplayName} — Facebook / Auto Poster";
        }

        private void OpenStroll()
        {
            if (_strollView == null)
            {
                _strollView = new StrollView();
                _strollView.BusyStateChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _strollView;
            BtnBackToHub.Visibility = Visibility.Visible;
            TxtCurrentSection.Text = $"Facebook  ›  {_strollFeature.Name}";
            Title = $"{AppDisplayName} — Facebook / Đi dạo";
        }

        private void OpenUnfollow()
        {
            if (_unfollowView == null)
            {
                _unfollowView = new UnfollowView();
                _unfollowView.BusyStateChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _unfollowView;
            BtnBackToHub.Visibility = Visibility.Visible;
            TxtCurrentSection.Text = $"Facebook  ›  {_unfollowFeature.Name}";
            Title = $"{AppDisplayName} — Facebook / Unfollow hàng loạt";
        }

        private void OpenLeaveGroups()
        {
            if (_leaveGroupsView == null)
            {
                _leaveGroupsView = new LeaveGroupsView();
                _leaveGroupsView.BusyStateChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _leaveGroupsView;
            BtnBackToHub.Visibility = Visibility.Visible;
            TxtCurrentSection.Text = $"Facebook  ›  {_leaveGroupsFeature.Name}";
            Title = $"{AppDisplayName} — Facebook / Rời nhóm hàng loạt";
        }

        private void UpdateRunningIndicators()
        {
            Dispatcher.Invoke(() =>
            {
                bool autoPosterBusy = _autoPosterView?.IsBusy == true;
                bool strollBusy = _strollView?.IsBusy == true;
                bool unfollowBusy = _unfollowView?.IsBusy == true;
                bool leaveGroupsBusy = _leaveGroupsView?.IsBusy == true;

                UpdateFeatureCardStatus(_autoPosterFeature, autoPosterBusy);
                UpdateFeatureCardStatus(_strollFeature, strollBusy);
                UpdateFeatureCardStatus(_unfollowFeature, unfollowBusy);
                UpdateFeatureCardStatus(_leaveGroupsFeature, leaveGroupsBusy);

                var runningNames = new List<string>();
                if (autoPosterBusy) runningNames.Add("Auto Poster");
                if (strollBusy) runningNames.Add("Đi dạo");
                if (unfollowBusy) runningNames.Add("Unfollow");
                if (leaveGroupsBusy) runningNames.Add("Rời nhóm");

                if (runningNames.Count > 0)
                {
                    TxtRunningStatus.Text = $"● {string.Join(" & ", runningNames)} đang chạy...";
                    BadgeRunningStatus.Visibility = Visibility.Visible;
                }
                else
                {
                    BadgeRunningStatus.Visibility = Visibility.Collapsed;
                }
            });
        }

        private static void UpdateFeatureCardStatus(FeatureItem feature, bool isBusy)
        {
            if (isBusy)
            {
                feature.StatusText = "Đang chạy...";
                feature.StatusBackground = "#FEF3C7";
                feature.StatusForeground = "#B45309";
            }
            else if (feature.IsEnabled)
            {
                feature.StatusText = "Sẵn sàng";
                feature.StatusBackground = "#ECFDF5";
                feature.StatusForeground = "#047857";
            }
            else
            {
                feature.StatusText = "Tạm tắt";
                feature.StatusBackground = "#F3F4F6";
                feature.StatusForeground = "#6B7280";
            }
        }

        private void BtnBackToHub_Click(object sender, RoutedEventArgs e)
        {
            ShowFeatureHub();
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            bool anyBusy = (_autoPosterView?.IsBusy == true)
                           || (_strollView?.IsBusy == true)
                           || (_unfollowView?.IsBusy == true)
                           || (_leaveGroupsView?.IsBusy == true);
            if (anyBusy)
            {
                var confirm = MessageBox.Show(
                    "Đang có tác vụ tự động chạy. Bạn có chắc muốn dừng và đóng ứng dụng không?",
                    "Xác nhận thoát",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                _autoPosterView?.CancelRunningOperation();
                _strollView?.CancelRunningOperation();
                _unfollowView?.CancelRunningOperation();
                _leaveGroupsView?.CancelRunningOperation();
            }
        }
    }
}
