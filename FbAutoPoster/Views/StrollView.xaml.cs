using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using FbAutoPoster.Models;
using FbAutoPoster.Services;

namespace FbAutoPoster.Views
{
    public partial class StrollView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();

        private readonly ObservableCollection<PostingIdentity> _identities = new();
        private readonly ObservableCollection<StrollGroupItem> _allGroups = new();

        private CancellationTokenSource? _cts;

        public bool IsBusy { get; private set; }
        public event Action<bool>? BusyStateChanged;

        public StrollView()
        {
            InitializeComponent();

            CboIdentity.ItemsSource = _identities;
            DgStrollGroups.ItemsSource = _allGroups;

            LoadData();
            AppendLog("Tính năng Đi dạo sẵn sàng. Hãy chọn nhóm và tích các cột Like / Follow / Comment bạn muốn thực hiện.");
        }

        public (int SelectedGroupCount, int TotalGroupCount) GetSummaryStats()
            => (_allGroups.Count(g => g.IsSelected), _allGroups.Count);

        public void CancelRunningOperation()
        {
            _cts?.Cancel();
        }

        private void LoadData()
        {
            var workspace = _storage.LoadWorkspace();
            var config = _storage.LoadStrollConfig();

            _identities.Clear();
            foreach (var id in workspace.Identities)
                _identities.Add(id);

            var selectedId = _identities.FirstOrDefault(x => x.Id == config.SelectedIdentityId)
                             ?? _identities.FirstOrDefault();
            if (selectedId != null)
                CboIdentity.SelectedItem = selectedId;

            var savedMap = config.GroupSettings.ToDictionary(x => x.GroupId, StringComparer.OrdinalIgnoreCase);

            _allGroups.Clear();
            foreach (var g in workspace.Groups)
            {
                savedMap.TryGetValue(g.GroupId, out var saved);
                _allGroups.Add(new StrollGroupItem
                {
                    GroupId = g.GroupId,
                    GroupName = g.GroupName,
                    GroupUrl = g.GroupUrl,
                    IsSelected = saved?.IsSelected ?? false,
                    DoLike = saved?.DoLike ?? true,
                    DoFollow = saved?.DoFollow ?? false,
                    DoComment = saved?.DoComment ?? false
                });
            }

            TxtComments.Text = config.CommentTemplatesText;
            TxtMinMinutes.Text = config.MinMinutesPerGroup.ToString();
            TxtMaxMinutes.Text = config.MaxMinutesPerGroup.ToString();
            TxtMaxPosts.Text = config.MaxPostsPerGroup.ToString();
            TxtMinPostDelay.Text = config.MinPostDelaySeconds.ToString();
            TxtMaxPostDelay.Text = config.MaxPostDelaySeconds.ToString();
            TxtMinGroupDelay.Text = config.MinGroupDelaySeconds.ToString();
            TxtMaxGroupDelay.Text = config.MaxGroupDelaySeconds.ToString();
            SelectBrowserCombo(string.IsNullOrWhiteSpace(config.PreferredBrowserChannel)
                ? workspace.PreferredBrowserChannel
                : config.PreferredBrowserChannel);

            UpdateCommentCount();
            UpdateSelectionSummary();
            SyncMasterActionCheckboxes();
        }

        private void SaveCurrentConfig()
        {
            int minMin = ParseIntOrDefault(TxtMinMinutes.Text, 3, 1);
            int maxMin = Math.Max(minMin, ParseIntOrDefault(TxtMaxMinutes.Text, 5, minMin));
            int maxPosts = ParseIntOrDefault(TxtMaxPosts.Text, 10, 1);
            int minPostDelay = ParseIntOrDefault(TxtMinPostDelay.Text, 5, 1);
            int maxPostDelay = Math.Max(minPostDelay, ParseIntOrDefault(TxtMaxPostDelay.Text, 12, minPostDelay));
            int minGroupDelay = ParseIntOrDefault(TxtMinGroupDelay.Text, 15, 3);
            int maxGroupDelay = Math.Max(minGroupDelay, ParseIntOrDefault(TxtMaxGroupDelay.Text, 35, minGroupDelay));

            var config = new StrollConfig
            {
                SelectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id ?? string.Empty,
                CommentTemplatesText = TxtComments.Text,
                MinMinutesPerGroup = minMin,
                MaxMinutesPerGroup = maxMin,
                MaxPostsPerGroup = maxPosts,
                MinPostDelaySeconds = minPostDelay,
                MaxPostDelaySeconds = maxPostDelay,
                MinGroupDelaySeconds = minGroupDelay,
                MaxGroupDelaySeconds = maxGroupDelay,
                PreferredBrowserChannel = GetSelectedBrowserChannel(),
                GroupSettings = _allGroups.Select(g => new StrollGroupSetting
                {
                    GroupId = g.GroupId,
                    IsSelected = g.IsSelected,
                    DoLike = g.DoLike,
                    DoFollow = g.DoFollow,
                    DoComment = g.DoComment
                }).ToList()
            };

            _storage.SaveStrollConfig(config);
        }

