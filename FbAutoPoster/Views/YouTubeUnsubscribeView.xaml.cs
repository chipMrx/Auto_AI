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
    public partial class YouTubeUnsubscribeView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly YouTubePlaywrightService _ytService = new();

        private readonly ObservableCollection<YouTubeChannelIdentity> _channels = new();
        private readonly ObservableCollection<YouTubeSubscriptionItem> _allSubs = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoading;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public int LastUnsubscribedCount { get; private set; }
        public event Action<bool>? BusyStateChanged;
        public event Action<YouTubeChannelIdentity?>? SelectedChannelChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public YouTubeChannelIdentity? GetSelectedChannel() => CboChannel.SelectedItem as YouTubeChannelIdentity;

        public YouTubeUnsubscribeView()
        {
            InitializeComponent();
            CboChannel.ItemsSource = _channels;
            DgChannels.ItemsSource = _allSubs;

            LoadData();
            AppendLog("Hủy đăng ký YouTube sẵn sàng. Hãy bấm 'Đồng bộ kênh' trên thanh trên cùng (nếu chưa có danh sách), lọc chọn kênh cần hủy rồi bấm 'HỦY ĐĂNG KÝ'.");
        }

        public (int SelectedCount, int TotalCount) GetSummaryStats()
            => (_allSubs.Count(x => x.IsSelected), _allSubs.Count);

        public void ReloadWorkspaceData()
        {
            SaveCurrentConfig();
            LoadData();
        }

        public void AppendExternalLog(string msg) => AppendLog(msg);

        public void CancelRunningOperation()
        {
            _execController?.Resume();
            _cts?.Cancel();
        }

        private void LoadData()
        {
            _isLoading = true;
            try
            {
                var ws = _storage.LoadYouTubeWorkspace();
                var cfg = _storage.LoadYouTubeUnsubscribeConfig();

                string? prevId = GetSelectedChannel()?.Id;
                var prevSelected = new HashSet<string>(_allSubs.Where(x => x.IsSelected).Select(x => x.ChannelUrl), StringComparer.OrdinalIgnoreCase);

                _channels.Clear();
                foreach (var c in ws.Channels) _channels.Add(c);

                var selected = _channels.FirstOrDefault(x => x.Id == (prevId ?? cfg.SelectedChannelId))
                               ?? _channels.FirstOrDefault(x => x.Id == cfg.SelectedChannelId)
                               ?? _channels.FirstOrDefault();
                if (selected != null) CboChannel.SelectedItem = selected;

                bool keepSel = string.Equals(prevId, selected?.Id, StringComparison.OrdinalIgnoreCase);
                LoadSubsForChannel(ws, selected?.Id, keepSel ? prevSelected : null);

                TxtExcludes.Text = cfg.ExcludeNamesText;
                TxtMinDelay.Text = cfg.MinDelaySeconds.ToString();
                TxtMaxDelay.Text = cfg.MaxDelaySeconds.ToString();
                ChkRemoveAfter.IsChecked = cfg.RemoveFromSavedListAfterUnsubscribe;
                SelectComboByTag(CboBrowser, string.IsNullOrWhiteSpace(cfg.PreferredBrowserChannel) ? ws.PreferredBrowserChannel : cfg.PreferredBrowserChannel);
            }
            finally { _isLoading = false; }
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void LoadSubsForChannel(YouTubeWorkspaceData ws, string? channelId, HashSet<string>? selectedUrls = null)
        {
            _allSubs.Clear();
            foreach (var s in ws.GetSubscriptionsForChannel(channelId))
            {
                _allSubs.Add(new YouTubeSubscriptionItem
                {
                    ChannelId = s.ChannelId,
                    ChannelName = s.ChannelName,
                    ChannelUrl = s.ChannelUrl,
                    SourceLabel = s.SourceLabel,
                    IsSelected = selectedUrls != null && selectedUrls.Contains(s.ChannelUrl),
                    StatusText = string.Empty
                });
            }
            ApplyFilter();
        }

        private void CboChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            SaveCurrentConfig();
            var ch = GetSelectedChannel();
            LoadSubsForChannel(_storage.LoadYouTubeWorkspace(), ch?.Id);
            SelectedChannelChanged?.Invoke(ch);
        }

        private void SaveCurrentConfig()
        {
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 3, 1);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 7, minD));
            var cfg = new YouTubeUnsubscribeConfig
            {
                SelectedChannelId = GetSelectedChannel()?.Id ?? string.Empty,
                ExcludeNamesText = TxtExcludes.Text,
                MinDelaySeconds = minD,
                MaxDelaySeconds = maxD,
                RemoveFromSavedListAfterUnsubscribe = ChkRemoveAfter.IsChecked == true,
                PreferredBrowserChannel = GetComboTag(CboBrowser, "chrome")
            };
            _storage.SaveYouTubeUnsubscribeConfig(cfg);
        }

        private IReadOnlyList<YouTubeSubscriptionItem> GetFiltered()
        {
            string rawKw = TxtFilterKeyword?.Text.Trim() ?? string.Empty;
            string mode = GetComboTag(CboFilterMode, "all");

            IEnumerable<YouTubeSubscriptionItem> q = _allSubs;
            if (mode == "selected") q = q.Where(x => x.IsSelected);
            else if (mode == "unselected") q = q.Where(x => !x.IsSelected);

            if (!string.IsNullOrEmpty(rawKw))
            {
                var terms = rawKw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (terms.Length > 0)
                {
                    q = q.Where(x => terms.Any(t =>
                        x.ChannelName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        x.ChannelId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        x.ChannelUrl.Contains(t, StringComparison.OrdinalIgnoreCase)));
                }
            }
            return q.ToList();
        }

        private void ApplyFilter()
        {
            if (DgChannels == null || TxtFilterKeyword == null || TxtFilterPlaceholder == null) return;
            TxtFilterPlaceholder.Visibility = string.IsNullOrEmpty(TxtFilterKeyword.Text) ? Visibility.Visible : Visibility.Collapsed;
            var filtered = GetFiltered();
            DgChannels.ItemsSource = filtered;
            TxtFilterSummary.Text = $"Đang hiển thị: {filtered.Count}/{_allSubs.Count} kênh  •  Đã chọn hủy: {_allSubs.Count(x => x.IsSelected)} kênh";
        }

        private void TxtFilterKeyword_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
        private void CboFilterMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();
        private void RowSelection_Click(object sender, RoutedEventArgs e) => ApplyFilter();

        private void BtnSelectVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetFiltered()) item.IsSelected = true;
            ApplyFilter();
        }

        private void BtnDeselectVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetFiltered()) item.IsSelected = false;
            ApplyFilter();
        }

        private void BtnInvertVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetFiltered()) item.IsSelected = !item.IsSelected;
            ApplyFilter();
        }

        private void BtnClearAllSelection_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _allSubs) item.IsSelected = false;
            ApplyFilter();
        }

        private void BtnReload_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            LoadData();
            AppendLog($"Đã nạp lại {_allSubs.Count} kênh đã đăng ký.");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình hủy đăng ký YouTube.");
        }

        private async void BtnStartUnsub_Click(object sender, RoutedEventArgs e)
        {
            var channel = GetSelectedChannel();
            var selected = _allSubs.Where(x => x.IsSelected).ToList();
            if (channel == null) { MessageBox.Show("Vui lòng chọn kênh YouTube.", "Thiếu thông tin"); return; }
            if (selected.Count == 0) { MessageBox.Show("Vui lòng chọn ít nhất 1 kênh để hủy đăng ký.", "Chưa chọn kênh"); return; }

            bool dryRun = ChkDryRun.IsChecked == true;
            bool removeAfter = ChkRemoveAfter.IsChecked == true;
            if (!dryRun)
            {
                var confirm = MessageBox.Show(
                    $"Bạn chắc chắn muốn HỦY ĐĂNG KÝ {selected.Count} kênh YouTube dưới kênh '{channel.DisplayName}'?",
                    "Xác nhận hủy đăng ký hàng loạt",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            SaveCurrentConfig();
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 3, 1);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 7, minD));
            var excludes = (TxtExcludes.Text ?? string.Empty).Replace("\r\n", "\n").Split('\n')
                .Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();

            foreach (var item in selected) item.StatusText = string.Empty;
            LastUnsubscribedCount = 0;
            var unsubbedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var opts = new YouTubeUnsubscribeRunOptions
            {
                BrowserChannel = GetComboTag(CboBrowser, "chrome"),
                ExcludeNames = excludes,
                MinDelaySeconds = minD,
                MaxDelaySeconds = maxD,
                DryRun = dryRun
            };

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
                AppendLog($"=== BẮT ĐẦU HỦY ĐĂNG KÝ YOUTUBE {(dryRun ? "(DRY RUN) " : "")}| {selected.Count} kênh | Ngoại lệ: {excludes.Count} ===");
                await _ytService.UnsubscribeChannelsAsync(
                    channel,
                    selected,
                    opts,
                    (item, ok) =>
                    {
                        if (ok)
                        {
                            LastUnsubscribedCount++;
                            unsubbedUrls.Add(item.ChannelUrl);
                            Dispatcher.Invoke(() => item.IsSelected = false);
                        }
                    },
                    AppendLog,
                    _cts.Token,
                    _execController);

                if (!dryRun && removeAfter && unsubbedUrls.Count > 0)
                    RemoveUnsubscribedFromWorkspace(channel.Id, unsubbedUrls);

                ProgressTracker.SetCompleted($"Hoàn tất: đã hủy {LastUnsubscribedCount}/{selected.Count} kênh.", selected.Count, selected.Count);
                AppendLog($"=== HOÀN TẤT: Đã hủy đăng ký {LastUnsubscribedCount}/{selected.Count} kênh ===");
            }
            catch (OperationCanceledException)
            {
                if (!dryRun && removeAfter && unsubbedUrls.Count > 0)
                    RemoveUnsubscribedFromWorkspace(channel.Id, unsubbedUrls);
                ProgressTracker.SetStopped($"Đã dừng (đã hủy {LastUnsubscribedCount} kênh).");
                AppendLog($"=== ĐÃ DỪNG (Đã hủy trước khi dừng: {LastUnsubscribedCount} kênh) ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi hủy đăng ký YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
                Dispatcher.Invoke(ApplyFilter);
            }
        }

        private void RemoveUnsubscribedFromWorkspace(string channelId, HashSet<string> removedUrls)
        {
            try
            {
                var ws = _storage.LoadYouTubeWorkspace();
                var current = ws.GetSubscriptionsForChannel(channelId);
                var remaining = current.Where(x => !removedUrls.Contains(x.ChannelUrl)).ToList();
                int removed = current.Count - remaining.Count;
                if (removed > 0)
                {
                    ws.SetSubscriptionsForChannel(channelId, remaining);
                    _storage.SaveYouTubeWorkspace(ws);
                    Dispatcher.Invoke(() =>
                    {
                        foreach (var it in _allSubs.Where(x => removedUrls.Contains(x.ChannelUrl)).ToList())
                            _allSubs.Remove(it);
                        ApplyFilter();
                    });
                    AppendLog($"Đã tự gỡ {removed} kênh vừa hủy khỏi danh sách đã lưu.");
                }
            }
            catch { }
        }

        private void BtnPauseUnsub_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng..." : "▶ Tiếp tục...");
        }

        private void BtnStopUnsub_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                BtnPauseUnsub.Content = isPaused ? "▶ Tiếp tục" : "⏸ Tạm dừng";
                string hex = isPaused ? "#2563EB" : "#D97706";
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                BtnPauseUnsub.Background = br;
                BtnPauseUnsub.BorderBrush = br;
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartUnsub.IsEnabled = !isBusy;
            BtnPauseUnsub.IsEnabled = isBusy;
            BtnStopUnsub.IsEnabled = isBusy;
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
