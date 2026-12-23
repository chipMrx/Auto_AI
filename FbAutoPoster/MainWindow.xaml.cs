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
        private const string AutoPosterFeatureId = "auto_poster";
        private const string GroupStrollFeatureId = "group_stroll";

        private readonly FeatureHubView _featureHubView = new();
        private readonly List<FeatureItem> _features = new();
        private readonly FeatureItem _autoPosterFeature;
        private readonly FeatureItem _strollFeature;

        private AutoPosterView? _autoPosterView;
        private StrollView? _strollView;

        public MainWindow()
        {
            InitializeComponent();

            _autoPosterFeature = new FeatureItem
            {
                Id = AutoPosterFeatureId,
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

            _features.Add(_autoPosterFeature);
            _features.Add(_strollFeature);
            _features.Add(new FeatureItem
            {
                Id = "future_extension",
                Name = "Tính năng mở rộng",
                Subtitle = "Sẵn sàng tích hợp thêm công cụ mới",
                Description = "Khu vực dành sẵn để bổ sung các tính năng tự động hóa Facebook tiếp theo (quét dữ liệu, lên lịch, nhắn tin...) trên cùng ứng dụng.",
                IconGlyph = "🧩",
                AccentColor = "#6B7280",
                AccentLightColor = "#F3F4F6",
                StatusText = "Sắp ra mắt",
                StatusBackground = "#F3F4F6",
                StatusForeground = "#6B7280",
                SummaryInfo = "Chưa kích hoạt — mở rộng dễ dàng khi cần thêm module mới",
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
            Title = "FbAutoPoster — Quản lý tính năng";

            _featureHubView.RefreshView();
        }

        private void RefreshFeatureSummaries()
        {
            var storage = new StorageService();

            if (_autoPosterView != null)
            {
                var stats = _autoPosterView.GetSummaryStats();
                _autoPosterFeature.SummaryInfo = $"{stats.TemplateCount} mẫu bài đăng  •  {stats.GroupCount} nhóm  •  {stats.IdentityCount} tư cách đăng";
            }
            else
            {
                var templates = storage.LoadTemplates();
                var workspace = storage.LoadWorkspace();
                _autoPosterFeature.SummaryInfo = $"{templates.Count} mẫu bài đăng  •  {workspace.Groups.Count} nhóm  •  {workspace.Identities.Count} tư cách đăng";
            }

            if (_strollView != null)
            {
                var stats = _strollView.GetSummaryStats();
                _strollFeature.SummaryInfo = $"Đã chọn {stats.SelectedGroupCount}/{stats.TotalGroupCount} nhóm  •  3–5 phút hoặc 10 bài/nhóm";
            }
            else
            {
                var workspace = storage.LoadWorkspace();
                var strollCfg = storage.LoadStrollConfig();
                int selectedCount = strollCfg.GroupSettings.Count(x => x.IsSelected);
                _strollFeature.SummaryInfo =
                    $"Đã chọn {selectedCount}/{workspace.Groups.Count} nhóm  •  {strollCfg.MinMinutesPerGroup}–{strollCfg.MaxMinutesPerGroup} phút hoặc {strollCfg.MaxPostsPerGroup} bài/nhóm";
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
            TxtCurrentSection.Text = _autoPosterFeature.Name;
            Title = "FbAutoPoster — Auto Poster (Fanpage & Group)";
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
            TxtCurrentSection.Text = _strollFeature.Name;
            Title = "FbAutoPoster — Đi dạo (Like • Follow • Comment)";
        }

        private void UpdateRunningIndicators()
        {
            Dispatcher.Invoke(() =>
            {
                bool autoPosterBusy = _autoPosterView?.IsBusy == true;
                bool strollBusy = _strollView?.IsBusy == true;

                UpdateFeatureCardStatus(_autoPosterFeature, autoPosterBusy);
                UpdateFeatureCardStatus(_strollFeature, strollBusy);

                var runningNames = new List<string>();
                if (autoPosterBusy) runningNames.Add("Auto Poster");
                if (strollBusy) runningNames.Add("Đi dạo");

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
            bool anyBusy = (_autoPosterView?.IsBusy == true) || (_strollView?.IsBusy == true);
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
            }
        }
    }
}
