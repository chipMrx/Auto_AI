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
        private readonly object _payloadSync = new();
        private AutoPostRunPayload? _committedPayload;
        private AutoPostRunPayload? _pendingSavedPayload;
        private readonly Dictionary<string, AutoPostRunPayload> _committedPayloadsByTemplate = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AutoPostRunPayload> _pendingSavedPayloadsByTemplate = new(StringComparer.OrdinalIgnoreCase);
        private int _payloadRevision;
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
                ChkAutoRepeat.IsChecked = workspace.AutoRepeatTemplates;
                TxtRepeatIntervalMinutes.Text = Math.Max(0, workspace.RepeatIntervalMinutes).ToString();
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

            UpdateSelectedTemplateCount();
            UpdateSelectedGroupCount();
            SelectedIdentityChanged?.Invoke(GetSelectedIdentity());
        }

        private void SaveWorkspaceState()
        {
            int.TryParse(TxtMinDelay.Text, out int minDelay);
            int.TryParse(TxtMaxDelay.Text, out int maxDelay);
            if (!int.TryParse(TxtRepeatIntervalMinutes.Text, out int repeatMinutes) || repeatMinutes < 0)
                repeatMinutes = 5;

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
            existing.AutoRepeatTemplates = ChkAutoRepeat.IsChecked == true;
            existing.RepeatIntervalMinutes = repeatMinutes;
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
            UpdateSelectedTemplateCount();
            AppendLog($"Đã lưu mẫu '{template.TemplateName}' ({template.SelectedGroupIds.Count} nhóm, {template.OrderedImagePaths.Count} ảnh).");

            if (IsBusy)
            {
                if (string.IsNullOrWhiteSpace(TxtContent.Text) && _images.Count == 0)
                {
                    AppendLog("⚠ Mẫu vừa lưu đang trống cả nội dung lẫn hình ảnh nên chưa ghi nhận thay đổi cho chiến dịch đang chạy.");
                }
                else
                {
                    var staged = CreatePayloadSnapshotFromUi(template.Id, template.TemplateName, revision: 0);
                    lock (_payloadSync)
                    {
                        _pendingSavedPayload = staged;
                        if (!string.IsNullOrWhiteSpace(template.Id))
                            _pendingSavedPayloadsByTemplate[template.Id] = staged;
                    }

                    if (IsPaused)
                    {
                        AppendLog($"📝 Đã ghi nhận cập nhật từ mẫu '{template.TemplateName}' ({staged.Content.Length} ký tự, {staged.OrderedImagePaths.Count} ảnh) — bấm '▶ Tiếp tục' để áp dụng cho lượt nhóm tiếp theo (lượt hiện tại giữ nguyên dữ liệu cũ; danh sách & thứ tự nhóm không đổi).");
                    }
                    else
                    {
                        AppendLog($"📝 Đã lưu mẫu '{template.TemplateName}'. Nếu muốn áp dụng dữ liệu mới cho lượt nhóm tiếp theo, hãy bấm '⏸ Tạm dừng' rồi bấm '▶ Tiếp tục'.");
                    }
                }
            }
        }

        private void TemplateBatchCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingData) return;
            UpdateSelectedTemplateCount();
            _storage.SaveTemplates(_templates);
        }

        private void BtnSelectAllTemplates_Click(object sender, RoutedEventArgs e)
        {
            _isLoadingData = true;
            try
            {
                foreach (var t in _templates) t.IsSelectedForBatch = true;
            }
            finally
            {
                _isLoadingData = false;
            }
            UpdateSelectedTemplateCount();
            _storage.SaveTemplates(_templates);
        }

        private void BtnDeselectAllTemplates_Click(object sender, RoutedEventArgs e)
        {
            _isLoadingData = true;
            try
            {
                foreach (var t in _templates) t.IsSelectedForBatch = false;
            }
            finally
            {
                _isLoadingData = false;
            }
            UpdateSelectedTemplateCount();
            _storage.SaveTemplates(_templates);
        }

        private void UpdateSelectedTemplateCount()
        {
            if (TxtSelectedTemplateCount == null) return;
            int selected = _templates.Count(t => t.IsSelectedForBatch);
            TxtSelectedTemplateCount.Text = selected > 0
                ? $"Chạy chuỗi: {selected}/{_templates.Count} mẫu"
                : "Chạy chuỗi: 0 mẫu";
        }

        private AutoPostRunPayload CreatePayloadSnapshotFromUi(string templateId, string templateName, int revision)
        {
            if (!int.TryParse(TxtMinDelay.Text, out int minDelay) || minDelay < 5) minDelay = 35;
            if (!int.TryParse(TxtMaxDelay.Text, out int maxDelay) || maxDelay < minDelay) maxDelay = Math.Max(minDelay, 75);

            return new AutoPostRunPayload
            {
                Revision = revision,
                TemplateId = templateId,
                TemplateName = templateName,
                Content = TxtContent.Text ?? string.Empty,
                OrderedImagePaths = _images.Select(x => x.FilePath).ToList(),
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                DryRun = ChkDryRun.IsChecked == true
            };
        }

        private AutoPostRunPayload GetCommittedPayloadSnapshot()
        {
            lock (_payloadSync)
            {
                return _committedPayload ?? new AutoPostRunPayload();
            }
        }

        private AutoPostRunPayload? GetCommittedPayloadForTemplate(string templateId)
        {
            lock (_payloadSync)
            {
                if (!string.IsNullOrWhiteSpace(templateId) &&
                    _committedPayloadsByTemplate.TryGetValue(templateId, out var found))
                {
                    return found;
                }
                return _committedPayload;
            }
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
            UpdateSelectedTemplateCount();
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
            UpdateSelectedTemplateCount();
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

        private AutoPostBatchEntry? BuildBatchEntryFromTemplate(
            PostTemplate tpl,
            AccountWorkspaceData workspace,
            PostingIdentity? fallbackIdentity,
            int minDelay,
            int maxDelay,
            bool dryRun)
        {
            if (string.IsNullOrWhiteSpace(tpl.Content) && (tpl.OrderedImagePaths == null || tpl.OrderedImagePaths.Count == 0))
            {
                AppendLog($"⚠ Bỏ qua mẫu '{tpl.TemplateName}': chưa có nội dung và chưa có hình ảnh.");
                return null;
            }

            var identity = _identities.FirstOrDefault(x => string.Equals(x.Id, tpl.SelectedIdentityId, StringComparison.OrdinalIgnoreCase))
                ?? fallbackIdentity
                ?? _identities.FirstOrDefault();

            if (identity == null)
            {
                AppendLog($"⚠ Bỏ qua mẫu '{tpl.TemplateName}': chưa có tư cách đăng hợp lệ.");
                return null;
            }

            var selectedGroupIdSet = new HashSet<string>(tpl.SelectedGroupIds ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            if (selectedGroupIdSet.Count == 0)
            {
                AppendLog($"⚠ Bỏ qua mẫu '{tpl.TemplateName}': chưa lưu nhóm đăng nào (hãy chọn nhóm rồi bấm 'Lưu / Cập nhật mẫu').");
                return null;
            }

            // Nếu tư cách của mẫu trùng tư cách đang hiển thị trên UI -> ưu tiên dùng object _allGroups để trạng thái đăng hiện trực tiếp trên danh sách
            string? currentUiIdentityId = GetSelectedIdentity()?.Id;
            List<FacebookGroupItem> sourceGroups = string.Equals(identity.Id, currentUiIdentityId, StringComparison.OrdinalIgnoreCase)
                ? _allGroups.ToList()
                : workspace.GetGroupsForIdentity(identity.Id);

            // Dự phòng nếu nhóm nằm ở tập Groups chung (workspace cũ)
            var groupLookup = new Dictionary<string, FacebookGroupItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in sourceGroups)
            {
                if (!string.IsNullOrWhiteSpace(g.GroupId) && !groupLookup.ContainsKey(g.GroupId))
                    groupLookup[g.GroupId] = g;
            }
            if (workspace.Groups != null)
            {
                foreach (var g in workspace.Groups)
                {
                    if (!string.IsNullOrWhiteSpace(g.GroupId) && !groupLookup.ContainsKey(g.GroupId))
                        groupLookup[g.GroupId] = g;
                }
            }

            var resolvedGroups = new List<FacebookGroupItem>();
            foreach (var gid in tpl.SelectedGroupIds!)
            {
                if (groupLookup.TryGetValue(gid, out var found))
                {
                    found.LastPostStatus = string.Empty;
                    resolvedGroups.Add(found);
                }
            }

            if (resolvedGroups.Count == 0)
            {
                AppendLog($"⚠ Bỏ qua mẫu '{tpl.TemplateName}': không khớp được nhóm nào thuộc tư cách {identity.DisplayName}.");
                return null;
            }

            var payload = new AutoPostRunPayload
            {
                Revision = 1,
                TemplateId = tpl.Id,
                TemplateName = tpl.TemplateName,
                Content = tpl.Content ?? string.Empty,
                OrderedImagePaths = (tpl.OrderedImagePaths ?? new List<string>()).ToList(),
                MinDelaySeconds = minDelay,
                MaxDelaySeconds = maxDelay,
                DryRun = dryRun
            };

            return new AutoPostBatchEntry
            {
                TemplateId = tpl.Id,
                TemplateName = tpl.TemplateName,
                Identity = identity,
                TargetGroups = resolvedGroups,
                Payload = payload
            };
        }

        private async void BtnStartPost_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(TxtMinDelay.Text, out int minDelay) || minDelay < 5) minDelay = 35;
            if (!int.TryParse(TxtMaxDelay.Text, out int maxDelay) || maxDelay < minDelay) maxDelay = Math.Max(minDelay, 75);
            if (!int.TryParse(TxtRepeatIntervalMinutes.Text, out int repeatMinutes) || repeatMinutes < 0) repeatMinutes = 5;

            SaveWorkspaceState();
            bool dryRun = ChkDryRun.IsChecked == true;
            bool autoRepeat = ChkAutoRepeat.IsChecked == true;
            var checkedTemplates = _templates.Where(t => t.IsSelectedForBatch).ToList();

            // CHẾ ĐỘ 1: Chạy tuần tự nhiều mẫu đã tích và/hoặc Tự động lặp lại
            if (checkedTemplates.Count > 0 || autoRepeat)
            {
                var workspace = _storage.LoadWorkspace();
                var fallbackIdentity = CboIdentity.SelectedItem as PostingIdentity;
                var entries = new List<AutoPostBatchEntry>();

                if (checkedTemplates.Count > 0)
                {
                    foreach (var tpl in checkedTemplates)
                    {
                        var entry = BuildBatchEntryFromTemplate(tpl, workspace, fallbackIdentity, minDelay, maxDelay, dryRun);
                        if (entry != null) entries.Add(entry);
                    }

                    if (entries.Count == 0)
                    {
                        MessageBox.Show(
                            "Các mẫu bài đăng được tích hiện chưa có đủ nội dung/ảnh hoặc chưa lưu nhóm nào.\nHãy mở từng mẫu, tích chọn nhóm rồi bấm 'Lưu / Cập nhật mẫu'.",
                            "Chưa thể chạy chuỗi bài đăng",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }

                    // Bắt buộc tất cả mẫu bài đăng trong chuỗi phải thuộc CÙNG 1 tư cách thực hiện
                    var baseIdentity = entries[0].Identity;
                    var conflictEntries = entries
                        .Where(x => !FacebookSessionCoordinator.AreSameIdentity(x.Identity, baseIdentity))
                        .ToList();
                    if (conflictEntries.Count > 0)
                    {
                        string detailList = string.Join("\n", entries.Select(x => $"• {x.TemplateName}: {x.Identity.DisplayName}"));
                        MessageBox.Show(
                            $"Không được phép chạy Auto Poster với nhiều tư cách khác nhau trong cùng một phiên!\n\n{detailList}\n\nVui lòng chỉ tích các mẫu thuộc CÙNG 1 tư cách (ví dụ cùng là {baseIdentity.DisplayName}).",
                            "Khác tư cách thực hiện",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }
                }
                else
                {
                    // Bật 'Tự động lặp lại' nhưng chưa tích ô nào ở cột 1 -> lặp lại chính bài đang mở trên màn hình
                    var selectedGroups = _allGroups.Where(g => g.IsSelected).ToList();
                    if (fallbackIdentity == null || selectedGroups.Count == 0 || (string.IsNullOrWhiteSpace(TxtContent.Text) && _images.Count == 0))
                    {
                        MessageBox.Show(
                            "Hãy tích chọn các mẫu muốn lặp lại ở cột '1. MẪU BÀI' (hoặc chọn tư cách, nhóm và nhập nội dung cho bài đang mở).",
                            "Thiếu thông tin",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }

                    foreach (var g in selectedGroups) g.LastPostStatus = string.Empty;
                    string currentTplId = _editingTemplate?.Id ?? "__current__";
                    string currentTplName = string.IsNullOrWhiteSpace(TxtTemplateName.Text) ? "Bài đang soạn" : TxtTemplateName.Text.Trim();
                    var singlePayload = CreatePayloadSnapshotFromUi(currentTplId, currentTplName, revision: 1);

                    entries.Add(new AutoPostBatchEntry
                    {
                        TemplateId = currentTplId,
                        TemplateName = currentTplName,
                        Identity = fallbackIdentity,
                        TargetGroups = selectedGroups,
                        Payload = singlePayload
                    });
                }

                // Kiểm tra tư cách so với phiên Chrome đang hoạt động (nếu có chức năng khác đang chạy)
                if (!FacebookSessionCoordinator.Shared.ValidateCanJoin("Auto Poster", entries[0].Identity, out string joinErr))
                {
                    MessageBox.Show(joinErr, "Không được phép chạy song song", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                lock (_payloadSync)
                {
                    _payloadRevision = 1;
                    _committedPayload = entries[0].Payload;
                    _pendingSavedPayload = null;
                    _committedPayloadsByTemplate.Clear();
                    _pendingSavedPayloadsByTemplate.Clear();
                    foreach (var entry in entries)
                    {
                        _committedPayloadsByTemplate[entry.TemplateId] = entry.Payload;
                    }
                }

                _execController = new TaskExecutionController();
                _execController.ProgressChanged += snap =>
                {
                    ProgressTracker.UpdateFromSnapshot(snap);
                    ProgressChanged?.Invoke(snap);
                };
                _execController.PauseStateChanged += paused => UpdatePauseButtonVisual(paused);

                SetBusyState(true);
                _cts = new CancellationTokenSource();

                int totalGroups = entries.Sum(x => x.TargetGroups.Count);
                try
                {
                    AppendLog($"=== BẮT ĐẦU {(autoRepeat ? "TỰ ĐỘNG LẶP LẠI" : "ĐĂNG TUẦN TỰ")} {(dryRun ? "(DRY RUN)" : "(ĐĂNG THẬT)")} | {entries.Count} bài đăng | {totalGroups} lượt nhóm/vòng" +
                              (autoRepeat ? $" | Nghỉ giữa vòng: {repeatMinutes} phút ===" : " ==="));

                    await _fbService.PostTemplatesSequentiallyAsync(
                        entries,
                        GetSelectedBrowserChannel(),
                        autoRepeat,
                        repeatMinutes,
                        AppendLog,
                        _cts.Token,
                        _execController,
                        GetCommittedPayloadForTemplate,
                        () => entries.Select(e => new AutoPostBatchEntry
                        {
                            TemplateId = e.TemplateId,
                            TemplateName = e.TemplateName,
                            Identity = e.Identity,
                            TargetGroups = e.TargetGroups,
                            Payload = GetCommittedPayloadForTemplate(e.TemplateId) ?? e.Payload
                        }).ToList());

                    ProgressTracker.SetCompleted($"Hoàn tất chuỗi {entries.Count} bài đăng ({totalGroups} lượt nhóm).", totalGroups, totalGroups);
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
                    lock (_payloadSync)
                    {
                        _committedPayload = null;
                        _pendingSavedPayload = null;
                        _committedPayloadsByTemplate.Clear();
                        _pendingSavedPayloadsByTemplate.Clear();
                        _payloadRevision = 0;
                    }
                    _execController = null;
                    SetBusyState(false);
                }
                return;
            }

            // CHẾ ĐỘ 2: Đăng 1 bài đang mở (khi không tích mẫu nào ở cột 1 và không bật Tự động lặp lại)
            var identity = CboIdentity.SelectedItem as PostingIdentity;
            var selectedSingleGroups = _allGroups.Where(g => g.IsSelected).ToList();

            if (identity == null)
            {
                MessageBox.Show("Vui lòng chọn tư cách đăng (Tài khoản cá nhân hoặc Fanpage).", "Thiếu thông tin");
                return;
            }

            if (selectedSingleGroups.Count == 0)
            {
                MessageBox.Show("Vui lòng chọn ít nhất 1 nhóm để đăng bài.", "Thiếu thông tin");
                return;
            }

            if (string.IsNullOrWhiteSpace(TxtContent.Text) && _images.Count == 0)
            {
                MessageBox.Show("Bài đăng cần có nội dung hoặc ít nhất 1 hình ảnh.", "Thiếu nội dung");
                return;
            }

            if (!FacebookSessionCoordinator.Shared.ValidateCanJoin("Auto Poster", identity, out string singleJoinErr))
            {
                MessageBox.Show(singleJoinErr, "Không được phép chạy song song", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            foreach (var g in selectedSingleGroups) g.LastPostStatus = string.Empty;

            var initialPayload = CreatePayloadSnapshotFromUi(_editingTemplate?.Id ?? string.Empty, TxtTemplateName.Text.Trim(), revision: 1);
            lock (_payloadSync)
            {
                _payloadRevision = 1;
                _committedPayload = initialPayload;
                _pendingSavedPayload = null;
                _committedPayloadsByTemplate.Clear();
                _pendingSavedPayloadsByTemplate.Clear();
            }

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
                AppendLog($"=== BẮT ĐẦU {(dryRun ? "CHẠY THỬ (DRY RUN)" : "ĐĂNG BÀI THẬT")} | Tư cách: {identity.DisplayName} | {selectedSingleGroups.Count} nhóm | {initialPayload.OrderedImagePaths.Count} ảnh ===");
                await _fbService.PostToGroupsAsync(
                    identity,
                    selectedSingleGroups,
                    initialPayload.Content,
                    initialPayload.OrderedImagePaths,
                    GetSelectedBrowserChannel(),
                    initialPayload.MinDelaySeconds,
                    initialPayload.MaxDelaySeconds,
                    initialPayload.DryRun,
                    AppendLog,
                    _cts.Token,
                    _execController,
                    GetCommittedPayloadSnapshot);

                ProgressTracker.SetCompleted($"Hoàn tất đăng bài ({selectedSingleGroups.Count} nhóm).", selectedSingleGroups.Count, selectedSingleGroups.Count);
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
                lock (_payloadSync)
                {
                    _committedPayload = null;
                    _pendingSavedPayload = null;
                    _committedPayloadsByTemplate.Clear();
                    _pendingSavedPayloadsByTemplate.Clear();
                    _payloadRevision = 0;
                }
                _execController = null;
                SetBusyState(false);
            }
        }

        private void BtnPausePost_Click(object sender, RoutedEventArgs e)
        {
            if (_execController == null) return;

            bool wasPaused = _execController.IsPaused;
            if (wasPaused)
            {
                var appliedList = new List<AutoPostRunPayload>();
                lock (_payloadSync)
                {
                    if (_pendingSavedPayloadsByTemplate.Count > 0)
                    {
                        foreach (var kv in _pendingSavedPayloadsByTemplate)
                        {
                            _payloadRevision++;
                            var committed = new AutoPostRunPayload
                            {
                                Revision = _payloadRevision,
                                TemplateId = kv.Value.TemplateId,
                                TemplateName = kv.Value.TemplateName,
                                Content = kv.Value.Content,
                                OrderedImagePaths = kv.Value.OrderedImagePaths,
                                MinDelaySeconds = kv.Value.MinDelaySeconds,
                                MaxDelaySeconds = kv.Value.MaxDelaySeconds,
                                DryRun = kv.Value.DryRun
                            };
                            _committedPayloadsByTemplate[kv.Key] = committed;
                            if (_committedPayloadsByTemplate.ContainsKey("__current__"))
                                _committedPayloadsByTemplate["__current__"] = committed;
                            _committedPayload = committed;
                            appliedList.Add(committed);
                        }
                        _pendingSavedPayloadsByTemplate.Clear();
                        _pendingSavedPayload = null;
                    }
                    else if (_pendingSavedPayload != null)
                    {
                        _payloadRevision++;
                        var committed = new AutoPostRunPayload
                        {
                            Revision = _payloadRevision,
                            TemplateId = _pendingSavedPayload.TemplateId,
                            TemplateName = _pendingSavedPayload.TemplateName,
                            Content = _pendingSavedPayload.Content,
                            OrderedImagePaths = _pendingSavedPayload.OrderedImagePaths,
                            MinDelaySeconds = _pendingSavedPayload.MinDelaySeconds,
                            MaxDelaySeconds = _pendingSavedPayload.MaxDelaySeconds,
                            DryRun = _pendingSavedPayload.DryRun
                        };
                        _committedPayload = committed;
                        _pendingSavedPayload = null;
                        appliedList.Add(committed);
                    }
                }

                if (appliedList.Count > 0)
                {
                    SaveWorkspaceState();
                    foreach (var applied in appliedList)
                    {
                        AppendLog($"🔄 Đã chốt áp dụng dữ liệu mới từ mẫu '{applied.TemplateName}' (bản #{applied.Revision}: {applied.Content.Length} ký tự, {applied.OrderedImagePaths.Count} ảnh, nghỉ {applied.MinDelaySeconds}–{applied.MaxDelaySeconds}s, {(applied.DryRun ? "Dry Run" : "Đăng thật")}) — sẽ dùng cho lượt nhóm tiếp theo!");
                    }
                }
            }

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
