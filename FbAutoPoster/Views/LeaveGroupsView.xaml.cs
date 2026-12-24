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
    public partial class LeaveGroupsView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();

        private readonly ObservableCollection<PostingIdentity> _identities = new();
        private readonly ObservableCollection<LeaveGroupItem> _allGroups = new();

        private CancellationTokenSource? _cts;

        public bool IsBusy { get; private set; }
        public int LastLeftCount { get; private set; }
        public event Action<bool>? BusyStateChanged;

        public LeaveGroupsView()
        {
            InitializeComponent();

            CboIdentity.ItemsSource = _identities;
            DgLeaveGroups.ItemsSource = _allGroups;

            LoadData();
            AppendLog("Tính năng Rời nhóm hàng loạt sẵn sàng. Hãy lọc và tích chọn những nhóm bạn muốn rời.");
        }

        public (int SelectedCount, int TotalCount) GetSummaryStats()
            => (_allGroups.Count(g => g.IsSelected), _allGroups.Count);

        public void CancelRunningOperation()
        {
            _cts?.Cancel();
        }

        private void LoadData()
        {
            var workspace = _storage.LoadWorkspace();
            var config = _storage.LoadLeaveGroupConfig();

            _identities.Clear();
            foreach (var id in workspace.Identities)
                _identities.Add(id);

            var selected = _identities.FirstOrDefault(x => x.Id == config.SelectedIdentityId)
                           ?? _identities.FirstOrDefault();
            if (selected != null)
                CboIdentity.SelectedItem = selected;

            var previouslySelected = new HashSet<string>(
                _allGroups.Where(g => g.IsSelected).Select(g => g.GroupId),
                StringComparer.OrdinalIgnoreCase);

            _allGroups.Clear();
            foreach (var g in workspace.Groups)
            {
                _allGroups.Add(new LeaveGroupItem
                {
                    GroupId = g.GroupId,
                    GroupName = g.GroupName,
                    GroupUrl = g.GroupUrl,
                    IsSelected = previouslySelected.Contains(g.GroupId)
                });
            }

            TxtMinDelay.Text = config.MinDelaySeconds.ToString();
            TxtMaxDelay.Text = config.MaxDelaySeconds.ToString();
            ChkRemoveAfterLeave.IsChecked = config.RemoveFromSavedListAfterLeave;
            SelectBrowserCombo(string.IsNullOrWhiteSpace(config.PreferredBrowserChannel)
                ? workspace.PreferredBrowserChannel
                : config.PreferredBrowserChannel);

            ApplyFilter();
        }

        private void SaveCurrentConfig()
        {
            int minDelay = ParseIntOrDefault(TxtMinDelay.Text, 4, 2);
            int maxDelay = Math.Max(minDelay, ParseIntOrDefault(TxtMaxDelay.Text, 9, minDelay));

            var config = new LeaveGroupConfig
            {
                SelectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id ?? string.Empty,
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                RemoveFromSavedListAfterLeave = ChkRemoveAfterLeave.IsChecked == true,
                PreferredBrowserChannel = GetSelectedBrowserChannel()
            };

            _storage.SaveLeaveGroupConfig(config);
        }

        private IReadOnlyList<LeaveGroupItem> GetFilteredGroups()
        {
            string rawKeyword = TxtFilterKeyword?.Text.Trim() ?? string.Empty;
            string mode = (CboFilterMode?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";

            IEnumerable<LeaveGroupItem> query = _allGroups;

            if (mode == "selected")
                query = query.Where(g => g.IsSelected);
            else if (mode == "unselected")
                query = query.Where(g => !g.IsSelected);

            if (!string.IsNullOrEmpty(rawKeyword))
            {
                var terms = rawKeyword
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(t => !string.IsNullOrEmpty(t))
                    .ToArray();

                if (terms.Length > 0)
                {
                    query = query.Where(g => terms.Any(t =>
                        g.GroupName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        g.GroupId.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                        g.GroupUrl.Contains(t, StringComparison.OrdinalIgnoreCase)));
                }
            }

            return query.ToList();
        }

        private void ApplyFilter()
        {
            if (DgLeaveGroups == null || TxtFilterKeyword == null || TxtFilterPlaceholder == null) return;

            TxtFilterPlaceholder.Visibility = string.IsNullOrEmpty(TxtFilterKeyword.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;

            var filtered = GetFilteredGroups();
            DgLeaveGroups.ItemsSource = filtered;
            UpdateFilterSummary(filtered.Count);
        }

        private void UpdateFilterSummary(int? visibleCount = null)
        {
            int shown = visibleCount ?? (DgLeaveGroups.ItemsSource as ICollection<LeaveGroupItem>)?.Count ?? _allGroups.Count;
            int selected = _allGroups.Count(g => g.IsSelected);
            TxtFilterSummary.Text = $"Đang hiển thị: {shown}/{_allGroups.Count} nhóm  •  Đã chọn rời: {selected} nhóm";
        }

        private void TxtFilterKeyword_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void CboFilterMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();

        private void RowSelection_Click(object sender, RoutedEventArgs e)
        {
            string mode = (CboFilterMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "all";
            if (mode != "all")
                ApplyFilter();
            else
                UpdateFilterSummary();
        }

        private void BtnSelectVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in GetFilteredGroups())
                g.IsSelected = true;
            ApplyFilter();
        }

        private void BtnDeselectVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in GetFilteredGroups())
                g.IsSelected = false;
            ApplyFilter();
        }

        private void BtnInvertVisible_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in GetFilteredGroups())
                g.IsSelected = !g.IsSelected;
            ApplyFilter();
        }

        private void BtnClearAllSelection_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _allGroups)
                g.IsSelected = false;
            ApplyFilter();
        }

        private void BtnReloadGroups_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            LoadData();
            AppendLog($"Đã nạp lại {_allGroups.Count} nhóm từ dữ liệu đã lưu.");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentConfig();
            AppendLog("Đã lưu cấu hình rời nhóm.");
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

        private async void BtnStartLeave_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            var selectedGroups = _allGroups.Where(g => g.IsSelected).ToList();

            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách thực hiện (Cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            if (selectedGroups.Count == 0)
            {
                MessageBox.Show("Vui lòng lọc và tích chọn ít nhất 1 nhóm muốn rời.", "Chưa chọn nhóm");
                return;
            }

            bool dryRun = ChkDryRun.IsChecked == true;
            bool removeFromSaved = ChkRemoveAfterLeave.IsChecked == true;

            if (!dryRun)
            {
                string previewNames = string.Join(Environment.NewLine, selectedGroups.Take(6).Select(g => $"• {g.GroupName}"));
                if (selectedGroups.Count > 6)
                    previewNames += $"{Environment.NewLine}... và {selectedGroups.Count - 6} nhóm khác.";

                var confirm = MessageBox.Show(
                    $"Bạn có chắc chắn muốn RỜI KHỎI {selectedGroups.Count} nhóm dưới tư cách '{identity.DisplayName}'?\n\n{previewNames}",
                    "Xác nhận rời nhóm hàng loạt",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            int minDelay = ParseIntOrDefault(TxtMinDelay.Text, 4, 2);
            int maxDelay = Math.Max(minDelay, ParseIntOrDefault(TxtMaxDelay.Text, 9, minDelay));
            SaveCurrentConfig();

            foreach (var g in selectedGroups) g.StatusText = string.Empty;
            LastLeftCount = 0;

            var leftGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var options = new LeaveGroupRunOptions
            {
                BrowserChannel = GetSelectedBrowserChannel(),
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                DryRun = dryRun
            };

            SetBusyState(true);
            _cts = new CancellationTokenSource();
            try
            {
                AppendLog($"=== BẮT ĐẦU RỜI NHÓM {(dryRun ? "(DRY RUN) " : "")}| Tư cách: {identity.DisplayName} | {selectedGroups.Count} nhóm ===");

                await _fbService.LeaveGroupsAsync(
                    identity,
                    selectedGroups,
                    options,
                    (group, actuallyLeft) =>
                    {
                        if (actuallyLeft)
                        {
                            LastLeftCount++;
                            leftGroupIds.Add(group.GroupId);
                            Dispatcher.Invoke(() => group.IsSelected = false);
                        }
                    },
                    AppendLog,
                    _cts.Token);

                if (!dryRun && removeFromSaved && leftGroupIds.Count > 0)
                {
                    RemoveLeftGroupsFromWorkspace(leftGroupIds);
                }

                AppendLog($"=== HOÀN TẤT RỜI NHÓM: Đã rời {LastLeftCount}/{selectedGroups.Count} nhóm ===");
            }
            catch (OperationCanceledException)
            {
                if (!dryRun && removeFromSaved && leftGroupIds.Count > 0)
                {
                    RemoveLeftGroupsFromWorkspace(leftGroupIds);
                }
                AppendLog($"=== ĐÃ DỪNG RỜI NHÓM (Đã rời trước khi dừng: {LastLeftCount} nhóm) ===");
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi khi rời nhóm", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusyState(false);
                Dispatcher.Invoke(() => ApplyFilter());
            }
        }

        private void RemoveLeftGroupsFromWorkspace(HashSet<string> leftGroupIds)
        {
            try
            {
                var workspace = _storage.LoadWorkspace();
                int before = workspace.Groups.Count;
                workspace.Groups = workspace.Groups
                    .Where(g => !leftGroupIds.Contains(g.GroupId))
                    .ToList();
                int removed = before - workspace.Groups.Count;
                if (removed > 0)
                {
                    _storage.SaveWorkspace(workspace);
                    Dispatcher.Invoke(() =>
                    {
                        var toRemove = _allGroups.Where(g => leftGroupIds.Contains(g.GroupId)).ToList();
                        foreach (var item in toRemove)
                            _allGroups.Remove(item);
                        ApplyFilter();
                    });
                    AppendLog($"Đã tự động gỡ {removed} nhóm vừa rời khỏi danh sách nhóm đã lưu.");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Cảnh báo khi cập nhật danh sách nhóm đã lưu: {ex.Message}");
            }
        }

        private void BtnStopLeave_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng rời nhóm...");
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartLeave.IsEnabled = !isBusy;
            BtnLoginFb.IsEnabled = !isBusy;
            BtnSyncGroups.IsEnabled = !isBusy;
            BtnStopLeave.IsEnabled = isBusy;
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
