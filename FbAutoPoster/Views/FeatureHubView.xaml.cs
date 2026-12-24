using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FbAutoPoster.Models;

namespace FbAutoPoster.Views
{
    public partial class FeatureHubView : UserControl
    {
        private readonly ObservableCollection<FeatureItem> _allFeatures = new();
        private string _selectedPlatformTag = "all";

        public event Action<FeatureItem>? FeatureSelected;

        public FeatureHubView()
        {
            InitializeComponent();
        }

        public void SetFeatures(IEnumerable<FeatureItem> features)
        {
            _allFeatures.Clear();
            foreach (var f in features)
                _allFeatures.Add(f);

            UpdatePlatformTabLabels();
            ApplyFilter();
            UpdateHeaderStats();
        }

        public void RefreshView()
        {
            UpdatePlatformTabLabels();
            ApplyFilter();
            UpdateHeaderStats();
        }

        private void UpdatePlatformTabLabels()
        {
            int fbAvail = _allFeatures.Count(f => f.Platform == FeaturePlatform.Facebook && f.IsAvailable);
            int ttAvail = _allFeatures.Count(f => f.Platform == FeaturePlatform.TikTok && f.IsAvailable);
            int ytAvail = _allFeatures.Count(f => f.Platform == FeaturePlatform.YouTube && f.IsAvailable);
            int totalAvail = fbAvail + ttAvail + ytAvail;

            RbPlatformAll.Content = $"Tất cả nền tảng ({totalAvail})";
            RbPlatformFacebook.Content = $"📘 Facebook ({fbAvail})";
            RbPlatformTikTok.Content = $"🎵 TikTok ({ttAvail})";
            RbPlatformYouTube.Content = $"▶️ YouTube ({ytAvail})";
        }

        private void UpdateHeaderStats()
        {
            int activeCount = _allFeatures.Count(f => f.IsAvailable && f.IsEnabled);
            int totalAvailable = _allFeatures.Count(f => f.IsAvailable);
            TxtFeatureStats.Text = $"{activeCount}/{totalAvailable} tính năng đang kích hoạt";
        }

        private void ApplyFilter()
        {
            if (IcPlatformGroups == null || CboFilter == null || TxtSearchFeature == null) return;

            string keyword = TxtSearchFeature.Text.Trim();
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(keyword)
                ? Visibility.Visible
                : Visibility.Collapsed;

            string filterTag = (CboFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";

            IEnumerable<FeatureItem> query = _allFeatures;

            if (_selectedPlatformTag != "all" && Enum.TryParse<FeaturePlatform>(_selectedPlatformTag, out var chosenPlatform))
            {
                query = query.Where(f => f.Platform == chosenPlatform);
            }

            if (filterTag == "enabled")
                query = query.Where(f => f.IsAvailable && f.IsEnabled);
            else if (filterTag == "upcoming")
                query = query.Where(f => !f.IsAvailable);

            if (!string.IsNullOrEmpty(keyword))
            {
                query = query.Where(f =>
                    f.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    f.Subtitle.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    f.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    f.Platform.ToString().Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }

            var filteredList = query.ToList();
            var sections = new List<FeaturePlatformGroup>();

            foreach (var platform in new[] { FeaturePlatform.Facebook, FeaturePlatform.TikTok, FeaturePlatform.YouTube })
            {
                var items = filteredList.Where(f => f.Platform == platform).ToList();
                if (items.Count == 0) continue;

                sections.Add(CreatePlatformSection(platform, items));
            }

            IcPlatformGroups.ItemsSource = sections;
            TxtEmptyState.Visibility = sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static FeaturePlatformGroup CreatePlatformSection(FeaturePlatform platform, List<FeatureItem> items)
        {
            int availCount = items.Count(x => x.IsAvailable);
            string countText = availCount > 0 ? $"{availCount} tính năng sẵn sàng" : "Sắp ra mắt";

            return platform switch
            {
                FeaturePlatform.Facebook => new FeaturePlatformGroup
                {
                    Platform = platform,
                    DisplayName = "Facebook",
                    IconGlyph = "📘",
                    AccentColor = "#1877F2",
                    BadgeBackground = "#EFF6FF",
                    BadgeForeground = "#1D4ED8",
                    CountText = countText,
                    Features = items
                },
                FeaturePlatform.TikTok => new FeaturePlatformGroup
                {
                    Platform = platform,
                    DisplayName = "TikTok",
                    IconGlyph = "🎵",
                    AccentColor = "#111827",
                    BadgeBackground = "#FDF2F8",
                    BadgeForeground = "#BE185D",
                    CountText = countText,
                    Features = items
                },
                _ => new FeaturePlatformGroup
                {
                    Platform = platform,
                    DisplayName = "YouTube",
                    IconGlyph = "▶️",
                    AccentColor = "#DC2626",
                    BadgeBackground = "#FEF2F2",
                    BadgeForeground = "#B91C1C",
                    CountText = countText,
                    Features = items
                }
            };
        }

        private void PlatformTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                _selectedPlatformTag = tag;
                ApplyFilter();
            }
        }

        private void TxtSearchFeature_TextChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter();

        private void CboFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
            => ApplyFilter();

        private void FeatureToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.DataContext is FeatureItem item && item.IsAvailable)
            {
                if (!item.IsEnabled)
                {
                    item.StatusText = "Tạm tắt";
                    item.StatusBackground = "#F3F4F6";
                    item.StatusForeground = "#6B7280";
                }
                else if (item.StatusText == "Tạm tắt")
                {
                    item.StatusText = "Sẵn sàng";
                    item.StatusBackground = "#ECFDF5";
                    item.StatusForeground = "#047857";
                }
            }

            UpdateHeaderStats();

            string filterTag = (CboFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";
            if (filterTag != "all")
            {
                ApplyFilter();
            }
        }

        private void BtnOpenFeature_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is FeatureItem item && item.CanOpen)
            {
                FeatureSelected?.Invoke(item);
            }
        }

        private void FeatureCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && sender is FrameworkElement el && el.Tag is FeatureItem item && item.CanOpen)
            {
                FeatureSelected?.Invoke(item);
            }
        }
    }
}
