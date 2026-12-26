using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using Microsoft.Win32;

namespace FbAutoPoster.Views
{
    public partial class YouTubeUploadView : UserControl
    {
        private static readonly HashSet<string> SupportedVideoExts =
            new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".mkv", ".webm", ".avi" };

        private readonly StorageService _storage = new();
        private readonly YouTubePlaywrightService _ytService = new();

        private readonly ObservableCollection<YouTubeChannelIdentity> _channels = new();
        private readonly ObservableCollection<YouTubeUploadVideoItem> _videos = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoading;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public event Action<bool>? BusyStateChanged;
        public event Action<YouTubeChannelIdentity?>? SelectedChannelChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public YouTubeChannelIdentity? GetSelectedChannel() => CboChannel.SelectedItem as YouTubeChannelIdentity;

        public YouTubeUploadView()
        {
            InitializeComponent();
            CboChannel.ItemsSource = _channels;
            DgVideos.ItemsSource = _videos;

            LoadData();
            AppendLog("Auto Upload YouTube sẵn sàng. Chọn video, điền mô tả/chế độ hiển thị rồi bấm 'BẮT ĐẦU UPLOAD'.");
        }

        public (int SelectedCount, int TotalCount) GetSummaryStats()
            => (_videos.Count(v => v.IsSelected), _videos.Count);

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
                var cfg = _storage.LoadYouTubeUploadConfig();

                _channels.Clear();
                foreach (var c in ws.Channels) _channels.Add(c);
                CboChannel.SelectedItem = _channels.FirstOrDefault(x => x.Id == cfg.SelectedChannelId) ?? _channels.FirstOrDefault();

                _videos.Clear();
                foreach (var v in cfg.Videos.Where(x => File.Exists(x.FilePath)))
                {
                    _videos.Add(new YouTubeUploadVideoItem
                    {
                        FilePath = v.FilePath,
                        Title = string.IsNullOrWhiteSpace(v.Title) ? Path.GetFileNameWithoutExtension(v.FilePath) : v.Title,
                        IsSelected = v.IsSelected,
                        StatusText = "Chờ đăng"
                    });
                }

