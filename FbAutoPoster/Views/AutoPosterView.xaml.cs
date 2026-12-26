using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using Microsoft.Win32;

namespace FbAutoPoster.Views
{
    public partial class AutoPosterView : UserControl
    {
        private static readonly HashSet<string> SupportedImageExtensions =
            new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };

        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();

        private readonly ObservableCollection<PostTemplate> _templates = new();
        private readonly ObservableCollection<PostingIdentity> _identities = new();
        private readonly ObservableCollection<FacebookGroupItem> _allGroups = new();
        private readonly ObservableCollection<PostImageItem> _images = new();

        private PostTemplate? _editingTemplate;
        private string _currentSourceFolder = string.Empty;
        private Point _dragStartPoint;
        private CancellationTokenSource? _cts;
        private TaskExecutionController? _execController;
        private bool _isLoadingData;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _execController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _execController?.LastSnapshot;
        public event Action<bool>? BusyStateChanged;
        public event Action<PostingIdentity?>? SelectedIdentityChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;

        public PostingIdentity? GetSelectedIdentity() => CboIdentity.SelectedItem as PostingIdentity;

        public AutoPosterView()
        {
            InitializeComponent();

            LstTemplates.ItemsSource = _templates;
            CboIdentity.ItemsSource = _identities;
            LstGroups.ItemsSource = _allGroups;
            IcImages.ItemsSource = _images;

            LoadSavedData();
            AppendLog("Ứng dụng sẵn sàng. Bạn có thể dùng nút 'Đăng nhập' / 'Đồng bộ nhóm' ngay trên thanh menu trên cùng.");
        }

        public void ReloadWorkspaceData()
        {
            _isLoadingData = true;
            try
            {
                var workspace = _storage.LoadWorkspace();
                string? selectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id;
                var previouslySelected = new HashSet<string>(_allGroups.Where(g => g.IsSelected).Select(g => g.GroupId), StringComparer.OrdinalIgnoreCase);

                _identities.Clear();
                foreach (var id in workspace.Identities)
                    _identities.Add(id);

                var restoredId = _identities.FirstOrDefault(x => x.Id == selectedIdentityId) ?? _identities.FirstOrDefault();
                if (restoredId != null)
                    CboIdentity.SelectedItem = restoredId;

                LoadGroupsForIdentity(workspace, restoredId?.Id, previouslySelected);
            }
            finally
            {
                _isLoadingData = false;
            }

            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void LoadGroupsForIdentity(AccountWorkspaceData workspace, string? identityId, HashSet<string>? selectedIds = null)
        {
            _allGroups.Clear();
            foreach (var g in workspace.GetGroupsForIdentity(identityId))
            {
                g.IsSelected = selectedIds != null && selectedIds.Contains(g.GroupId);
                _allGroups.Add(g);
            }

            TxtSearchGroup.Text = string.Empty;
            LstGroups.ItemsSource = _allGroups;
            UpdateSelectedGroupCount();
        }

        private void CboIdentity_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingData) return;

            var identity = GetSelectedIdentity();
            var workspace = _storage.LoadWorkspace();
            HashSet<string>? selectedIds = null;
            if (_editingTemplate != null && string.Equals(_editingTemplate.SelectedIdentityId, identity?.Id, StringComparison.OrdinalIgnoreCase))
            {
                selectedIds = new HashSet<string>(_editingTemplate.SelectedGroupIds, StringComparer.OrdinalIgnoreCase);
            }

