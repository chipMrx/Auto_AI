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
    public partial class YouTubeStrollView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly YouTubePlaywrightService _ytService = new();
        private readonly ObservableCollection<YouTubeChannelIdentity> _channels = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoading;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public int LastWatchedCount { get; private set; }
        public int LastLikeCount { get; private set; }
        public event Action<bool>? BusyStateChanged;
        public event Action<YouTubeChannelIdentity?>? SelectedChannelChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public YouTubeChannelIdentity? GetSelectedChannel() => CboChannel.SelectedItem as YouTubeChannelIdentity;

        public YouTubeStrollView()
        {
            InitializeComponent();
            CboChannel.ItemsSource = _channels;
            LoadData();
            AppendLog("Đi dạo YouTube sẵn sàng. Chọn chế độ nguồn (Từ khóa / Link / Shorts / Trang chủ) rồi bấm 'BẮT ĐẦU ĐI DẠO'.");
        }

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
                var cfg = _storage.LoadYouTubeStrollConfig();

                _channels.Clear();
                foreach (var c in ws.Channels) _channels.Add(c);
                CboChannel.SelectedItem = _channels.FirstOrDefault(x => x.Id == cfg.SelectedChannelId) ?? _channels.FirstOrDefault();

                SelectComboByTag(CboSourceMode, cfg.SourceMode);
                TxtTargets.Text = cfg.TargetsText;
                TxtComments.Text = cfg.CommentTemplatesText;
                ChkLike.IsChecked = cfg.DoLike;
                ChkSubscribe.IsChecked = cfg.DoSubscribe;
                ChkComment.IsChecked = cfg.DoComment;
                ChkLikeComments.IsChecked = cfg.LikeVisibleComments;
                TxtMaxVideos.Text = cfg.MaxVideosPerTarget.ToString();
                TxtMinWatch.Text = cfg.MinWatchSeconds.ToString();
                TxtMaxWatch.Text = cfg.MaxWatchSeconds.ToString();
                TxtCmtMin.Text = Math.Max(1, cfg.CommentEveryMinVideos).ToString();
                TxtCmtMax.Text = Math.Max(Math.Max(1, cfg.CommentEveryMinVideos), cfg.CommentEveryMaxVideos).ToString();
                TxtMinDelay.Text = cfg.MinVideoDelaySeconds.ToString();
                TxtMaxDelay.Text = cfg.MaxVideoDelaySeconds.ToString();
                SelectComboByTag(CboBrowser, string.IsNullOrWhiteSpace(cfg.PreferredBrowserChannel) ? ws.PreferredBrowserChannel : cfg.PreferredBrowserChannel);

                UpdateSourceModeHint();
                UpdateCommentCount();
            }
            finally { _isLoading = false; }
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void SaveCurrentConfig()
        {
            int maxV = ParseIntOrDefault(TxtMaxVideos.Text, 6, 1);
            int minW = ParseIntOrDefault(TxtMinWatch.Text, 20, 5);
            int maxW = Math.Max(minW, ParseIntOrDefault(TxtMaxWatch.Text, 45, minW));
            int cMin = ParseIntOrDefault(TxtCmtMin.Text, 2, 1);
            int cMax = Math.Max(cMin, ParseIntOrDefault(TxtCmtMax.Text, 4, cMin));
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 5, 2);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 12, minD));

            var cfg = new YouTubeStrollConfig
            {
                SelectedChannelId = GetSelectedChannel()?.Id ?? string.Empty,
                SourceMode = GetComboTag(CboSourceMode, "keywords"),
                TargetsText = TxtTargets.Text,
                CommentTemplatesText = TxtComments.Text,
                DoLike = ChkLike.IsChecked == true,
                DoSubscribe = ChkSubscribe.IsChecked == true,
                DoComment = ChkComment.IsChecked == true,
                LikeVisibleComments = ChkLikeComments.IsChecked == true,
                MaxVideosPerTarget = maxV,
                MinWatchSeconds = minW,
                MaxWatchSeconds = maxW,
                CommentEveryMinVideos = cMin,
                CommentEveryMaxVideos = cMax,
                MinVideoDelaySeconds = minD,
                MaxVideoDelaySeconds = maxD,
                PreferredBrowserChannel = GetComboTag(CboBrowser, "chrome")
            };
            _storage.SaveYouTubeStrollConfig(cfg);
        }

        private void CboChannel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            SelectedChannelChanged?.Invoke(GetSelectedChannel());
        }

        private void CboSourceMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (TxtTargetHint == null || TxtTargets == null) return;
            UpdateSourceModeHint();
        }

        private void UpdateSourceModeHint()
        {
            string mode = GetComboTag(CboSourceMode, "keywords");
            bool needsTargets = mode == "keywords" || mode == "urls";
            TxtTargets.IsEnabled = needsTargets;
            TxtTargetHint.Text = mode switch
            {
                "keywords" => "Nhập danh sách từ khóa cần đi dạo (mỗi dòng 1 từ khóa):",
                "urls" => "Nhập đường dẫn Kênh YouTube hoặc Video mục tiêu (mỗi dòng 1 URL):",
                "shorts" => "Chế độ lướt tự động tab YouTube Shorts (không cần nhập từ khóa).",
                _ => "Chế độ đi dạo các video gợi ý trên Trang chủ YouTube (không cần nhập từ khóa)."
            };
        }

        private void TxtComments_TextChanged(object sender, TextChangedEventArgs e) => UpdateCommentCount();

        private void UpdateCommentCount()
            => TxtCommentCount.Text = $"{ParseLines(TxtComments.Text).Count} mẫu";

        private static List<string> ParseLines(string? text)
            => (text ?? string.Empty).Replace("\r\n", "\n").Split('\n').Select(x => x.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình đi dạo YouTube.");
        }

        private async void BtnStartStroll_Click(object sender, RoutedEventArgs e)
        {
            var channel = GetSelectedChannel();
            if (channel == null)
            {
                MessageBox.Show("Vui lòng chọn kênh YouTube thực hiện.", "Thiếu thông tin");
                return;
            }

            string mode = GetComboTag(CboSourceMode, "keywords");
            var targets = ParseLines(TxtTargets.Text);
            if ((mode == "keywords" || mode == "urls") && targets.Count == 0)
            {
                MessageBox.Show("Vui lòng nhập ít nhất 1 từ khóa hoặc đường dẫn để đi dạo.", "Thiếu nguồn đi dạo");
                TxtTargets.Focus();
                return;
            }

            var comments = ParseLines(TxtComments.Text);
            bool dryRun = ChkDryRun.IsChecked == true;
            if (!dryRun && ChkComment.IsChecked == true && comments.Count == 0)
            {
                MessageBox.Show("Bạn đã bật Comment nhưng chưa nhập mẫu bình luận nào.", "Thiếu mẫu Comment", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtComments.Focus();
                return;
            }

            SaveCurrentConfig();

            int maxV = ParseIntOrDefault(TxtMaxVideos.Text, 6, 1);
            int minW = ParseIntOrDefault(TxtMinWatch.Text, 20, 5);
            int maxW = Math.Max(minW, ParseIntOrDefault(TxtMaxWatch.Text, 45, minW));
            int cMin = ParseIntOrDefault(TxtCmtMin.Text, 2, 1);
            int cMax = Math.Max(cMin, ParseIntOrDefault(TxtCmtMax.Text, 4, cMin));
            int minD = ParseIntOrDefault(TxtMinDelay.Text, 5, 2);
            int maxD = Math.Max(minD, ParseIntOrDefault(TxtMaxDelay.Text, 12, minD));

            var opts = new YouTubeStrollRunOptions
            {
                BrowserChannel = GetComboTag(CboBrowser, "chrome"),
                SourceMode = mode,
                Targets = targets,
                Comments = comments,
                DoLike = ChkLike.IsChecked == true,
                DoSubscribe = ChkSubscribe.IsChecked == true,
                DoComment = ChkComment.IsChecked == true,
                LikeVisibleComments = ChkLikeComments.IsChecked == true,
                MaxVideosPerTarget = maxV,
                MinWatchSeconds = minW,
                MaxWatchSeconds = maxW,
                CommentEveryMinVideos = cMin,
                CommentEveryMaxVideos = cMax,
                MinVideoDelaySeconds = minD,
                MaxVideoDelaySeconds = maxD,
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
                AppendLog($"=== BẮT ĐẦU ĐI DẠO YOUTUBE {(dryRun ? "(DRY RUN) " : "")}| Kênh: {channel.DisplayName} | Chế độ: {mode} ===");
                var (watched, likes, subs, cmts) = await _ytService.StrollYouTubeAsync(channel, opts, AppendLog, _cts.Token, _execController);
                LastWatchedCount = watched;
                LastLikeCount = likes;
                ProgressTracker.SetCompleted($"Hoàn tất: {watched} video | Like:{likes} Sub:{subs} Cmt:{cmts}.", watched, watched);
                AppendLog($"=== HOÀN TẤT ĐI DẠO YOUTUBE: {watched} video | Like: {likes} | Sub: {subs} | Comment: {cmts} ===");
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã dừng đi dạo YouTube.");
                AppendLog("=== ĐÃ DỪNG ĐI DẠO YOUTUBE ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đi dạo YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
            }
        }

        private void BtnPauseStroll_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng đi dạo YouTube..." : "▶ Tiếp tục đi dạo YouTube...");
        }

        private void BtnStopStroll_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng đi dạo YouTube...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                BtnPauseStroll.Content = isPaused ? "▶ Tiếp tục" : "⏸ Tạm dừng";
                string hex = isPaused ? "#2563EB" : "#D97706";
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                BtnPauseStroll.Background = br;
                BtnPauseStroll.BorderBrush = br;
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartStroll.IsEnabled = !isBusy;
            BtnPauseStroll.IsEnabled = isBusy;
            BtnStopStroll.IsEnabled = isBusy;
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