        private IEnumerable<StrollGroupItem> GetVisibleGroups()
        {
            return DgStrollGroups.ItemsSource as IEnumerable<StrollGroupItem> ?? _allGroups;
        }

        private void TxtSearchGroup_TextChanged(object sender, TextChangedEventArgs e)
        {
            string keyword = TxtSearchGroup.Text.Trim();
            DgStrollGroups.ItemsSource = string.IsNullOrEmpty(keyword)
                ? _allGroups
                : _allGroups.Where(g => g.GroupName.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            SyncMasterActionCheckboxes();
        }

        private void BtnSelectAllGroups_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in GetVisibleGroups())
                g.IsSelected = true;
            UpdateSelectionSummary();
        }

        private void BtnDeselectAllGroups_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _allGroups)
                g.IsSelected = false;
            UpdateSelectionSummary();
        }

        private void ChkAllLike_Click(object sender, RoutedEventArgs e)
        {
            bool value = ChkAllLike.IsChecked == true;
            foreach (var g in GetVisibleGroups())
                g.DoLike = value;
            UpdateSelectionSummary();
        }

        private void ChkAllFollow_Click(object sender, RoutedEventArgs e)
        {
            bool value = ChkAllFollow.IsChecked == true;
            foreach (var g in GetVisibleGroups())
                g.DoFollow = value;
            UpdateSelectionSummary();
        }

        private void ChkAllComment_Click(object sender, RoutedEventArgs e)
        {
            bool value = ChkAllComment.IsChecked == true;
            foreach (var g in GetVisibleGroups())
                g.DoComment = value;
            UpdateSelectionSummary();
        }

        private void RowSelection_Click(object sender, RoutedEventArgs e) => UpdateSelectionSummary();

        private void RowAction_Click(object sender, RoutedEventArgs e)
        {
            UpdateSelectionSummary();
            SyncMasterActionCheckboxes();
        }

        private void SyncMasterActionCheckboxes()
        {
            var visible = GetVisibleGroups().ToList();
            if (visible.Count == 0) return;

            ChkAllLike.IsChecked = visible.All(g => g.DoLike);
            ChkAllFollow.IsChecked = visible.All(g => g.DoFollow);
            ChkAllComment.IsChecked = visible.All(g => g.DoComment);
        }

        private void UpdateSelectionSummary()
        {
            var selected = _allGroups.Where(g => g.IsSelected).ToList();
            int likeGroups = selected.Count(g => g.DoLike);
            int followGroups = selected.Count(g => g.DoFollow);
            int commentGroups = selected.Count(g => g.DoComment);
            TxtSelectedSummary.Text =
                $"Đã chọn: {selected.Count}/{_allGroups.Count} nhóm  •  Like: {likeGroups}  |  Follow: {followGroups}  |  Comment: {commentGroups}";
        }

        private void TxtComments_TextChanged(object sender, TextChangedEventArgs e) => UpdateCommentCount();

        private void UpdateCommentCount()
        {
            int count = ParseCommentLines().Count;
            TxtCommentCount.Text = $"{count} mẫu";
        }

        private List<string> ParseCommentLines()
        {
            return (TxtComments.Text ?? string.Empty)
                .Replace("\r\n", "\n")
                .Split('\n')
                .Select(x => x.Trim())
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();
        }

        private void BtnReloadGroups_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            LoadData();
            AppendLog($"Đã nạp lại {_allGroups.Count} nhóm và {_identities.Count} tư cách từ dữ liệu đã lưu.");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình đi dạo.");
        }

        private async void BtnLoginFb_Click(object sender, RoutedEventArgs e)
        {
            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                await _fbService.OpenForManualLoginAsync(GetSelectedBrowserChannel(), AppendLog, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                AppendLog("Đã hủy phiên đăng nhập.");
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi trình duyệt", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private async void BtnSyncGroups_Click(object sender, RoutedEventArgs e)
        {
            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                var sync = await _fbService.SyncGroupsAndIdentitiesAsync(GetSelectedBrowserChannel(), AppendLog, _cts.Token);
                var workspace = _storage.LoadWorkspace();

                if (sync.Identities.Count > 0)
                    workspace.Identities = sync.Identities;
                if (sync.Groups.Count > 0)
                    workspace.Groups = sync.Groups;

                _storage.SaveWorkspace(workspace);
                SaveCurrentConfig();
                LoadData();
            }
            catch (OperationCanceledException)
            {
                AppendLog("Đã hủy đồng bộ.");
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI đồng bộ: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đồng bộ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private async void BtnStartStroll_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            var selectedGroups = _allGroups.Where(g => g.IsSelected).ToList();

            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách đi dạo (Cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            if (selectedGroups.Count == 0)
            {
                MessageBox.Show("Vui lòng tích chọn ít nhất 1 nhóm để đi dạo.", "Thiếu thông tin");
                return;
            }

            var comments = ParseCommentLines();
            bool dryRun = ChkDryRun.IsChecked == true;
            if (!dryRun && selectedGroups.Any(g => g.DoComment) && comments.Count == 0)
            {
                MessageBox.Show("Bạn đã chọn hành động Comment nhưng chưa nhập mẫu bình luận nào.", "Thiếu mẫu Comment",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtComments.Focus();
                return;
            }

            int minMin = ParseIntOrDefault(TxtMinMinutes.Text, 3, 1);
            int maxMin = Math.Max(minMin, ParseIntOrDefault(TxtMaxMinutes.Text, 5, minMin));
            int maxPosts = ParseIntOrDefault(TxtMaxPosts.Text, 10, 1);
            int minPostDelay = ParseIntOrDefault(TxtMinPostDelay.Text, 5, 1);
            int maxPostDelay = Math.Max(minPostDelay, ParseIntOrDefault(TxtMaxPostDelay.Text, 12, minPostDelay));
            int minGroupDelay = ParseIntOrDefault(TxtMinGroupDelay.Text, 15, 3);
            int maxGroupDelay = Math.Max(minGroupDelay, ParseIntOrDefault(TxtMaxGroupDelay.Text, 35, minGroupDelay));

            SaveCurrentConfig();

            foreach (var g in selectedGroups) g.StatusText = string.Empty;

            var options = new StrollRunOptions
            {
                BrowserChannel = GetSelectedBrowserChannel(),
                MinMinutesPerGroup = minMin,
                MaxMinutesPerGroup = maxMin,
                MaxPostsPerGroup = maxPosts,
                MinPostDelaySeconds = minPostDelay,
                MaxPostDelaySeconds = maxPostDelay,
                MinGroupDelaySeconds = minGroupDelay,
                MaxGroupDelaySeconds = maxGroupDelay,
                DryRun = dryRun,
                Comments = comments
            };

            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                AppendLog($"=== BẮT ĐẦU ĐI DẠO {(dryRun ? "(DRY RUN) " : "")}| Tư cách: {identity.DisplayName} | {selectedGroups.Count} nhóm | {minMin}-{maxMin} phút hoặc {maxPosts} bài/nhóm ===");
                await _fbService.StrollGroupsAsync(identity, selectedGroups, options, AppendLog, _cts.Token);
                AppendLog("=== HOÀN TẤT CHIẾN DỊCH ĐI DẠO ===");
            }
            catch (OperationCanceledException)
            {
                AppendLog("=== ĐÃ DỪNG ĐI DẠO THEO YÊU CẦU NGƯỜI DÙNG ===");
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi khi đi dạo", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void BtnStopStroll_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng đi dạo...");
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartStroll.IsEnabled = !isBusy;
            BtnLoginFb.IsEnabled = !isBusy;
            BtnSyncGroups.IsEnabled = !isBusy;
            BtnStopStroll.IsEnabled = isBusy;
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
