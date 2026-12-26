using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FbAutoPoster.Models;
using FbAutoPoster.Services;

namespace FbAutoPoster.Views
{
    public partial class YouTubeVisitView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly YouTubePlaywrightService _ytService = new();

        private readonly ObservableCollection<YouTubeChannelIdentity> _channels = new();
        private readonly ObservableCollection<YouTubeSubscriptionItem> _allTargets = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoading;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public int LastVisitedCount { get; private set; }
        public int LastTotalLikes { get; private set; }
        public event Action<bool>? BusyStateChanged;
        public event Action<YouTubeChannelIdentity?>? SelectedChannelChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public YouTubeChannelIdentity? GetSelectedChannel() => CboChannel.SelectedItem as YouTubeChannelIdentity;

        public YouTubeVisitView()
        {
            InitializeComponent();
            CboChannel.ItemsSource = _channels;
            DgTargets.ItemsSource = _allTargets;

            LoadData();
            AppendLog("Ghé thăm & Like YouTube sẵn sàng. Bấm 'Quét danh sách' hoặc 'GHÉ THĂM & LIKE' để tự quét và Like video mới nhất.");
        }

        public (int SelectedCount, int TotalCount) GetSummaryStats()
            => (_allTargets.Count(x => x.IsSelected), _allTargets.Count);

        public void ReloadWorkspaceData()
        {
            SaveCurrentConfig();
            LoadChannelsOnly();
        }

        public void AppendExternalLog(string msg) => AppendLog(msg);

        public void CancelRunningOperation()
        {
            _execController?.Resume();
            _cts?.Cancel();
        }

        private void LoadChannelsOnly()
        {
            _isLoading = true;
            try
            {
                string? prevId = GetSelectedChannel()?.Id;
                var ws = _storage.LoadYouTubeWorkspace();
                _channels.Clear();
                foreach (var c in ws.Channels) _channels.Add(c);
                CboChannel.SelectedItem = _channels.FirstOrDefault(x => x.Id == prevId) ?? _channels.FirstOrDefault();
            }
            finally { _isLoading = false; }
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void LoadData()
        {
            _isLoading = true;
            try
            {
                var ws = _storage.LoadYouTubeWorkspace();
                var cfg = _storage.LoadYouTubeVisitConfig();

                _channels.Clear();
                foreach (var c in ws.Channels) _channels.Add(c);
                CboChannel.SelectedItem = _channels.FirstOrDefault(x => x.Id == cfg.SelectedChannelId) ?? _channels.FirstOrDefault();

                _allTargets.Clear();
                var initialList = cfg.Targets.Count > 0
                    ? cfg.Targets
                    : ws.GetSubscriptionsForChannel(GetSelectedChannel()?.Id);
                foreach (var t in initialList)
                {
                    _allTargets.Add(new YouTubeSubscriptionItem
                    {
                        ChannelId = t.ChannelId,
                        ChannelName = t.ChannelName,
                        ChannelUrl = t.ChannelUrl,
                        SourceLabel = string.IsNullOrWhiteSpace(t.SourceLabel) ? "Đã đăng ký" : t.SourceLabel,
                        IsSelected = t.IsSelected || cfg.Targets.Count == 0,
                        StatusText = "Sẵn sàng"
                    });
                }

                ChkSourceNotif.IsChecked = cfg.IncludeNotifications;
                ChkSourceSubs.IsChecked = cfg.IncludeSubscriptions;
                TxtLikesPerChannel.Text = cfg.LikesPerChannel.ToString();
                TxtMaxPerSource.Text = cfg.MaxChannelsPerSource.ToString();
                TxtMinWatch.Text = cfg.MinWatchSeconds.ToString();
                TxtMaxWatch.Text = cfg.MaxWatchSeconds.ToString();
                TxtMinDelay.Text = cfg.MinChannelDelaySeconds.ToString();
                TxtMaxDelay.Text = cfg.MaxChannelDelaySeconds.ToString();
                SelectComboByTag(CboBrowser, string.IsNullOrWhiteSpace(cfg.PreferredBrowserChannel) ? ws.PreferredBrowserChannel : cfg.PreferredBrowserChannel);

                ApplyFilter();
                UpdateSelectionSummary();
            }
            finally { _isLoading = false; }
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void SaveCurrentConfig()
        {
            int likes = ParseIntOrDefault(TxtLikesPerChannel.Text, 2, 1);
            int maxSrc = ParseIntOrDefault(TxtMaxPerSource.Text, 20, 1);
            int minW = ParseIntOrDefault(TxtMinWatch.Text, 15, 5);
            int maxW = Math.Max(minW, ParseIntOrDefault(TxtMaxWatch.Text, 30, minW));
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 8, 2);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 16, minD));

