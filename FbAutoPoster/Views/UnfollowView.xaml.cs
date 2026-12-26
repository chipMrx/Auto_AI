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
    public partial class UnfollowView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();

        private readonly ObservableCollection<PostingIdentity> _identities = new();
        private readonly ObservableCollection<string> _processedItems = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoadingData;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public int LastUnfollowedCount { get; private set; }
        public event Action<bool>? BusyStateChanged;
        public event Action<PostingIdentity?>? SelectedIdentityChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public PostingIdentity? GetSelectedIdentity() => CboIdentity.SelectedItem as PostingIdentity;

        public UnfollowView()
        {
            InitializeComponent();

            CboIdentity.ItemsSource = _identities;
            LstProcessed.ItemsSource = _processedItems;

            LoadData();
            AppendLog("Tính năng Unfollow sẵn sàng. Chọn tư cách (Cá nhân hoặc Fanpage) rồi bấm 'BẮT ĐẦU UNFOLLOW TOÀN BỘ'.");
        }

        public void CancelRunningOperation()
        {
            _execController?.Resume();
            _cts?.Cancel();
        }

        public void ReloadWorkspaceData()
        {
            SaveCurrentConfig();
            LoadData();
        }

        public void AppendExternalLog(string message) => AppendLog(message);

        private void LoadData()
        {
            _isLoadingData = true;
            try
            {
                var workspace = _storage.LoadWorkspace();
                var config = _storage.LoadUnfollowConfig();

                _identities.Clear();
                foreach (var id in workspace.Identities)
                    _identities.Add(id);

                var selected = _identities.FirstOrDefault(x => x.Id == config.SelectedIdentityId)
                               ?? _identities.FirstOrDefault();
                if (selected != null)
                    CboIdentity.SelectedItem = selected;

                TxtMaxCount.Text = config.MaxUnfollowCount.ToString();
                TxtMinDelay.Text = config.MinDelaySeconds.ToString();
                TxtMaxDelay.Text = config.MaxDelaySeconds.ToString();
                TxtExcludeNames.Text = config.ExcludeNamesText;

                SelectBrowserCombo(string.IsNullOrWhiteSpace(config.PreferredBrowserChannel)
                    ? workspace.PreferredBrowserChannel
                    : config.PreferredBrowserChannel);
            }
            finally
            {
                _isLoadingData = false;
            }

            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void CboIdentity_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingData) return;
            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void SaveCurrentConfig()
        {
            int maxCount = ParseIntOrDefault(TxtMaxCount.Text, 0, 0);
            int minDelay = ParseIntOrDefault(TxtMinDelay.Text, 2, 1);
            int maxDelay = Math.Max(minDelay, ParseIntOrDefault(TxtMaxDelay.Text, 5, minDelay));

            var config = new UnfollowConfig
            {
                SelectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id ?? string.Empty,
                MaxUnfollowCount = maxCount,
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                ExcludeNamesText = TxtExcludeNames.Text,
                PreferredBrowserChannel = GetSelectedBrowserChannel()
            };

            _storage.SaveUnfollowConfig(config);
        }

        private List<string> ParseExcludeNames()
        {
            return (TxtExcludeNames.Text ?? string.Empty)
                .Replace("\r\n", "\n")
                .Split('\n')
                .Select(x => x.Trim())
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();
        }

        private void BtnReload_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            LoadData();
            AppendLog($"Đã nạp lại {_identities.Count} tư cách từ dữ liệu đã lưu.");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình Unfollow.");
        }

        private async void BtnStartUnfollow_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách (Cá nhân hoặc Fanpage) cần unfollow.", "Thiếu thông tin");
                return;
            }

            int maxCount = ParseIntOrDefault(TxtMaxCount.Text, 0, 0);
            int minDelay = ParseIntOrDefault(TxtMinDelay.Text, 2, 1);
            int maxDelay = Math.Max(minDelay, ParseIntOrDefault(TxtMaxDelay.Text, 5, minDelay));
            bool dryRun = ChkDryRun.IsChecked == true;
            var excludes = ParseExcludeNames();

            if (!dryRun)
            {
                string limitDesc = maxCount > 0 ? $"tối đa {maxCount} tài khoản" : "TOÀN BỘ danh sách đang theo dõi";
                var confirm = MessageBox.Show(
                    $"Bạn chắc chắn muốn bỏ theo dõi {limitDesc} của '{identity.DisplayName}'?",
                    "Xác nhận Unfollow",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes) return;
            }

            SaveCurrentConfig();

            _processedItems.Clear();
            LastUnfollowedCount = 0;
            TxtUnfollowedCount.Text = "0";
            TxtSkippedCount.Text = "0";
            TxtFailedCount.Text = "0";
            TxtLiveStatus.Text = "Đang khởi động trình duyệt...";

            var options = new UnfollowRunOptions
            {
                BrowserChannel = GetSelectedBrowserChannel(),
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                MaxUnfollowCount = maxCount,
                DryRun = dryRun,
                ExcludeNames = excludes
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
                AppendLog($"=== BẮT ĐẦU UNFOLLOW {(dryRun ? "(DRY RUN) " : "")}| Tư cách: {identity.DisplayName} | Giới hạn: {(maxCount > 0 ? maxCount.ToString() : "Toàn bộ")} | Ngoại lệ: {excludes.Count} ===");
                await _fbService.UnfollowAllFollowingAsync(identity, options, UpdateProgress, AppendLog, _cts.Token, _execController);
                ProgressTracker.SetCompleted($"Hoàn tất Unfollow ({LastUnfollowedCount} mục).", LastUnfollowedCount, maxCount > 0 ? maxCount : LastUnfollowedCount);
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped($"Đã dừng (đã xử lý {LastUnfollowedCount} mục).");
                AppendLog("=== ĐÃ DỪNG UNFOLLOW THEO YÊU CẦU NGƯỜI DÙNG ===");
                Dispatcher.Invoke(() => TxtLiveStatus.Text = "Đã dừng theo yêu cầu người dùng.");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                Dispatcher.Invoke(() => TxtLiveStatus.Text = $"Lỗi: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi khi Unfollow", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
            }
        }

        private void UpdateProgress(UnfollowProgress progress)
        {
            Dispatcher.Invoke(() =>
            {
                LastUnfollowedCount = progress.UnfollowedCount;
                TxtUnfollowedCount.Text = progress.UnfollowedCount.ToString();
                TxtSkippedCount.Text = progress.SkippedCount.ToString();
                TxtFailedCount.Text = progress.FailedCount.ToString();
                TxtLiveStatus.Text = progress.StatusMessage;

                if (!string.IsNullOrWhiteSpace(progress.LastProcessedName))
                {
                    _processedItems.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {progress.LastProcessedName}");
                    if (_processedItems.Count > 500)
                        _processedItems.RemoveAt(_processedItems.Count - 1);
                }
            });
        }

        private void BtnPauseUnfollow_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng Unfollow..." : "▶ Tiếp tục Unfollow...");
        }

        private void BtnStopUnfollow_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng Unfollow...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                if (isPaused)
                {
                    BtnPauseUnfollow.Content = "▶ Tiếp tục";
                    BtnPauseUnfollow.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                    BtnPauseUnfollow.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                }
                else
                {
                    BtnPauseUnfollow.Content = "⏸ Tạm dừng";
                    BtnPauseUnfollow.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                    BtnPauseUnfollow.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                }
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartUnfollow.IsEnabled = !isBusy;
            BtnPauseUnfollow.IsEnabled = isBusy;
            BtnStopUnfollow.IsEnabled = isBusy;
            if (!isBusy) UpdatePauseButtonVisual(false);
            BusyStateChanged?.Invoke(isBusy);
        }

        private string GetSelectedBrowserChannel()
            => (CboBrowser.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "chrome";

        private void SelectBrowserCombo(string channel)
        {
            foreach (ComboBoxItem item in CboBrowser.Items)
            {
                if (string.Equals(item.Tag?.ToString(), channel, StringComparison.OrdinalIgnoreCase))
                {
                    CboBrowser.SelectedItem = item;
                    return;
                }
            }
        }

        private static int ParseIntOrDefault(string text, int fallback, int minValue)
            => int.TryParse(text, out int val) && val >= minValue ? val : fallback;

        private void BtnClearProcessed_Click(object sender, RoutedEventArgs e) => _processedItems.Clear();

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