                TxtDescription.Text = cfg.Description;
                TxtTags.Text = cfg.Tags;
                TxtThumbnail.Text = cfg.ThumbnailPath;
                ChkIsShorts.IsChecked = cfg.IsShorts;
                ChkMadeForKids.IsChecked = cfg.MadeForKids;
                TxtMinDelay.Text = cfg.MinDelaySeconds.ToString();
                TxtMaxDelay.Text = cfg.MaxDelaySeconds.ToString();
                SelectComboByTag(CboVisibility, cfg.Visibility);
                SelectComboByTag(CboBrowser, string.IsNullOrWhiteSpace(cfg.PreferredBrowserChannel) ? ws.PreferredBrowserChannel : cfg.PreferredBrowserChannel);
                UpdateVideoSummary();
            }
            finally { _isLoading = false; }
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void SaveCurrentConfig()
        {
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 30, 5);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 60, minD));
            var cfg = new YouTubeUploadConfig
            {
                SelectedChannelId = GetSelectedChannel()?.Id ?? string.Empty,
                Description = TxtDescription.Text,
                Tags = TxtTags.Text,
                ThumbnailPath = TxtThumbnail.Text,
                IsShorts = ChkIsShorts.IsChecked == true,
                MadeForKids = ChkMadeForKids.IsChecked == true,
                Visibility = GetComboTag(CboVisibility, "private"),
                MinDelaySeconds = minD,
                MaxDelaySeconds = maxD,
                PreferredBrowserChannel = GetComboTag(CboBrowser, "chrome"),
                Videos = _videos.ToList()
            };
            _storage.SaveYouTubeUploadConfig(cfg);
        }

        private void CboChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void BtnAddVideos_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Chọn video để tải lên YouTube",
                Multiselect = true,
                Filter = "Video (*.mp4;*.mov;*.mkv;*.webm;*.avi)|*.mp4;*.mov;*.mkv;*.webm;*.avi|Tất cả (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            int added = 0;
            foreach (var path in dlg.FileNames)
            {
                if (_videos.All(x => !x.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
                {
                    _videos.Add(new YouTubeUploadVideoItem
                    {
                        FilePath = path,
                        Title = Path.GetFileNameWithoutExtension(path),
                        IsSelected = true,
                        StatusText = "Chờ đăng"
                    });
                    added++;
                }
            }
            SaveCurrentConfig();
            UpdateVideoSummary();
            AppendLog($"Đã thêm {added} video vào danh sách upload.");
        }

        private void BtnPickVideoFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Chọn thư mục chứa các file video" };
            if (dlg.ShowDialog() != true) return;

            var files = Directory.GetFiles(dlg.FolderName)
                .Where(f => SupportedVideoExts.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int added = 0;
            foreach (var path in files)
            {
                if (_videos.All(x => !x.FilePath.Equals(path, StringComparison.OrdinalIgnoreCase)))
                {
                    _videos.Add(new YouTubeUploadVideoItem
                    {
                        FilePath = path,
                        Title = Path.GetFileNameWithoutExtension(path),
                        IsSelected = true,
                        StatusText = "Chờ đăng"
                    });
                    added++;
                }
            }
            SaveCurrentConfig();
            UpdateVideoSummary();
            AppendLog($"Đã nạp {added} video từ thư mục: {dlg.FolderName}");
        }

        private void BtnClearVideos_Click(object sender, RoutedEventArgs e)
        {
            _videos.Clear();
            SaveCurrentConfig();
            UpdateVideoSummary();
        }

        private void BtnPickThumb_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Chọn ảnh Thumbnail",
                Filter = "Hình ảnh (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp"
            };
            if (dlg.ShowDialog() == true)
                TxtThumbnail.Text = dlg.FileName;
        }

        private void BtnClearThumb_Click(object sender, RoutedEventArgs e) => TxtThumbnail.Text = string.Empty;

        private void RowSelection_Click(object sender, RoutedEventArgs e) => UpdateVideoSummary();

        private void UpdateVideoSummary()
            => TxtVideoSummary.Text = $"Đã chọn: {_videos.Count(v => v.IsSelected)}/{_videos.Count} video (bấm đúp cột Tiêu đề để sửa)";

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình upload YouTube.");
        }

        private async void BtnStartUpload_Click(object sender, RoutedEventArgs e)
        {
            var channel = GetSelectedChannel();
            var selected = _videos.Where(v => v.IsSelected).ToList();
            if (channel == null)
            {
                MessageBox.Show("Vui lòng chọn kênh YouTube đăng tải.", "Thiếu thông tin");
                return;
            }
            if (selected.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất 1 file video để đăng.", "Thiếu video");
                return;
            }

            int minD = ParseIntOrDefault(TxtMinDelay.Text, 30, 5);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 60, minD));
            bool dryRun = ChkDryRun.IsChecked == true;
            SaveCurrentConfig();

            foreach (var v in selected) v.StatusText = "Chờ đăng";

            var opts = new YouTubeUploadRunOptions
            {
                BrowserChannel = GetComboTag(CboBrowser, "chrome"),
                Description = TxtDescription.Text,
                Tags = TxtTags.Text,
                ThumbnailPath = TxtThumbnail.Text,
                IsShorts = ChkIsShorts.IsChecked == true,
                MadeForKids = ChkMadeForKids.IsChecked == true,
                Visibility = GetComboTag(CboVisibility, "private"),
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
                AppendLog($"=== BẮT ĐẦU UPLOAD YOUTUBE {(dryRun ? "(DRY RUN) " : "")}| Kênh: {channel.DisplayName} | {selected.Count} video ===");
                await _ytService.UploadVideosAsync(channel, selected, opts, AppendLog, _cts.Token, _execController);
                ProgressTracker.SetCompleted($"Hoàn tất upload ({selected.Count} video).", selected.Count, selected.Count);
                AppendLog("=== HOÀN TẤT CHIẾN DỊCH UPLOAD YOUTUBE ===");
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã dừng upload YouTube.");
                AppendLog("=== ĐÃ DỪNG UPLOAD THEO YÊU CẦU NGƯỜI DÙNG ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi upload YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
            }
        }

        private void BtnPauseUpload_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng upload..." : "▶ Tiếp tục upload...");
        }

        private void BtnStopUpload_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng upload YouTube...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                BtnPauseUpload.Content = isPaused ? "▶ Tiếp tục" : "⏸ Tạm dừng";
                string hex = isPaused ? "#2563EB" : "#D97706";
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                BtnPauseUpload.Background = br;
                BtnPauseUpload.BorderBrush = br;
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartUpload.IsEnabled = !isBusy;
            BtnPauseUpload.IsEnabled = isBusy;
            BtnStopUpload.IsEnabled = isBusy;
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
