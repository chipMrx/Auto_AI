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

            ApplyFilter();
            UpdateHeaderStats();
        }

        public void RefreshView()
        {
            ApplyFilter();
            UpdateHeaderStats();
        }

        private void UpdateHeaderStats()
        {
            int activeCount = _allFeatures.Count(f => f.IsAvailable && f.IsEnabled);
            int totalAvailable = _allFeatures.Count(f => f.IsAvailable);
            TxtFeatureStats.Text = $"{activeCount}/{totalAvailable} tính năng đang kích hoạt";
        }

        private void ApplyFilter()
        {
            if (IcFeatures == null || CboFilter == null || TxtSearchFeature == null) return;

            string keyword = TxtSearchFeature.Text.Trim();
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(keyword)
                ? Visibility.Visible
                : Visibility.Collapsed;

            string filterTag = (CboFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";

            IEnumerable<FeatureItem> query = _allFeatures;

            if (filterTag == "enabled")
                query = query.Where(f => f.IsAvailable && f.IsEnabled);
            else if (filterTag == "upcoming")
                query = query.Where(f => !f.IsAvailable);

            if (!string.IsNullOrEmpty(keyword))
            {
                query = query.Where(f =>
                    f.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    f.Subtitle.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    f.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }

            var filtered = query.ToList();
            IcFeatures.ItemsSource = filtered;
            TxtEmptyState.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
