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
    public partial class VisitFriendsView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();

        private readonly ObservableCollection<PostingIdentity> _identities = new();
        private readonly ObservableCollection<VisitTargetItem> _allTargets = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoadingData;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public int LastTotalLikes { get; private set; }
        public int LastVisitedCount { get; private set; }
        public event Action<bool>? BusyStateChanged;
        public event Action<PostingIdentity?>? SelectedIdentityChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public PostingIdentity? GetSelectedIdentity() => CboIdentity.SelectedItem as PostingIdentity;

        public VisitFriendsView()
        {
            InitializeComponent();

            CboIdentity.ItemsSource = _identities;
            DgTargets.ItemsSource = _allTargets;

            LoadData();
            AppendLog("Tính năng Ghé thăm & Like sẵn sàng. Bấm 'Quét danh sách' để lấy bạn bè tương tác / theo dõi hoặc bấm 'BẮT ĐẦU GHÉ THĂM & LIKE' để quét và chạy ngay.");
        }

        public (int SelectedCount, int TotalCount) GetSummaryStats()
            => (_allTargets.Count(x => x.IsSelected), _allTargets.Count);

        public void CancelRunningOperation()
        {
            _execController?.Resume();
            _cts?.Cancel();
        }

        public void ReloadWorkspaceData()
        {
            SaveCurrentConfig();
            LoadIdentitiesOnly();
        }

        public void AppendExternalLog(string message) => AppendLog(message);

        private void LoadIdentitiesOnly()
        {
            _isLoadingData = true;
            try
            {
                string? previousId = (CboIdentity.SelectedItem as PostingIdentity)?.Id;
                var workspace = _storage.LoadWorkspace();

                _identities.Clear();
                foreach (var id in workspace.Identities)
                    _identities.Add(id);

                var selected = _identities.FirstOrDefault(x => x.Id == previousId)
                               ?? _identities.FirstOrDefault();
                if (selected != null)
                    CboIdentity.SelectedItem = selected;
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

        private void LoadData()
        {
            _isLoadingData = true;
            try
            {
                var workspace = _storage.LoadWorkspace();
                var config = _storage.LoadVisitFriendsConfig();

                _identities.Clear();
                foreach (var id in workspace.Identities)
                    _identities.Add(id);

                var selectedId = _identities.FirstOrDefault(x => x.Id == config.SelectedIdentityId)
                                 ?? _identities.FirstOrDefault();
                if (selectedId != null)
                    CboIdentity.SelectedItem = selectedId;

                _allTargets.Clear();
                foreach (var t in config.Targets)
                {
                    _allTargets.Add(new VisitTargetItem
                    {
                        ProfileId = t.ProfileId,
                        DisplayName = t.DisplayName,
                        ProfileUrl = t.ProfileUrl,
                        SourceLabel = t.SourceLabel,
                        IsSelected = t.IsSelected,
                        StatusText = "Sẵn sàng"
                    });
                }

                ChkSourceInteractions.IsChecked = config.IncludeRecentInteractions;
                ChkSourceFriends.IsChecked = config.IncludeFriends;
                ChkSourceFollowing.IsChecked = config.IncludeFollowing;
                ChkSourceFollowers.IsChecked = config.IncludeFollowers;

                TxtLikesPerProfile.Text = config.LikesPerProfile.ToString();
                TxtMaxPerSource.Text = config.MaxProfilesPerSource.ToString();
                TxtMinLikeDelay.Text = config.MinLikeDelaySeconds.ToString();
                TxtMaxLikeDelay.Text = config.MaxLikeDelaySeconds.ToString();
                TxtMinProfileDelay.Text = config.MinProfileDelaySeconds.ToString();
                TxtMaxProfileDelay.Text = config.MaxProfileDelaySeconds.ToString();

                SelectBrowserCombo(string.IsNullOrWhiteSpace(config.PreferredBrowserChannel)
                    ? workspace.PreferredBrowserChannel
                    : config.PreferredBrowserChannel);

                ApplyFilter();
                UpdateSelectionSummary();
            }
            finally
            {
                _isLoadingData = false;
            }

            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void SaveCurrentConfig()
        {
            int likesPerProfile = ParseIntOrDefault(TxtLikesPerProfile.Text, 2, 1);
            int maxPerSource = ParseIntOrDefault(TxtMaxPerSource.Text, 20, 1);
            int minLikeDelay = ParseIntOrDefault(TxtMinLikeDelay.Text, 3, 1);
            int maxLikeDelay = Math.Max(minLikeDelay, ParseIntOrDefault(TxtMaxLikeDelay.Text, 7, minLikeDelay));
            int minProfileDelay = ParseIntOrDefault(TxtMinProfileDelay.Text, 10, 2);
            int maxProfileDelay = Math.Max(minProfileDelay, ParseIntOrDefault(TxtMaxProfileDelay.Text, 20, minProfileDelay));

            var config = new VisitFriendsConfig
            {
                SelectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id ?? string.Empty,
                IncludeRecentInteractions = ChkSourceInteractions.IsChecked == true,
                IncludeFriends = ChkSourceFriends.IsChecked == true,
                IncludeFollowing = ChkSourceFollowing.IsChecked == true,
                IncludeFollowers = ChkSourceFollowers.IsChecked == true,
                LikesPerProfile = likesPerProfile,
                MaxProfilesPerSource = maxPerSource,
                MinLikeDelaySeconds = minLikeDelay,
                MaxLikeDelaySeconds = maxLikeDelay,
                MinProfileDelaySeconds = minProfileDelay,
                MaxProfileDelaySeconds = maxProfileDelay,
                PreferredBrowserChannel = GetSelectedBrowserChannel(),
                Targets = _allTargets.ToList()
            };

            _storage.SaveVisitFriendsConfig(config);
        }

        private IEnumerable<VisitTargetItem> GetVisibleTargets()
            => DgTargets.ItemsSource as IEnumerable<VisitTargetItem> ?? _allTargets;

        private void ApplyFilter()
        {
            if (DgTargets == null || TxtSearch == null || CboSourceFilter == null) return;

            string keyword = TxtSearch.Text.Trim();
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(keyword) ? Visibility.Visible : Visibility.Collapsed;

            string sourceTag = (CboSourceFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";

            IEnumerable<VisitTargetItem> query = _allTargets;
            if (!string.IsNullOrEmpty(keyword))
            {
                query = query.Where(x =>
                    x.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    x.ProfileUrl.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    x.SourceLabel.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            }

            if (sourceTag != "all")
            {
                query = query.Where(x => x.SourceLabel.Contains(sourceTag, StringComparison.OrdinalIgnoreCase));
            }

            DgTargets.ItemsSource = query.ToList();
        }

        private void UpdateSelectionSummary()
        {
            int selected = _allTargets.Count(x => x.IsSelected);
            TxtSelectionSummary.Text = $"Đã chọn: {selected}/{_allTargets.Count} người";
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void CboSourceFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        private void RowSelection_Click(object sender, RoutedEventArgs e) => UpdateSelectionSummary();

        private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetVisibleTargets())
                item.IsSelected = true;
            UpdateSelectionSummary();
        }

        private void BtnDeselectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in _allTargets)
                item.IsSelected = false;
            UpdateSelectionSummary();
        }

        private void BtnAddManual_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new AddItemDialog(
                "Thêm bạn bè / người theo dõi thủ công",
                "Tên hiển thị:",
                "Đường dẫn trang cá nhân (URL Facebook):")
            {
                Owner = Window.GetWindow(this)
            };

            if (dlg.ShowDialog() != true) return;

            string url = dlg.ItemUrl.Trim();
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://www.facebook.com/" + url.TrimStart('/');
            }

            if (_allTargets.Any(x => string.Equals(x.ProfileUrl, url, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("Đường dẫn trang cá nhân này đã có trong danh sách.", "Đã tồn tại",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _allTargets.Insert(0, new VisitTargetItem
            {
                ProfileId = $"manual_{Math.Abs(url.GetHashCode())}",
                DisplayName = dlg.ItemName.Trim(),
                ProfileUrl = url,
                SourceLabel = "Thủ công",
                IsSelected = true,
                StatusText = "Sẵn sàng"
            });

            SaveCurrentConfig();
            ApplyFilter();
            UpdateSelectionSummary();
            AppendLog($"Đã thêm thủ công: {dlg.ItemName.Trim()} ({url})");
        }

        private void BtnClearList_Click(object sender, RoutedEventArgs e)
        {
            if (_allTargets.Count == 0) return;

            var confirm = MessageBox.Show(
                "Xóa toàn bộ danh sách bạn bè / người theo dõi hiện tại khỏi bảng?",
                "Xác nhận xóa",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            _allTargets.Clear();
            SaveCurrentConfig();
            ApplyFilter();
            UpdateSelectionSummary();
            AppendLog("Đã xóa danh sách người cần ghé thăm.");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình ghé thăm & Like.");
        }

        private VisitFriendsScanOptions? BuildScanOptions()
        {
            bool incInt = ChkSourceInteractions.IsChecked == true;
            bool incFriends = ChkSourceFriends.IsChecked == true;
            bool incFollowing = ChkSourceFollowing.IsChecked == true;
            bool incFollowers = ChkSourceFollowers.IsChecked == true;

            if (!incInt && !incFriends && !incFollowing && !incFollowers)
            {
                MessageBox.Show("Vui lòng chọn ít nhất 1 nguồn quét (Tương tác, Bạn bè, Đang theo dõi hoặc Người theo dõi).",
                    "Chưa chọn nguồn", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            return new VisitFriendsScanOptions
            {
                BrowserChannel = GetSelectedBrowserChannel(),
                IncludeRecentInteractions = incInt,
                IncludeFriends = incFriends,
                IncludeFollowing = incFollowing,
                IncludeFollowers = incFollowers,
                MaxProfilesPerSource = ParseIntOrDefault(TxtMaxPerSource.Text, 20, 1)
            };
        }

        private async void BtnScanContacts_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách thực hiện (Cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            var scanOpts = BuildScanOptions();
            if (scanOpts == null) return;

            if (!FacebookSessionCoordinator.Shared.ValidateCanJoin("Quét danh sách", identity, out string scanJoinErr))
            {
                MessageBox.Show(scanJoinErr, "Không được phép chạy song song", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveCurrentConfig();
            SetBusyState(true);
            _cts = new CancellationTokenSource();

            try
            {
                AppendLog($"=== BẮT ĐẦU QUÉT DANH SÁCH | Tư cách: {identity.DisplayName} ===");
                var scanned = await _fbService.ScanRecentContactsAsync(identity, scanOpts, AppendLog, _cts.Token);

                MergeScannedTargets(scanned);
                SaveCurrentConfig();
                ApplyFilter();
                UpdateSelectionSummary();
            }
            catch (OperationCanceledException)
            {
                AppendLog("=== ĐÃ HỦY QUÉT DANH SÁCH ===");
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI KHI QUÉT DANH SÁCH: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi quét danh sách", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void MergeScannedTargets(List<VisitTargetItem> scanned)
        {
            // Giữ lại các mục thêm thủ công, cập nhật/ghép mới các mục quét được
            var manualItems = _allTargets
                .Where(x => string.Equals(x.SourceLabel, "Thủ công", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _allTargets.Clear();

            foreach (var s in scanned)
            {
                if (seenUrls.Add(s.ProfileUrl))
                {
                    _allTargets.Add(s);
                }
            }

            foreach (var m in manualItems)
            {
                if (seenUrls.Add(m.ProfileUrl))
                {
                    _allTargets.Add(m);
                }
            }
        }

        private async void BtnStartVisit_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách thực hiện (Cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            int likesPerProfile = ParseIntOrDefault(TxtLikesPerProfile.Text, 2, 1);
            int minLikeDelay = ParseIntOrDefault(TxtMinLikeDelay.Text, 3, 1);
            int maxLikeDelay = Math.Max(minLikeDelay, ParseIntOrDefault(TxtMaxLikeDelay.Text, 7, minLikeDelay));
            int minProfileDelay = ParseIntOrDefault(TxtMinProfileDelay.Text, 10, 2);
            int maxProfileDelay = Math.Max(minProfileDelay, ParseIntOrDefault(TxtMaxProfileDelay.Text, 20, minProfileDelay));
            bool dryRun = ChkDryRun.IsChecked == true;

            var selectedTargets = _allTargets.Where(x => x.IsSelected).ToList();

            // Nếu bảng chưa có ai được chọn -> tự động quét trước theo các nguồn đã tích
            VisitFriendsScanOptions? autoScanOptions = null;
            if (selectedTargets.Count == 0)
            {
                if (_allTargets.Count > 0)
                {
                    MessageBox.Show("Danh sách đã có sẵn nhưng bạn chưa tích chọn người nào. Hãy tích chọn hoặc bấm 'Chọn hết'.",
                        "Chưa chọn đối tượng", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                autoScanOptions = BuildScanOptions();
                if (autoScanOptions == null) return;
            }

            if (!FacebookSessionCoordinator.Shared.ValidateCanJoin("Ghé thăm & Like", identity, out string visitJoinErr))
            {
                MessageBox.Show(visitJoinErr, "Không được phép chạy song song", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveCurrentConfig();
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
                if (autoScanOptions != null)
                {
                    _execController.ReportProgress(0, 0, "Đang quét danh sách bạn bè tương tác / theo dõi...", isIndeterminate: true);
                    AppendLog($"Danh sách đang trống — tự động quét bạn bè tương tác / theo dõi trước khi ghé thăm...");
                    var scanned = await _fbService.ScanRecentContactsAsync(identity, autoScanOptions, AppendLog, _cts.Token);
                    MergeScannedTargets(scanned);
                    SaveCurrentConfig();
                    ApplyFilter();
                    UpdateSelectionSummary();

                    selectedTargets = _allTargets.Where(x => x.IsSelected).ToList();
                    if (selectedTargets.Count == 0)
                    {
                        ProgressTracker.SetIdle("Không tìm thấy hồ sơ nào từ các nguồn đã chọn.");
                        AppendLog("Không tìm thấy hồ sơ nào từ các nguồn đã chọn.");
                        return;
                    }
                }

                foreach (var t in selectedTargets) t.StatusText = "Chờ ghé thăm";

                var runOpts = new VisitFriendsRunOptions
                {
                    BrowserChannel = GetSelectedBrowserChannel(),
                    LikesPerProfile = likesPerProfile,
                    MinLikeDelaySeconds = minLikeDelay,
                    MaxLikeDelaySeconds = maxLikeDelay,
                    MinProfileDelaySeconds = minProfileDelay,
                    MaxProfileDelaySeconds = maxProfileDelay,
                    DryRun = dryRun
                };

                AppendLog($"=== BẮT ĐẦU GHÉ THĂM & LIKE {(dryRun ? "(DRY RUN) " : "")}| Tư cách: {identity.DisplayName} | {selectedTargets.Count} người | {likesPerProfile} bài/người ===");
                var (visitedCount, totalLikes) = await _fbService.VisitProfilesAndLikeAsync(identity, selectedTargets, runOpts, AppendLog, _cts.Token, _execController);
                LastVisitedCount = visitedCount;
                LastTotalLikes = totalLikes;
                ProgressTracker.SetCompleted($"Hoàn tất: ghé {visitedCount}/{selectedTargets.Count} người • {totalLikes} lượt Like.", selectedTargets.Count, selectedTargets.Count);
                AppendLog($"=== HOÀN TẤT: Đã ghé {visitedCount}/{selectedTargets.Count} người | Tổng lượt Like: {totalLikes} ===");
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã dừng ghé thăm & Like.");
                AppendLog("=== ĐÃ DỪNG GHÉ THĂM & LIKE THEO YÊU CẦU NGƯỜI DÙNG ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi khi ghé thăm & Like", MessageBoxButton.OK, MessageBoxImage.Error);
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
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng ghé thăm & Like..." : "▶ Tiếp tục ghé thăm & Like...");
        }

        private void BtnStopVisit_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng ghé thăm & Like...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                if (isPaused)
                {
                    BtnPauseVisit.Content = "▶ Tiếp tục";
                    BtnPauseVisit.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                    BtnPauseVisit.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                }
                else
                {
                    BtnPauseVisit.Content = "⏸ Tạm dừng";
                    BtnPauseVisit.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                    BtnPauseVisit.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                }
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartVisit.IsEnabled = !isBusy;
            BtnScanContacts.IsEnabled = !isBusy;
            BtnPauseVisit.IsEnabled = isBusy && _execController != null;
            BtnStopVisit.IsEnabled = isBusy;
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