            var cfg = new YouTubeVisitConfig
            {
                SelectedChannelId = GetSelectedChannel()?.Id ?? string.Empty,
                IncludeNotifications = ChkSourceNotif.IsChecked == true,
                IncludeSubscriptions = ChkSourceSubs.IsChecked == true,
                LikesPerChannel = likes,
                MaxChannelsPerSource = maxSrc,
                MinWatchSeconds = minW,
                MaxWatchSeconds = maxW,
                MinChannelDelaySeconds = minD,
                MaxChannelDelaySeconds = maxD,
                PreferredBrowserChannel = GetComboTag(CboBrowser, "chrome"),
                Targets = _allTargets.ToList()
            };
            _storage.SaveYouTubeVisitConfig(cfg);
        }

        private void CboChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private IEnumerable<YouTubeSubscriptionItem> GetVisibleTargets()
            => DgTargets.ItemsSource as IEnumerable<YouTubeSubscriptionItem> ?? _allTargets;

        private void ApplyFilter()
        {
            if (DgTargets == null || TxtSearch == null || CboSourceFilter == null) return;
            string kw = TxtSearch.Text.Trim();
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(kw) ? Visibility.Visible : Visibility.Collapsed;
            string src = GetComboTag(CboSourceFilter, "all");

            IEnumerable<YouTubeSubscriptionItem> q = _allTargets;
            if (!string.IsNullOrEmpty(kw))
            {
                q = q.Where(x => x.ChannelName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                                 x.ChannelUrl.Contains(kw, StringComparison.OrdinalIgnoreCase));
            }
            if (src != "all")
                q = q.Where(x => x.SourceLabel.Contains(src, StringComparison.OrdinalIgnoreCase));

            DgTargets.ItemsSource = q.ToList();
        }

        private void UpdateSelectionSummary()
            => TxtSelectionSummary.Text = $"Đã chọn: {_allTargets.Count(x => x.IsSelected)}/{_allTargets.Count} kênh";

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void CboSourceFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();
        private void RowSelection_Click(object sender, RoutedEventArgs e) => UpdateSelectionSummary();

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetVisibleTargets()) item.IsSelected = true;
            UpdateSelectionSummary();
        }

        private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _allTargets) item.IsSelected = false;
            UpdateSelectionSummary();
        }

        private void BtnAddManual_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new AddItemDialog(
                "Thêm kênh YouTube thủ công",
                "Tên kênh hiển thị:",
                "URL kênh YouTube (vd: https://www.youtube.com/@tenkenh):",
                "https://www.youtube.com/@")
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() != true) return;
            string url = dlg.ItemUrl.Trim();
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                url = "https://www.youtube.com/" + url.TrimStart('/');

            if (_allTargets.Any(x => x.ChannelUrl.Equals(url, StringComparison.OrdinalIgnoreCase)))
                return;

            _allTargets.Insert(0, new YouTubeSubscriptionItem
            {
                ChannelId = $"manual_{Math.Abs(url.GetHashCode())}",
                ChannelName = dlg.ItemName.Trim(),
                ChannelUrl = url,
                SourceLabel = "Thủ công",
                IsSelected = true,
                StatusText = "Sẵn sàng"
            });
            SaveCurrentConfig();
            ApplyFilter();
            UpdateSelectionSummary();
        }

        private void BtnClearList_Click(object sender, RoutedEventArgs e)
        {
            _allTargets.Clear();
            SaveCurrentConfig();
            ApplyFilter();
            UpdateSelectionSummary();
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình ghé thăm & Like YouTube.");
        }

        private YouTubeVisitScanOptions? BuildScanOptions()
        {
            bool incNotif = ChkSourceNotif.IsChecked == true;
            bool incSubs = ChkSourceSubs.IsChecked == true;
            if (!incNotif && !incSubs)
            {
                MessageBox.Show("Vui lòng chọn ít nhất 1 nguồn quét.", "Chưa chọn nguồn");
                return null;
            }
            return new YouTubeVisitScanOptions
            {
                BrowserChannel = GetComboTag(CboBrowser, "chrome"),
                IncludeNotifications = incNotif,
                IncludeSubscriptions = incSubs,
                MaxChannelsPerSource = ParseIntOrDefault(TxtMaxPerSource.Text, 20, 1)
            };
        }

        private async void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            var channel = GetSelectedChannel();
            if (channel == null) { MessageBox.Show("Vui lòng chọn kênh YouTube.", "Thiếu thông tin"); return; }
            var scanOpts = BuildScanOptions();
            if (scanOpts == null) return;

            SaveCurrentConfig();
            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                ProgressTracker.UpdateFromSnapshot(new TaskProgressSnapshot { IsRunning = true, IsIndeterminate = true, Message = "Đang quét kênh tương tác & đã đăng ký trên YouTube..." });
                var scanned = await _ytService.ScanYouTubeContactsAsync(channel, scanOpts, AppendLog, _cts.Token);
                MergeScanned(scanned);
                SaveCurrentConfig();
                ApplyFilter();
                UpdateSelectionSummary();
                ProgressTracker.SetCompleted($"Đã quét được {scanned.Count} kênh YouTube.", scanned.Count, scanned.Count);
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã hủy quét danh sách.");
                AppendLog("=== ĐÃ HỦY QUÉT ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI QUÉT: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi quét YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { SetBusyState(false); }
        }

        private void MergeScanned(List<YouTubeSubscriptionItem> scanned)
        {
            var manuals = _allTargets.Where(x => x.SourceLabel.Equals("Thủ công", StringComparison.OrdinalIgnoreCase)).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _allTargets.Clear();
            foreach (var s in scanned) if (seen.Add(s.ChannelUrl)) _allTargets.Add(s);
            foreach (var m in manuals) if (seen.Add(m.ChannelUrl)) _allTargets.Add(m);
        }

        private async void BtnStartVisit_Click(object sender, RoutedEventArgs e)
        {
            var channel = GetSelectedChannel();
            if (channel == null) { MessageBox.Show("Vui lòng chọn kênh YouTube.", "Thiếu thông tin"); return; }

            var selected = _allTargets.Where(x => x.IsSelected).ToList();
            YouTubeVisitScanOptions? autoScan = null;
            if (selected.Count == 0)
            {
                if (_allTargets.Count > 0)
                {
                    MessageBox.Show("Hãy tích chọn ít nhất 1 kênh trong bảng.", "Chưa chọn kênh");
                    return;
                }
                autoScan = BuildScanOptions();
                if (autoScan == null) return;
            }

            SaveCurrentConfig();
            int likes = ParseIntOrDefault(TxtLikesPerChannel.Text, 2, 1);
            int minW = ParseIntOrDefault(TxtMinWatch.Text, 15, 5);
            int maxW = Math.Max(minW, ParseIntOrDefault(TxtMaxWatch.Text, 30, minW));
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 8, 2);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 16, minD));
            bool dryRun = ChkDryRun.IsChecked == true;

            _execController = new TaskExecutionController();
            _execController.ProgressChanged += snap =>
            {
                ProgressTracker.UpdateFromSnapshot(snap);
                ProgressChanged?.Invoke(snap);
            };
            _execController.PauseStateChanged += paused => UpdatePauseButtonVisual(paused);

            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                if (autoScan != null)
                {
                    _execController.ReportProgress(0, 0, "Danh sách trống — đang quét kênh YouTube...", isIndeterminate: true);
                    var scanned = await _ytService.ScanYouTubeContactsAsync(channel, autoScan, AppendLog, _cts.Token);
                    MergeScanned(scanned);
                    SaveCurrentConfig();
                    ApplyFilter();
                    UpdateSelectionSummary();
                    selected = _allTargets.Where(x => x.IsSelected).ToList();
                    if (selected.Count == 0) return;
                }

                var runOpts = new YouTubeVisitRunOptions
                {
                    BrowserChannel = GetComboTag(CboBrowser, "chrome"),
                    LikesPerChannel = likes,
                    MinWatchSeconds = minW,
                    MaxWatchSeconds = maxW,
                    MinChannelDelaySeconds = minD,
                    MaxChannelDelaySeconds = maxD,
                    DryRun = dryRun
                };

                AppendLog($"=== BẮT ĐẦU GHÉ THĂM & LIKE YOUTUBE {(dryRun ? "(DRY RUN) " : "")}| {selected.Count} kênh | {likes} video/kênh ===");
                var (visited, totalLikes) = await _ytService.VisitChannelsAndLikeAsync(channel, selected, runOpts, AppendLog, _cts.Token, _execController);
                LastVisitedCount = visited;
                LastTotalLikes = totalLikes;
                ProgressTracker.SetCompleted($"Hoàn tất: ghé {visited}/{selected.Count} kênh • {totalLikes} Like.", selected.Count, selected.Count);
                AppendLog($"=== HOÀN TẤT: Đã ghé {visited}/{selected.Count} kênh | Tổng lượt Like: {totalLikes} ===");
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã dừng ghé thăm & Like YouTube.");
                AppendLog("=== ĐÃ DỪNG GHÉ THĂM & LIKE YOUTUBE ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi ghé thăm YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
            }
        }

        private void BtnPauseVisit_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng..." : "▶ Tiếp tục...");
        }

        private void BtnStopVisit_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                BtnPauseVisit.Content = isPaused ? "▶ Tiếp tục" : "⏸ Tạm dừng";
                string hex = isPaused ? "#2563EB" : "#D97706";
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                BtnPauseVisit.Background = br;
                BtnPauseVisit.BorderBrush = br;
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartVisit.IsEnabled = !isBusy;
            BtnScan.IsEnabled = !isBusy;
            BtnPauseVisit.IsEnabled = isBusy && _execController != null;
            BtnStopVisit.IsEnabled = isBusy;
            if (!isBusy) UpdatePauseButtonVisual(false);
            BusyStateChanged?.Invoke(isBusy);
        }

        private static string GetComboTag(ComboBox cbo, string fallback)
            => (cbo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;

        private static void SelectComboByTag(ComboBox cbo, string tag)
        {
            foreach (ComboBoxItem item in cbo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    cbo.SelectedItem = item;
                    return;
                }
            }
        }

        private static int ParseIntOrDefault(string text, int fallback, int minValue)
            => int.TryParse(text, out int v) && v >= minValue ? v : fallback;

        private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

        private void AppendLog(string message)
        {
            Dispatcher.Invoke(() =>
            {
                TxtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
                TxtLog.ScrollToEnd();
            });
        }
    }
}