            LoadGroupsForIdentity(workspace, identity?.Id, selectedIds);
            SelectedIdentityChanged?.Invoke(identity);
        }

        public void AppendExternalLog(string message) => AppendLog(message);

        public (int TemplateCount, int GroupCount, int IdentityCount) GetSummaryStats()
            => (_templates.Count, _allGroups.Count, _identities.Count);

        public void CancelRunningOperation()
        {
            _execController?.Resume();
            _cts?.Cancel();
        }

        private void LoadSavedData()
        {
            _isLoadingData = true;
            try
            {
                var workspace = _storage.LoadWorkspace();

                _identities.Clear();
                foreach (var id in workspace.Identities)
                    _identities.Add(id);
                if (_identities.Count > 0)
                    CboIdentity.SelectedIndex = 0;

                LoadGroupsForIdentity(workspace, GetSelectedIdentity()?.Id);

                TxtMinDelay.Text = workspace.MinDelaySeconds.ToString();
                TxtMaxDelay.Text = workspace.MaxDelaySeconds.ToString();
                SelectBrowserCombo(workspace.PreferredBrowserChannel);

                _templates.Clear();
                foreach (var t in _storage.LoadTemplates())
                    _templates.Add(t);
            }
            finally
            {
                _isLoadingData = false;
            }

            if (_templates.Count > 0)
                LstTemplates.SelectedIndex = 0;

            UpdateSelectedGroupCount();
            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void SaveWorkspaceState()
        {
            int.TryParse(TxtMinDelay.Text, out int minDelay);
            int.TryParse(TxtMaxDelay.Text, out int maxDelay);

            var existing = _storage.LoadWorkspace();
            existing.Identities = _identities.ToList();
            string? currentIdentityId = GetSelectedIdentity()?.Id;
            if (!string.IsNullOrWhiteSpace(currentIdentityId))
            {
                existing.SetGroupsForIdentity(currentIdentityId, _allGroups);
            }
            existing.PreferredBrowserChannel = GetSelectedBrowserChannel();
            existing.MinDelaySeconds = minDelay > 0 ? minDelay : 35;
            existing.MaxDelaySeconds = maxDelay >= minDelay && maxDelay > 0 ? maxDelay : 75;
            _storage.SaveWorkspace(existing);
        }

        // ==========================================
        // 1. QUẢN LÝ MẪU BÀI ĐĂNG (TEMPLATES)
        // ==========================================
        private void BtnNewTemplate_Click(object sender, RoutedEventArgs e)
        {
            _editingTemplate = null;
            LstTemplates.SelectedItem = null;
            TxtTemplateName.Text = string.Empty;
            TxtContent.Text = string.Empty;
            _currentSourceFolder = string.Empty;
            TxtFolderInfo.Text = "Chưa chọn thư mục ảnh";
            _images.Clear();

            foreach (var g in _allGroups)
                g.IsSelected = false;

            UpdateSelectedGroupCount();
            TxtTemplateName.Focus();
        }

        private void BtnSaveTemplate_Click(object sender, RoutedEventArgs e)
        {
            string name = TxtTemplateName.Text.Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("Vui lòng nhập Tên mẫu bài đăng.", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
                TxtTemplateName.Focus();
                return;
            }

            var template = _editingTemplate ?? new PostTemplate();
            template.TemplateName = name;
            template.SelectedIdentityId = (CboIdentity.SelectedItem as PostingIdentity)?.Id ?? string.Empty;
            template.Content = TxtContent.Text;
            template.SourceFolderPath = _currentSourceFolder;
            template.OrderedImagePaths = _images.Select(i => i.FilePath).ToList();
            template.SelectedGroupIds = _allGroups.Where(g => g.IsSelected).Select(g => g.GroupId).ToList();
            template.UpdatedAt = DateTime.Now;

            if (_editingTemplate == null)
            {
                _templates.Add(template);
                _editingTemplate = template;
                LstTemplates.SelectedItem = template;
            }
            else
            {
                LstTemplates.Items.Refresh();
            }

            _storage.SaveTemplates(_templates);
            AppendLog($"Đã lưu mẫu '{template.TemplateName}' ({template.SelectedGroupIds.Count} nhóm, {template.OrderedImagePaths.Count} ảnh).");
        }

        private void BtnDuplicateTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (LstTemplates.SelectedItem is not PostTemplate source)
            {
                MessageBox.Show("Hãy chọn một mẫu để nhân bản.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var clone = new PostTemplate
            {
                TemplateName = $"{source.TemplateName} (Bản sao)",
                SelectedIdentityId = source.SelectedIdentityId,
                Content = source.Content,
                SourceFolderPath = source.SourceFolderPath,
                OrderedImagePaths = new List<string>(source.OrderedImagePaths),
                SelectedGroupIds = new List<string>(source.SelectedGroupIds),
                UpdatedAt = DateTime.Now
            };

            _templates.Add(clone);
            _storage.SaveTemplates(_templates);
            LstTemplates.SelectedItem = clone;
            AppendLog($"Đã nhân bản thành mẫu '{clone.TemplateName}'.");
        }

        private void BtnDeleteTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (LstTemplates.SelectedItem is not PostTemplate tpl) return;

            var confirm = MessageBox.Show($"Bạn có chắc muốn xóa mẫu '{tpl.TemplateName}'?", "Xác nhận xóa",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            _templates.Remove(tpl);
            _storage.SaveTemplates(_templates);
            BtnNewTemplate_Click(sender, e);
            AppendLog($"Đã xóa mẫu '{tpl.TemplateName}'.");
        }

        private void LstTemplates_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LstTemplates.SelectedItem is not PostTemplate tpl) return;

            _editingTemplate = tpl;
            TxtTemplateName.Text = tpl.TemplateName;
            TxtContent.Text = tpl.Content;
            _currentSourceFolder = tpl.SourceFolderPath;
            TxtFolderInfo.Text = string.IsNullOrEmpty(_currentSourceFolder)
                ? "Chưa chọn thư mục ảnh"
                : $"Thư mục: {_currentSourceFolder}";

            var identity = _identities.FirstOrDefault(x => x.Id == tpl.SelectedIdentityId);
            var selectedSet = new HashSet<string>(tpl.SelectedGroupIds, StringComparer.OrdinalIgnoreCase);

            _isLoadingData = true;
            try
            {
                if (identity != null)
                    CboIdentity.SelectedItem = identity;

                LoadGroupsForIdentity(_storage.LoadWorkspace(), GetSelectedIdentity()?.Id, selectedSet);
            }
            finally
            {
                _isLoadingData = false;
            }

            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());

            // Nạp ảnh đúng thứ tự đã lưu
            _images.Clear();
            foreach (var path in tpl.OrderedImagePaths)
            {
                if (File.Exists(path))
                    _images.Add(new PostImageItem { FilePath = path });
            }
            ReindexImages();
        }

        // ==========================================
        // 2 & 3. HÌNH ẢNH (FOLDER & KÉO THẢ 4 CỘT)
        // ==========================================
        private void BtnPickFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Chọn thư mục chứa hình ảnh bài đăng"
            };
            if (dialog.ShowDialog() != true) return;

            _currentSourceFolder = dialog.FolderName;
            TxtFolderInfo.Text = $"Thư mục: {_currentSourceFolder}";

            var files = Directory.GetFiles(_currentSourceFolder)
                .Where(f => SupportedImageExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _images.Clear();
            foreach (var file in files)
                _images.Add(new PostImageItem { FilePath = file });

            ReindexImages();
            AppendLog($"Đã nạp {_images.Count} hình ảnh từ thư mục: {_currentSourceFolder}");
        }

        private void BtnAddSingleImages_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Chọn thêm hình ảnh",
                Multiselect = true,
                Filter = "Hình ảnh|*.jpg;*.jpeg;*.png;*.webp;*.bmp"
            };
            if (dialog.ShowDialog() != true) return;

            int added = 0;
            foreach (var file in dialog.FileNames)
            {
                if (_images.All(x => !x.FilePath.Equals(file, StringComparison.OrdinalIgnoreCase)))
                {
                    _images.Add(new PostImageItem { FilePath = file });
                    added++;
                }
            }
            ReindexImages();
            AppendLog($"Đã thêm {added} ảnh vào danh sách.");
        }

        private void BtnClearImages_Click(object sender, RoutedEventArgs e)
        {
            _images.Clear();
            _currentSourceFolder = string.Empty;
            TxtFolderInfo.Text = "Chưa chọn thư mục ảnh";
        }

        private void BtnRemoveImage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is PostImageItem item)
            {
                _images.Remove(item);
                ReindexImages();
            }
        }

        private void ReindexImages()
        {
            for (int i = 0; i < _images.Count; i++)
                _images[i].Order = i + 1;
        }

        private void ImageCard_MouseDown(object sender, MouseButtonEventArgs e)
            => _dragStartPoint = e.GetPosition(null);

        private void ImageCard_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;

            Vector diff = _dragStartPoint - e.GetPosition(null);
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                if (sender is FrameworkElement element && element.DataContext is PostImageItem draggedItem)
                {
                    DragDrop.DoDragDrop(element, draggedItem, DragDropEffects.Move);
                }
            }
        }

        private void ImageCard_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(PostImageItem))) return;

            var source = (PostImageItem)e.Data.GetData(typeof(PostImageItem));
            var target = ((FrameworkElement)sender).DataContext as PostImageItem;

            if (source == null || target == null || ReferenceEquals(source, target)) return;

            int oldIndex = _images.IndexOf(source);
            int newIndex = _images.IndexOf(target);
            if (oldIndex >= 0 && newIndex >= 0)
            {
                _images.Move(oldIndex, newIndex);
                ReindexImages();
            }
        }

        // ==========================================
        // 4. DANH SÁCH NHÓM, ĐỒNG BỘ & ĐĂNG BÀI
        // ==========================================
        private void TxtSearchGroup_TextChanged(object sender, TextChangedEventArgs e)
        {
            string keyword = TxtSearchGroup.Text.Trim();
            LstGroups.ItemsSource = string.IsNullOrEmpty(keyword)
                ? _allGroups
                : _allGroups.Where(g => g.GroupName.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        private void GroupCheckBox_Changed(object sender, RoutedEventArgs e) => UpdateSelectedGroupCount();

        private void BtnSelectAllGroups_Click(object sender, RoutedEventArgs e)
        {
            if (LstGroups.ItemsSource is IEnumerable<FacebookGroupItem> visible)
            {
                foreach (var g in visible) g.IsSelected = true;
            }
            UpdateSelectedGroupCount();
        }

        private void BtnDeselectAllGroups_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _allGroups) g.IsSelected = false;
            UpdateSelectedGroupCount();
        }

        private void UpdateSelectedGroupCount()
        {
            int count = _allGroups.Count(g => g.IsSelected);
            TxtSelectedGroupCount.Text = $"Đã chọn: {count} / {_allGroups.Count} nhóm";
        }

        private void BtnAddGroupManual_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new AddItemDialog(
                "Thêm Nhóm Facebook thủ công",
                "Tên nhóm:",
                "URL nhóm (vd: https://www.facebook.com/groups/tennhom/):",
                "https://www.facebook.com/groups/")
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() != true) return;
            if (!dlg.ItemUrl.Contains("facebook.com/groups/", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("URL nhóm cần chứa 'facebook.com/groups/'.", "URL không hợp lệ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string slug = dlg.ItemUrl.TrimEnd('/').Split('/').Last();
            if (_allGroups.Any(g => g.GroupId.Equals(slug, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("Nhóm này đã tồn tại trong danh sách.", "Trùng lặp", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _allGroups.Add(new FacebookGroupItem
            {
                GroupId = slug,
                GroupName = dlg.ItemName,
                GroupUrl = dlg.ItemUrl,
                IsSelected = true
            });
            SaveWorkspaceState();
            UpdateSelectedGroupCount();
            AppendLog($"Đã thêm nhóm thủ công: {dlg.ItemName}");
        }

        private void BtnAddPageManual_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new AddItemDialog(
                "Thêm Fanpage quản lý thủ công",
                "Tên chính xác của Fanpage trên Facebook:",
                "URL Fanpage (tùy chọn):",
                "https://www.facebook.com/")
            { Owner = Window.GetWindow(this) };

            if (dlg.ShowDialog() != true) return;

            var page = new PostingIdentity
            {
                Id = $"page_{Guid.NewGuid():N}",
                Name = dlg.ItemName,
                ProfileUrl = dlg.ItemUrl,
                Type = IdentityType.FanPage
            };
            _identities.Add(page);
            CboIdentity.SelectedItem = page;
            SaveWorkspaceState();
            AppendLog($"Đã thêm Fanpage: {page.Name}");
        }

        private async void BtnStartPost_Click(object sender, RoutedEventArgs e)
        {
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            var selectedGroups = _allGroups.Where(g => g.IsSelected).ToList();

            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách đăng (Tài khoản cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            if (selectedGroups.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất 1 nhóm để đăng bài.", "Thiếu thông tin");
                return;
            }

            if (string.IsNullOrWhiteSpace(TxtContent.Text) && _images.Count == 0)
            {
                MessageBox.Show("Bài đăng cần có nội dung hoặc ít nhất 1 hình ảnh.", "Thiếu nội dung");
                return;
            }

            if (!int.TryParse(TxtMinDelay.Text, out int minDelay) || minDelay < 5) minDelay = 35;
            if (!int.TryParse(TxtMaxDelay.Text, out int maxDelay) || maxDelay < minDelay) maxDelay = Math.Max(minDelay, 75);

            SaveWorkspaceState();
            bool dryRun = ChkDryRun.IsChecked == true;

            foreach (var g in selectedGroups) g.LastPostStatus = string.Empty;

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
                AppendLog($"=== BẮT ĐẦU {(dryRun ? "CHẠY THỬ (DRY RUN)" : "ĐĂNG BÀI THẬT")} | Tư cách: {identity.DisplayName} | {selectedGroups.Count} nhóm | {_images.Count} ảnh ===");
                await _fbService.PostToGroupsAsync(
                    identity,
                    selectedGroups,
                    TxtContent.Text,
                    _images.Select(x => x.FilePath).ToList(),
                    GetSelectedBrowserChannel(),
                    minDelay,
                    maxDelay,
                    dryRun,
                    AppendLog,
                    _cts.Token,
                    _execController);

                ProgressTracker.SetCompleted($"Hoàn tất đăng bài ({selectedGroups.Count} nhóm).", selectedGroups.Count, selectedGroups.Count);
                AppendLog("=== HOÀN TẤT CHIẾN DỊCH ĐĂNG BÀI ===");
            }
            catch (OperationCanceledException)
            {
                ProgressTracker.SetStopped("Đã dừng chiến dịch đăng bài.");
                AppendLog("=== ĐÃ DỪNG THEO YÊU CẦU NGƯỜI DÙNG ===");
            }
            catch (Exception ex)
            {
                ProgressTracker.SetError(ex.Message);
                AppendLog($"LỖI NGHIÊM TRỌNG: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi khi đăng bài", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _execController = null;
                SetBusyState(false);
            }
        }

        private void BtnPausePost_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;
            bool paused = _execController.TogglePause();
            AppendLog(paused ? "⏸ Đã yêu cầu tạm dừng (sẽ dừng ngay tại bước an toàn kế tiếp)..." : "▶ Tiếp tục đăng bài...");
        }

        private void BtnStopPost_Click(object sender, RoutedEventArgs e)
        {
            _execController?.Resume();
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng khẩn cấp...");
        }

        private void UpdatePauseButtonVisual(bool isPaused)
        {
            Dispatcher.Invoke(() =>
            {
                if (isPaused)
                {
                    BtnPausePost.Content = "▶ Tiếp tục";
                    BtnPausePost.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                    BtnPausePost.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2563EB"));
                }
                else
                {
                    BtnPausePost.Content = "⏸ Tạm dừng";
                    BtnPausePost.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                    BtnPausePost.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D97706"));
                }
            });
        }

        private void SetBusyState(bool isBusy)
        {
            IsBusy = isBusy;
            BtnStartPost.IsEnabled = !isBusy;
            BtnPausePost.IsEnabled = isBusy;
            BtnStopPost.IsEnabled = isBusy;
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

        private void TxtContent_TextChanged(object sender, TextChangedEventArgs e)
            => TxtCharCount.Text = $"{TxtContent.Text.Length} ký tự";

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
