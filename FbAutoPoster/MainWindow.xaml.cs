using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using FbAutoPoster.Views;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace FbAutoPoster
{
    public partial class MainWindow : Window
    {
        private const string AppDisplayName = "Auto Poster";
        private const string AutoPosterFeatureId = "auto_poster";
        private const string GroupStrollFeatureId = "group_stroll";
        private const string UnfollowAllFeatureId = "unfollow_all";
        private const string LeaveGroupsFeatureId = "leave_groups";
        private const string VisitFriendsFeatureId = "visit_friends";
        private const string TextToSpeechFeatureId = "util_tts";
        private const string ShopeeLiveCoinFeatureId = "util_shopee_live_coin";

        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();
        private readonly FeatureHubView _featureHubView = new();
        private readonly List<FeatureItem> _features = new();

        private readonly FeatureItem _autoPosterFeature;
        private readonly FeatureItem _strollFeature;
        private readonly FeatureItem _unfollowFeature;
        private readonly FeatureItem _leaveGroupsFeature;
        private readonly FeatureItem _visitFriendsFeature;
        private readonly FeatureItem _ttsFeature;
        private readonly FeatureItem _shopeeLiveFeature;

        private AutoPosterView? _autoPosterView;
        private StrollView? _strollView;
        private UnfollowView? _unfollowView;
        private LeaveGroupsView? _leaveGroupsView;
        private VisitFriendsView? _visitFriendsView;
        private TextToSpeechView? _ttsView;
        private ShopeeLiveCoinView? _shopeeLiveView;

        private FeaturePlatform _activeDetailPlatform = FeaturePlatform.Facebook;
        private readonly PlatformAuthState _fbAuth = new();
        private readonly PlatformAuthState _ttAuth = new();
        private readonly PlatformAuthState _ytAuth = new();

        private bool _isMenuBusy;
        private CancellationTokenSource? _menuCts;

        private WinForms.NotifyIcon? _trayIcon;
        private WinForms.ToolStripMenuItem? _trayStatusItem;
        private WinForms.ToolStripMenuItem? _trayScheduleItem;
        private WinForms.ToolStripMenuItem? _trayStartupItem;
        private Drawing.Icon? _trayIconAsset;
        private bool _allowRealExit;
        private bool _hasShownTrayBalloon;

        private DispatcherTimer? _shopeeScheduleTimer;
        private string _lastTriggeredScheduleKey = string.Empty;

        public MainWindow()
        {
            InitializeComponent();
            ApplySafeWindowBounds();

            // ====== NHÓM TÍNH NĂNG FACEBOOK ======
            _autoPosterFeature = new FeatureItem
            {
                Id = AutoPosterFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Auto Poster",
                Subtitle = "Đăng bài tự động lên Nhóm & Fanpage",
                Description = "Quản lý mẫu bài đăng, sắp xếp ảnh kéo-thả 4 cột, đồng bộ nhóm/Fanpage thực tế và tự động vượt các bước xác nhận khi đăng bài.",
                IconGlyph = "📢",
                AccentColor = "#2563EB",
                AccentLightColor = "#EFF6FF",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _strollFeature = new FeatureItem
            {
                Id = GroupStrollFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Đi dạo",
                Subtitle = "Like • Follow • Comment dạo từng nhóm",
                Description = "Tự động ghé từng nhóm, tùy chọn tích Like / Follow / Comment theo từng dòng. Lướt 3–5 phút hoặc 10 bài đầu rồi tự chuyển sang nhóm tiếp theo.",
                IconGlyph = "🚶",
                AccentColor = "#059669",
                AccentLightColor = "#ECFDF5",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _unfollowFeature = new FeatureItem
            {
                Id = UnfollowAllFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Unfollow hàng loạt",
                Subtitle = "Bỏ theo dõi toàn bộ danh sách Following",
                Description = "Tự động mở danh sách đang theo dõi (/me/following) của Cá nhân hoặc Fanpage và lần lượt bỏ theo dõi toàn bộ (có hỗ trợ danh sách ngoại lệ).",
                IconGlyph = "🚫",
                AccentColor = "#DC2626",
                AccentLightColor = "#FEF2F2",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _leaveGroupsFeature = new FeatureItem
            {
                Id = LeaveGroupsFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Rời nhóm hàng loạt",
                Subtitle = "Lọc & chọn những nhóm cần rời khỏi nhóm",
                Description = "Lọc nhanh nhóm theo nhiều từ khóa/URL, tích chọn các nhóm muốn rời và tự động thực hiện Đã tham gia → Rời nhóm → Xác nhận tuần tự.",
                IconGlyph = "🚪",
                AccentColor = "#EA580C",
                AccentLightColor = "#FFF7ED",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _visitFriendsFeature = new FeatureItem
            {
                Id = VisitFriendsFeatureId,
                Platform = FeaturePlatform.Facebook,
                Category = "Facebook",
                Name = "Ghé thăm & Like",
                Subtitle = "Ghé tường bạn bè tương tác • theo dõi & Like bài",
                Description = "Quét danh sách bạn bè tương tác gần đây, đang theo dõi và người theo dõi; sau đó tự động ghé tường từng người và Like các bài viết mới nhất.",
                IconGlyph = "👋",
                AccentColor = "#7C3AED",
                AccentLightColor = "#F5F3FF",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _features.Add(_autoPosterFeature);
            _features.Add(_strollFeature);
            _features.Add(_visitFriendsFeature);
            _features.Add(_unfollowFeature);
            _features.Add(_leaveGroupsFeature);

            // ====== NHÓM TÍNH NĂNG TIKTOK ======
            _features.Add(new FeatureItem
            {
                Id = "tiktok_upcoming",
                Platform = FeaturePlatform.TikTok,
                Category = "TikTok",
                Name = "Auto TikTok",
                Subtitle = "Đăng video & tương tác tự động TikTok",
                Description = "Khu vực dành sẵn cho nhóm tính năng TikTok (tự động đăng video ngắn, tương tác kênh, quản lý tài khoản TikTok...).",
                IconGlyph = "🎵",
                AccentColor = "#111827",
                AccentLightColor = "#FDF2F8",
                StatusText = "Sắp ra mắt",
                StatusBackground = "#F3F4F6",
                StatusForeground = "#6B7280",
                SummaryInfo = "Sẵn sàng tích hợp các module TikTok mới",
                IsAvailable = false,
                IsEnabled = false
            });

            // ====== NHÓM TÍNH NĂNG YOUTUBE ======
            _features.Add(new FeatureItem
            {
                Id = "youtube_upcoming",
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Auto YouTube",
                Subtitle = "Đăng video / Shorts & quản lý kênh YouTube",
                Description = "Khu vực dành sẵn cho nhóm tính năng YouTube (tự động tải lên Video/Shorts, điền mô tả/hashtag, tương tác kênh...).",
                IconGlyph = "▶️",
                AccentColor = "#DC2626",
                AccentLightColor = "#FEF2F2",
                StatusText = "Sắp ra mắt",
                StatusBackground = "#F3F4F6",
                StatusForeground = "#6B7280",
                SummaryInfo = "Sẵn sàng tích hợp các module YouTube mới",
                IsAvailable = false,
                IsEnabled = false
            });

            // ====== DANH MỤC TIỆN ÍCH ======
            _ttsFeature = new FeatureItem
            {
                Id = TextToSpeechFeatureId,
                Platform = FeaturePlatform.Utilities,
                Category = "Tiện ích",
                Name = "Text to Speech",
                Subtitle = "Chuyển văn bản thành giọng nói (MP3 / WAV)",
                Description = "Chuyển văn bản tiếng Việt hoặc đa ngôn ngữ thành giọng đọc tự nhiên, nghe thử trực tiếp với chỉnh tốc độ/âm lượng và xuất file MP3 hoặc WAV offline.",
                IconGlyph = "🔊",
                AccentColor = "#0D9488",
                AccentLightColor = "#F0FDFA",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };
            _features.Add(_ttsFeature);

            _shopeeLiveFeature = new FeatureItem
            {
                Id = ShopeeLiveCoinFeatureId,
                Platform = FeaturePlatform.Utilities,
                Category = "Tiện ích",
                Name = "Bào Xu Shopee (Live / Drama / Video)",
                Subtitle = "Tự động bào xu Shopee Live, Drama & Video trên Android thật",
                Description = "Kết nối thiết bị Android thật qua ADB (Wi-Fi / USB), hỗ trợ đủ 3 chế độ: Shopee Live (lọc Khám phá, chờ & nhận rương Xu), Shopee Drama (xem phim, nhận rương bất ngờ & mốc 1p–90p) và Shopee Video (tự lướt video ngắn, điểm danh & nhận thưởng), kèm giảm sáng & bảo vệ nhiệt độ–pin.",
                IconGlyph = "🪙",
                AccentColor = "#EA580C",
                AccentLightColor = "#FFF7ED",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };
            _features.Add(_shopeeLiveFeature);

            _featureHubView.FeatureSelected += OnFeatureSelected;
            _featureHubView.LoginRequested += platform => HandlePlatformLogin(platform);
            _featureHubView.LogoutRequested += platform => HandlePlatformLogout(platform);
            _featureHubView.SyncRequested += platform => HandlePlatformSync(platform);
            _featureHubView.SetFeatures(_features);
            FacebookSessionCoordinator.Shared.StateChanged += _ => UpdateRunningIndicators();

            InitializeLoginStatusFromDisk();
            InitializeSystemTray();
            InitializeShopeeAutoScheduler();
            Loaded += MainWindow_Loaded;
            Closed += MainWindow_Closed;
            if (Application.Current != null)
            {
                Application.Current.SessionEnding += (_, _) => _allowRealExit = true;
            }

            ShowFeatureHub();

            if (App.StartMinimized)
            {
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (App.StartMinimized)
            {
                HideToTray(showBalloon: false);
            }
        }

        // ==========================================
        // KÍCH THƯỚC KHỞI ĐỘNG GỌN 1024x600 (VẪN CHO KÉO GIÃN & PHÓNG TO TỰ DO)
        // ==========================================
        private void ApplySafeWindowBounds()
        {
            var workArea = SystemParameters.WorkArea;
            double startW = Math.Min(1024, Math.Max(640, workArea.Width - 8));
            double startH = Math.Min(600, Math.Max(440, workArea.Height - 8));

            MinWidth = Math.Min(MinWidth, startW);
            MinHeight = Math.Min(MinHeight, startH);
            Width = startW;
            Height = startH;
        }

        // ==========================================
        // TRẠNG THÁI ĐĂNG NHẬP & THAO TÁC TÀI KHOẢN THEO NỀN TẢNG
        // ==========================================
        private void InitializeLoginStatusFromDisk()
        {
            var workspace = _storage.LoadWorkspace();
            bool hasProfile = _fbService.HasSavedFacebookProfile();

            _fbAuth.IsLoggedIn = hasProfile && (workspace.IsFacebookLoggedIn || workspace.Groups.Count > 0 || workspace.Identities.Count > 1);
            _fbAuth.AccountName = !string.IsNullOrWhiteSpace(workspace.FacebookAccountName)
                ? workspace.FacebookAccountName
                : (workspace.Identities.FirstOrDefault()?.Name ?? string.Empty);

            SyncAuthUIEverywhere();
        }

        private void SyncAuthUIEverywhere()
        {
            bool anyBusy = IsAnyTaskRunning();

            // 1. Cập nhật ngay trong tiêu đề từng nhóm (Facebook / TikTok / YouTube) trên màn hình Dashboard
            _featureHubView.UpdatePlatformAuthStates(_fbAuth, _ttAuth, _ytAuth, anyBusy);

            // 2. Cập nhật cụm nút gọn trên thanh trên cùng khi đang ở màn hình chi tiết chức năng
            var activeAuth = _activeDetailPlatform switch
            {
                FeaturePlatform.Facebook => _fbAuth,
                FeaturePlatform.TikTok => _ttAuth,
                _ => _ytAuth
            };

            if (activeAuth.IsLoggedIn)
            {
                BadgeDetailLoginStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
                TxtDetailLoginStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
                TxtDetailLoginStatus.Text = string.IsNullOrWhiteSpace(activeAuth.AccountName)
                    ? "● Đã đăng nhập"
                    : $"● Đã đăng nhập ({activeAuth.AccountName})";
            }
            else
            {
                BadgeDetailLoginStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F3F4F6"));
                TxtDetailLoginStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6B7280"));
                TxtDetailLoginStatus.Text = "○ Chưa đăng nhập";
            }

            BtnDetailLogin.Content = activeAuth.IsLoggedIn ? "Đăng nhập lại" : "Đăng nhập";
            BtnDetailLogin.IsEnabled = !anyBusy;
            BtnDetailLogout.IsEnabled = !anyBusy && activeAuth.IsLoggedIn;

            // Cho phép bấm 'Đồng bộ nhóm' ngay trong màn hình chi tiết Facebook khi đang chạy song song (sẽ kiểm tra cùng tư cách & xếp hàng)
            bool canSyncDetail = _activeDetailPlatform == FeaturePlatform.Facebook
                ? (!_isMenuBusy && !IsExclusiveFacebookTaskRunning())
                : !anyBusy;
            BtnDetailSyncGroups.IsEnabled = canSyncDetail;
            UpdateDetailSyncButtonTooltip();
        }

        private bool IsExclusiveFacebookTaskRunning()
            => (_unfollowView?.IsBusy == true) || (_leaveGroupsView?.IsBusy == true);

        private PostingIdentity? GetActiveDetailSelectedIdentity()
        {
            if (MainContentHost.Content is AutoPosterView ap) return ap.GetSelectedIdentity();
            if (MainContentHost.Content is StrollView st) return st.GetSelectedIdentity();
            if (MainContentHost.Content is LeaveGroupsView lg) return lg.GetSelectedIdentity();
            if (MainContentHost.Content is UnfollowView uf) return uf.GetSelectedIdentity();
            if (MainContentHost.Content is VisitFriendsView vf) return vf.GetSelectedIdentity();
            return null;
        }

        private void UpdateDetailSyncButtonTooltip()
        {
            var selected = GetActiveDetailSelectedIdentity();
            BtnDetailSyncGroups.ToolTip = selected != null
                ? $"Đồng bộ nhóm cho tư cách đang chọn: {selected.DisplayName}"
                : "Đồng bộ danh sách nhóm theo tư cách đang chọn";
        }

        private void BtnDetailLogin_Click(object sender, RoutedEventArgs e) => HandlePlatformLogin(_activeDetailPlatform);
        private void BtnDetailLogout_Click(object sender, RoutedEventArgs e) => HandlePlatformLogout(_activeDetailPlatform);
        private void BtnDetailSyncGroups_Click(object sender, RoutedEventArgs e) => HandlePlatformSync(_activeDetailPlatform, GetActiveDetailSelectedIdentity());

        private async void HandlePlatformLogin(FeaturePlatform platform)
        {
            if (platform != FeaturePlatform.Facebook)
            {
                MessageBox.Show(
                    $"Tính năng đăng nhập cho {platform} đang được phát triển (sắp ra mắt).",
                    "Thông báo",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (IsAnyTaskRunning()) return;

            var workspace = _storage.LoadWorkspace();
            string channel = string.IsNullOrWhiteSpace(workspace.PreferredBrowserChannel) ? "chrome" : workspace.PreferredBrowserChannel;

            SetMenuBusyState(true, "Đang mở Facebook để đăng nhập...");
            _menuCts = new CancellationTokenSource();
            try
            {
                bool loggedIn = await _fbService.OpenForManualLoginAsync(channel, LogFromTopBar, _menuCts.Token);
                _fbAuth.IsLoggedIn = loggedIn;

                var latest = _storage.LoadWorkspace();
                latest.IsFacebookLoggedIn = loggedIn;
                _storage.SaveWorkspace(latest);

                LogFromTopBar(loggedIn
                    ? "Trạng thái Facebook: Đã đăng nhập."
                    : "Chưa phát hiện phiên đăng nhập Facebook mới.");
            }
            catch (OperationCanceledException)
            {
                LogFromTopBar("Đã hủy phiên mở trình duyệt đăng nhập.");
            }
            catch (Exception ex)
            {
                LogFromTopBar($"LỖI đăng nhập: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đăng nhập", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetMenuBusyState(false, string.Empty);
            }
        }

        private void HandlePlatformLogout(FeaturePlatform platform)
        {
            if (platform != FeaturePlatform.Facebook) return;
            if (IsAnyTaskRunning())
            {
                MessageBox.Show("Đang có tác vụ chạy, vui lòng dừng tác vụ trước khi đăng xuất.", "Đang bận",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                "Bạn có chắc muốn đăng xuất Facebook?\nPhiên đăng nhập lưu cục bộ trong thư mục fb_profile sẽ bị xóa.",
                "Xác nhận đăng xuất",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                _fbService.LogoutFacebook(LogFromTopBar);
                _fbAuth.IsLoggedIn = false;
                _fbAuth.AccountName = string.Empty;

                var workspace = _storage.LoadWorkspace();
                workspace.IsFacebookLoggedIn = false;
                workspace.FacebookAccountName = string.Empty;
                _storage.SaveWorkspace(workspace);

                SyncAuthUIEverywhere();
                MessageBox.Show("Đã đăng xuất Facebook thành công.", "Đăng xuất", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogFromTopBar($"LỖI đăng xuất: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đăng xuất", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void HandlePlatformSync(FeaturePlatform platform, PostingIdentity? targetIdentity = null)
        {
            if (platform != FeaturePlatform.Facebook)
            {
                MessageBox.Show(
                    $"Tính năng đồng bộ cho {platform} đang được phát triển (sắp ra mắt).",
                    "Thông báo",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (_isMenuBusy) return;

            bool syncSingleIdentity = targetIdentity != null;
            if (syncSingleIdentity)
            {
                // Đồng bộ theo 1 tư cách ở màn hình chi tiết -> được phép chạy song song nếu CÙNG tư cách phiên Chrome đang chạy
                if (!FacebookSessionCoordinator.Shared.ValidateCanJoin("Đồng bộ nhóm", targetIdentity, out string joinErr))
                {
                    MessageBox.Show(joinErr, "Không được phép chạy song song", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            else
            {
                // Đồng bộ tất cả tư cách ở Dashboard phải chuyển đổi qua lại nhiều Fanpage -> không được chạy chung khi phiên khác đang chạy
                if (!FacebookSessionCoordinator.Shared.ValidateCanAcquireExclusive("Đồng bộ tất cả tư cách", out string exclErr))
                {
                    MessageBox.Show(
                        exclErr + "\n\nMẹo: Nếu chỉ muốn đồng bộ nhóm của tư cách đang chạy, hãy mở một chức năng Facebook và bấm 'Đồng bộ nhóm' ở thanh trên cùng.",
                        "Không được phép chạy song song",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
            }

            var workspace = _storage.LoadWorkspace();
            string channel = string.IsNullOrWhiteSpace(workspace.PreferredBrowserChannel) ? "chrome" : workspace.PreferredBrowserChannel;

            SetMenuBusyState(true, syncSingleIdentity
                ? $"Đang đồng bộ nhóm cho {targetIdentity!.DisplayName}..."
                : "Đang đồng bộ tất cả nhóm theo mọi tư cách đăng nhập...");
            _menuCts = new CancellationTokenSource();
            try
            {
                if (syncSingleIdentity)
                {
                    var (groups, resolvedPersonalName) = await _fbService.SyncGroupsForIdentityAsync(
                        targetIdentity!,
                        channel,
                        LogFromTopBar,
                        _menuCts.Token);

                    var latest = _storage.LoadWorkspace();
                    latest.SetGroupsForIdentity(targetIdentity!.Id, groups);
                    latest.IsFacebookLoggedIn = true;

                    if (!string.IsNullOrWhiteSpace(resolvedPersonalName))
                    {
                        latest.FacebookAccountName = resolvedPersonalName;
                        var personalInWs = latest.Identities.FirstOrDefault(x => x.Type == IdentityType.PersonalAccount);
                        if (personalInWs != null)
                        {
                            personalInWs.Name = resolvedPersonalName;
                        }
                    }

                    _storage.SaveWorkspace(latest);
                    _fbAuth.IsLoggedIn = true;
                    if (!string.IsNullOrWhiteSpace(latest.FacebookAccountName))
                        _fbAuth.AccountName = latest.FacebookAccountName;

                    _autoPosterView?.ReloadWorkspaceData();
                    _strollView?.ReloadWorkspaceData();
                    _unfollowView?.ReloadWorkspaceData();
                    _leaveGroupsView?.ReloadWorkspaceData();
                    _visitFriendsView?.ReloadWorkspaceData();
                    RefreshFeatureSummaries();

                    LogFromTopBar($"Đã đồng bộ & lưu {groups.Count} nhóm cho tư cách '{targetIdentity.DisplayName}'.");
                }
                else
                {
                    var sync = await _fbService.SyncGroupsAndIdentitiesAsync(
                        channel,
                        LogFromTopBar,
                        _menuCts.Token,
                        workspace.Identities);

                    var latest = _storage.LoadWorkspace();
                    if (sync.Identities.Count > 0)
                        latest.Identities = sync.Identities;

                    if (sync.GroupsByIdentity.Count > 0)
                    {
                        foreach (var kv in sync.GroupsByIdentity)
                        {
                            latest.SetGroupsForIdentity(kv.Key, kv.Value);
                        }
                    }
                    else if (sync.Groups.Count > 0)
                    {
                        var personalId = latest.Identities.FirstOrDefault(x => x.Type == IdentityType.PersonalAccount)?.Id ?? "acc_personal";
                        latest.SetGroupsForIdentity(personalId, sync.Groups);
                    }

                    latest.IsFacebookLoggedIn = true;
                    latest.FacebookAccountName = sync.Identities.FirstOrDefault(x => x.Type == IdentityType.PersonalAccount)?.Name
                                                 ?? sync.Identities.FirstOrDefault()?.Name
                                                 ?? latest.FacebookAccountName;
                    _storage.SaveWorkspace(latest);

                    _fbAuth.IsLoggedIn = true;
                    _fbAuth.AccountName = latest.FacebookAccountName;

                    _autoPosterView?.ReloadWorkspaceData();
                    _strollView?.ReloadWorkspaceData();
                    _unfollowView?.ReloadWorkspaceData();
                    _leaveGroupsView?.ReloadWorkspaceData();
                    _visitFriendsView?.ReloadWorkspaceData();
                    RefreshFeatureSummaries();

                    string breakdown = string.Join(", ", latest.Identities.Select(id =>
                        $"{id.Name}: {latest.GetGroupsForIdentity(id.Id).Count} nhóm"));
                    LogFromTopBar($"Đã đồng bộ tất cả {latest.Identities.Count} tư cách ({breakdown}).");
                }
            }
            catch (OperationCanceledException)
            {
                LogFromTopBar("Đã hủy đồng bộ nhóm.");
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("chưa đăng nhập", StringComparison.OrdinalIgnoreCase))
                {
                    _fbAuth.IsLoggedIn = false;
                    var latest = _storage.LoadWorkspace();
                    latest.IsFacebookLoggedIn = false;
                    _storage.SaveWorkspace(latest);
                }

                LogFromTopBar($"LỖI đồng bộ: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đồng bộ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetMenuBusyState(false, string.Empty);
            }
        }

        private void BtnCancelMenuOp_Click(object sender, RoutedEventArgs e)
        {
            _menuCts?.Cancel();
            LogFromTopBar("Đang gửi tín hiệu dừng thao tác...");
        }

        private void SetMenuBusyState(bool isBusy, string statusText)
        {
            _isMenuBusy = isBusy;
            Dispatcher.Invoke(() =>
            {
                BtnCancelMenuOp.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
                TxtMenuOpStatus.Text = statusText;
                TxtMenuOpStatus.Visibility = isBusy && !string.IsNullOrWhiteSpace(statusText)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                UpdateRunningIndicators();
            });
        }

        private void LogFromTopBar(string message)
        {
            Dispatcher.Invoke(() =>
            {
                if (_isMenuBusy)
                {
                    TxtMenuOpStatus.Text = message;
                    TxtMenuOpStatus.Visibility = Visibility.Visible;
                }

                if (MainContentHost.Content is AutoPosterView ap)
                    ap.AppendExternalLog(message);
                else if (MainContentHost.Content is StrollView st)
                    st.AppendExternalLog(message);
                else if (MainContentHost.Content is UnfollowView uf)
                    uf.AppendExternalLog(message);
                else if (MainContentHost.Content is LeaveGroupsView lg)
                    lg.AppendExternalLog(message);
                else if (MainContentHost.Content is VisitFriendsView vf)
                    vf.AppendExternalLog(message);
            });
        }

        // ==========================================
        // ĐIỀU HƯỚNG DASHBOARD ↔ CHI TIẾT TÍNH NĂNG
        // ==========================================
        private void ShowFeatureHub()
        {
            RefreshFeatureSummaries();

            MainContentHost.Content = _featureHubView;
            BtnBackToHub.Visibility = Visibility.Collapsed;
            PanelDetailAuthBar.Visibility = Visibility.Collapsed;
            TxtCurrentSection.Text = "Quản lý tính năng";
            Title = $"{AppDisplayName} — Quản lý tính năng";

            SyncAuthUIEverywhere();
            _featureHubView.RefreshView();
        }

        private void RefreshFeatureSummaries()
        {
            var workspace = _storage.LoadWorkspace();
            int totalUniqueGroups = workspace.GetTotalUniqueGroupCount();

            if (_autoPosterView != null)
            {
                var stats = _autoPosterView.GetSummaryStats();
                _autoPosterFeature.SummaryInfo = $"{stats.TemplateCount} mẫu bài đăng  •  {totalUniqueGroups} nhóm  •  {stats.IdentityCount} tư cách đăng";
            }
            else
            {
                var templates = _storage.LoadTemplates();
                _autoPosterFeature.SummaryInfo = $"{templates.Count} mẫu bài đăng  •  {totalUniqueGroups} nhóm  •  {workspace.Identities.Count} tư cách đăng";
            }

            if (_strollView != null)
            {
                var stats = _strollView.GetSummaryStats();
                _strollFeature.SummaryInfo = $"Đã chọn {stats.SelectedGroupCount}/{stats.TotalGroupCount} nhóm  •  3–5 phút hoặc 10 bài/nhóm";
            }
            else
            {
                var strollCfg = _storage.LoadStrollConfig();
                var strollGroups = workspace.GetGroupsForIdentity(
                    !string.IsNullOrWhiteSpace(strollCfg.SelectedIdentityId)
                        ? strollCfg.SelectedIdentityId
                        : workspace.Identities.FirstOrDefault()?.Id);
                var groupIdSet = new HashSet<string>(strollGroups.Select(g => g.GroupId), StringComparer.OrdinalIgnoreCase);
                int selectedCount = strollCfg.GroupSettings.Count(x => x.IsSelected && groupIdSet.Contains(x.GroupId));
                _strollFeature.SummaryInfo =
                    $"Đã chọn {selectedCount}/{strollGroups.Count} nhóm  •  {strollCfg.MinMinutesPerGroup}–{strollCfg.MaxMinutesPerGroup} phút hoặc {strollCfg.MaxPostsPerGroup} bài/nhóm";
            }

            if (_unfollowView != null && _unfollowView.LastUnfollowedCount > 0)
            {
                _unfollowFeature.SummaryInfo = $"Phiên gần nhất đã bỏ theo dõi {_unfollowView.LastUnfollowedCount} tài khoản/trang";
            }
            else
            {
                var ufCfg = _storage.LoadUnfollowConfig();
                string limitText = ufCfg.MaxUnfollowCount > 0 ? $"Tối đa {ufCfg.MaxUnfollowCount}/lượt" : "Unfollow toàn bộ";
                _unfollowFeature.SummaryInfo = $"{limitText}  •  Nghỉ {ufCfg.MinDelaySeconds}–{ufCfg.MaxDelaySeconds}s giữa mỗi lần";
            }

            if (_leaveGroupsView != null)
            {
                var stats = _leaveGroupsView.GetSummaryStats();
                _leaveGroupsFeature.SummaryInfo = _leaveGroupsView.LastLeftCount > 0
                    ? $"Còn {stats.TotalCount} nhóm  •  Phiên gần nhất đã rời {_leaveGroupsView.LastLeftCount} nhóm"
                    : $"Đã chọn rời {stats.SelectedCount}/{stats.TotalCount} nhóm";
            }
            else
            {
                _leaveGroupsFeature.SummaryInfo = $"Hiện có {totalUniqueGroups} nhóm đã đồng bộ theo {workspace.Identities.Count} tư cách";
            }

            if (_visitFriendsView != null)
            {
                var stats = _visitFriendsView.GetSummaryStats();
                _visitFriendsFeature.SummaryInfo = _visitFriendsView.LastVisitedCount > 0
                    ? $"Đã ghé {_visitFriendsView.LastVisitedCount} người  •  {_visitFriendsView.LastTotalLikes} lượt Like"
                    : $"Danh sách hiện có {stats.SelectedCount}/{stats.TotalCount} người được chọn";
            }
            else
            {
                var vfCfg = _storage.LoadVisitFriendsConfig();
                _visitFriendsFeature.SummaryInfo = vfCfg.Targets.Count > 0
                    ? $"Đã lưu {vfCfg.Targets.Count} bạn bè/theo dõi  •  {vfCfg.LikesPerProfile} bài Like/người"
                    : $"Quét tương tác & theo dõi  •  Like {vfCfg.LikesPerProfile} bài mới/người";
            }

            if (_ttsView != null && _ttsView.GeneratedCount > 0)
            {
                _ttsFeature.SummaryInfo = $"Phiên này đã tạo {_ttsView.GeneratedCount} file âm thanh • MP3 / WAV";
            }
            else
            {
                var ttsCfg = _storage.LoadTtsConfig();
                string modeLabel = ttsCfg.Engine == "sapi" ? "Windows Offline (WAV)" : $"Online ({ttsCfg.SelectedVoiceId}, MP3)";
                _ttsFeature.SummaryInfo = $"Chế độ: {modeLabel}  •  Tốc độ {ttsCfg.Speed:0.0}x";
            }

            if (_shopeeLiveView != null && (_shopeeLiveView.SessionTotalCoins > 0 || _shopeeLiveView.SessionClaimCount > 0))
            {
                _shopeeLiveFeature.SummaryInfo = $"Phiên này đã nhận +{_shopeeLiveView.SessionTotalCoins:N0} Xu ({_shopeeLiveView.SessionClaimCount} lần)";
            }
            else
            {
                var slCfg = _storage.LoadShopeeLiveConfig();
                string targetLabel = (slCfg.FarmingTarget ?? "live").ToLowerInvariant() switch
                {
                    "sequence" => "Chuỗi: Drama → Live → Video → Live",
                    "drama" => "Chế độ: Shopee Drama",
                    "video" => "Chế độ: Shopee Video",
                    _ => $"Chế độ: Shopee Live (≥ {slCfg.MinCoinReward} Xu)"
                };
                string schedBadge = slCfg.EnableAutoSchedule
                    ? $"  •  ⏰ {slCfg.AutoScheduleTimes}"
                    : string.Empty;
                _shopeeLiveFeature.SummaryInfo = $"Thiết bị: {slCfg.DeviceAddress}  •  {targetLabel}{schedBadge}";
            }
        }

        private void OnFeatureSelected(FeatureItem feature)
        {
            if (feature.Id == AutoPosterFeatureId)
                OpenAutoPoster();
            else if (feature.Id == GroupStrollFeatureId)
                OpenStroll();
            else if (feature.Id == VisitFriendsFeatureId)
                OpenVisitFriends();
            else if (feature.Id == UnfollowAllFeatureId)
                OpenUnfollow();
            else if (feature.Id == LeaveGroupsFeatureId)
                OpenLeaveGroups();
            else if (feature.Id == TextToSpeechFeatureId)
                OpenTextToSpeech();
            else if (feature.Id == ShopeeLiveCoinFeatureId)
                OpenShopeeLiveCoin();
        }

        private void ActivateFeatureDetailChrome(FeaturePlatform platform, string featureName)
        {
            _activeDetailPlatform = platform;
            BtnBackToHub.Visibility = Visibility.Visible;
            bool isUtility = platform == FeaturePlatform.Utilities;
            PanelDetailAuthBar.Visibility = isUtility ? Visibility.Collapsed : Visibility.Visible;
            string sectionLabel = isUtility ? "Tiện ích" : platform.ToString();
            TxtCurrentSection.Text = $"{sectionLabel}  ›  {featureName}";
            Title = $"{AppDisplayName} — {sectionLabel} / {featureName}";
            SyncAuthUIEverywhere();
        }

        private void OpenAutoPoster()
        {
            if (_autoPosterView == null)
            {
                _autoPosterView = new AutoPosterView();
                _autoPosterView.BusyStateChanged += _ => UpdateRunningIndicators();
                _autoPosterView.SelectedIdentityChanged += _ => UpdateDetailSyncButtonTooltip();
                _autoPosterView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _autoPosterView;
            ActivateFeatureDetailChrome(FeaturePlatform.Facebook, _autoPosterFeature.Name);
        }

        private void OpenStroll()
        {
            if (_strollView == null)
            {
                _strollView = new StrollView();
                _strollView.BusyStateChanged += _ => UpdateRunningIndicators();
                _strollView.SelectedIdentityChanged += _ => UpdateDetailSyncButtonTooltip();
                _strollView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _strollView;
            ActivateFeatureDetailChrome(FeaturePlatform.Facebook, _strollFeature.Name);
        }

        private void OpenUnfollow()
        {
            if (_unfollowView == null)
            {
                _unfollowView = new UnfollowView();
                _unfollowView.BusyStateChanged += _ => UpdateRunningIndicators();
                _unfollowView.SelectedIdentityChanged += _ => UpdateDetailSyncButtonTooltip();
                _unfollowView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _unfollowView;
            ActivateFeatureDetailChrome(FeaturePlatform.Facebook, _unfollowFeature.Name);
        }

        private void OpenLeaveGroups()
        {
            if (_leaveGroupsView == null)
            {
                _leaveGroupsView = new LeaveGroupsView();
                _leaveGroupsView.BusyStateChanged += _ => UpdateRunningIndicators();
                _leaveGroupsView.SelectedIdentityChanged += _ => UpdateDetailSyncButtonTooltip();
                _leaveGroupsView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _leaveGroupsView;
            ActivateFeatureDetailChrome(FeaturePlatform.Facebook, _leaveGroupsFeature.Name);
        }

        private void OpenVisitFriends()
        {
            if (_visitFriendsView == null)
            {
                _visitFriendsView = new VisitFriendsView();
                _visitFriendsView.BusyStateChanged += _ => UpdateRunningIndicators();
                _visitFriendsView.SelectedIdentityChanged += _ => UpdateDetailSyncButtonTooltip();
                _visitFriendsView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _visitFriendsView;
            ActivateFeatureDetailChrome(FeaturePlatform.Facebook, _visitFriendsFeature.Name);
        }

        private void OpenTextToSpeech()
        {
            if (_ttsView == null)
            {
                _ttsView = new TextToSpeechView();
                _ttsView.BusyStateChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _ttsView;
            ActivateFeatureDetailChrome(FeaturePlatform.Utilities, _ttsFeature.Name);
        }

        private ShopeeLiveCoinView EnsureShopeeLiveViewCreated()
        {
            if (_shopeeLiveView == null)
            {
                _shopeeLiveView = new ShopeeLiveCoinView();
                _shopeeLiveView.BusyStateChanged += _ => UpdateRunningIndicators();
                _shopeeLiveView.ProgressChanged += _ => UpdateRunningIndicators();
                _shopeeLiveView.ScheduleConfigChanged += () =>
                {
                    UpdateShopeeScheduleIndicators();
                    RefreshFeatureSummaries();
                };
                _shopeeLiveView.WindowsStartupChanged += enabled =>
                {
                    if (_trayStartupItem != null)
                        _trayStartupItem.Checked = enabled;
                };
            }
            return _shopeeLiveView;
        }

        private void OpenShopeeLiveCoin()
        {
            var view = EnsureShopeeLiveViewCreated();
            MainContentHost.Content = view;
            ActivateFeatureDetailChrome(FeaturePlatform.Utilities, _shopeeLiveFeature.Name);
            UpdateShopeeScheduleIndicators();
        }

        // ==========================================
        // BỘ HẸN LỊCH TỰ ĐỘNG BÀO XU SHOPEE (CHẠY NGẦM CẢ KHI Ở KHAY HỆ THỐNG)
        // ==========================================
        private void InitializeShopeeAutoScheduler()
        {
            _shopeeScheduleTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _shopeeScheduleTimer.Tick += (_, _) => CheckShopeeAutoScheduleTick();
            _shopeeScheduleTimer.Start();
            UpdateShopeeScheduleIndicators();
        }

        private void UpdateShopeeScheduleIndicators()
        {
            try
            {
                var cfg = _storage.LoadShopeeLiveConfig();
                _shopeeLiveView?.RefreshScheduleHintUi(cfg.EnableAutoSchedule, cfg.AutoScheduleTimes);

                if (_trayScheduleItem != null)
                {
                    if (!cfg.EnableAutoSchedule)
                    {
                        _trayScheduleItem.Text = "⏰ Lịch bào xu Shopee: Đang tắt";
                    }
                    else
                    {
                        var slots = ShopeeLiveConfig.ParseScheduleTimes(cfg.AutoScheduleTimes);
                        var next = ShopeeLiveConfig.GetNextScheduledOccurrence(slots, DateTime.Now);
                        _trayScheduleItem.Text = next.HasValue
                            ? $"⏰ Lịch Shopee kế tiếp: {next.Value:HH:mm} ({slots.Count} khung giờ)"
                            : "⏰ Lịch bào xu Shopee: Chưa có khung giờ hợp lệ";
                    }
                }
            }
            catch { }
        }

        private void CheckShopeeAutoScheduleTick()
        {
            try
            {
                var cfg = _storage.LoadShopeeLiveConfig();
                UpdateShopeeScheduleIndicators();

                if (!cfg.EnableAutoSchedule) return;

                var slots = ShopeeLiveConfig.ParseScheduleTimes(cfg.AutoScheduleTimes);
                if (slots.Count == 0) return;

                DateTime now = DateTime.Now;
                foreach (var slot in slots)
                {
                    if (now.Hour == slot.Hours && now.Minute == slot.Minutes)
                    {
                        string triggerKey = $"{now:yyyy-MM-dd} {slot.Hours:D2}:{slot.Minutes:D2}";
                        if (string.Equals(_lastTriggeredScheduleKey, triggerKey, StringComparison.Ordinal))
                            return;

                        _lastTriggeredScheduleKey = triggerKey;
                        string slotLabel = $"{slot.Hours:D2}:{slot.Minutes:D2}";

                        var view = EnsureShopeeLiveViewCreated();
                        if (view.IsBusy)
                        {
                            view.TriggerScheduledRun(slotLabel);
                            return;
                        }

                        try
                        {
                            _trayIcon?.ShowBalloonTip(
                                3500,
                                $"{AppDisplayName} — Lịch bào xu {slotLabel}",
                                $"Tới khung giờ {slotLabel}, đang tự động kết nối {cfg.DeviceAddress} và chạy bào xu Shopee!",
                                WinForms.ToolTipIcon.Info);
                        }
                        catch { }

                        view.TriggerScheduledRun(slotLabel);
                        return;
                    }
                }
            }
            catch { }
        }

        private bool IsAnyTaskRunning()
            => _isMenuBusy
               || (_autoPosterView?.IsBusy == true)
               || (_strollView?.IsBusy == true)
               || (_visitFriendsView?.IsBusy == true)
               || (_unfollowView?.IsBusy == true)
               || (_leaveGroupsView?.IsBusy == true)
               || (_ttsView?.IsBusy == true)
               || (_shopeeLiveView?.IsBusy == true);

        private void UpdateRunningIndicators()
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

            Dispatcher.Invoke(() =>
            {
                bool autoPosterBusy = _autoPosterView?.IsBusy == true;
                bool strollBusy = _strollView?.IsBusy == true;
                bool visitFriendsBusy = _visitFriendsView?.IsBusy == true;
                bool unfollowBusy = _unfollowView?.IsBusy == true;
                bool leaveGroupsBusy = _leaveGroupsView?.IsBusy == true;
                bool ttsBusy = _ttsView?.IsBusy == true;
                bool shopeeLiveBusy = _shopeeLiveView?.IsBusy == true;

                UpdateFeatureCardStatus(_autoPosterFeature, autoPosterBusy, _autoPosterView?.IsPaused == true, _autoPosterView?.CurrentProgress);
                UpdateFeatureCardStatus(_strollFeature, strollBusy, _strollView?.IsPaused == true, _strollView?.CurrentProgress);
                UpdateFeatureCardStatus(_visitFriendsFeature, visitFriendsBusy, _visitFriendsView?.IsPaused == true, _visitFriendsView?.CurrentProgress);
                UpdateFeatureCardStatus(_unfollowFeature, unfollowBusy, _unfollowView?.IsPaused == true, _unfollowView?.CurrentProgress);
                UpdateFeatureCardStatus(_leaveGroupsFeature, leaveGroupsBusy, _leaveGroupsView?.IsPaused == true, _leaveGroupsView?.CurrentProgress);
                UpdateFeatureCardStatus(_ttsFeature, ttsBusy, false, null);
                UpdateFeatureCardStatus(_shopeeLiveFeature, shopeeLiveBusy, _shopeeLiveView?.IsPaused == true, _shopeeLiveView?.CurrentProgress);

                string FormatTaskTag(string name, bool isPaused, TaskProgressSnapshot? snap)
                {
                    string progress = snap != null && snap.Total > 0
                        ? $" {snap.Current}/{snap.Total}"
                        : (snap != null && snap.Current > 0 ? $" ({snap.Current})" : string.Empty);
                    return isPaused ? $"{name}{progress} [Tạm dừng]" : $"{name}{progress}";
                }

                var runningNames = new List<string>();
                if (_isMenuBusy) runningNames.Add("Tài khoản/Đồng bộ");
                if (autoPosterBusy) runningNames.Add(FormatTaskTag("Auto Poster", _autoPosterView?.IsPaused == true, _autoPosterView?.CurrentProgress));
                if (strollBusy) runningNames.Add(FormatTaskTag("Đi dạo", _strollView?.IsPaused == true, _strollView?.CurrentProgress));
                if (visitFriendsBusy) runningNames.Add(FormatTaskTag("Ghé thăm & Like", _visitFriendsView?.IsPaused == true, _visitFriendsView?.CurrentProgress));
                if (unfollowBusy) runningNames.Add(FormatTaskTag("Unfollow", _unfollowView?.IsPaused == true, _unfollowView?.CurrentProgress));
                if (leaveGroupsBusy) runningNames.Add(FormatTaskTag("Rời nhóm", _leaveGroupsView?.IsPaused == true, _leaveGroupsView?.CurrentProgress));
                if (ttsBusy) runningNames.Add("Text to Speech");
                if (shopeeLiveBusy) runningNames.Add(FormatTaskTag("Bào Xu Shopee", _shopeeLiveView?.IsPaused == true, _shopeeLiveView?.CurrentProgress));

                if (runningNames.Count > 0)
                {
                    bool anyPaused = (_autoPosterView?.IsPaused == true)
                                     || (_strollView?.IsPaused == true)
                                     || (_visitFriendsView?.IsPaused == true)
                                     || (_unfollowView?.IsPaused == true)
                                     || (_leaveGroupsView?.IsPaused == true)
                                     || (_shopeeLiveView?.IsPaused == true);

                    var queueSnap = FacebookSessionCoordinator.Shared.GetSnapshot();
                    string queueSuffix = string.Empty;
                    if (queueSnap.IsSharedSessionActive && queueSnap.ActiveIdentity != null)
                    {
                        string runningNow = !string.IsNullOrWhiteSpace(queueSnap.RunningFeatureLabel)
                            ? $" • Chrome: {queueSnap.RunningFeatureLabel}"
                            : string.Empty;
                        string queuedInfo = queueSnap.QueuedCount > 0
                            ? $" (đợi: {queueSnap.QueuedCount})"
                            : string.Empty;
                        queueSuffix = $"  |  {queueSnap.ActiveIdentity.DisplayName}{runningNow}{queuedInfo}";
                    }

                    string summary = string.Join(" & ", runningNames);
                    TxtRunningStatus.Text = $"{(anyPaused ? "⏸" : "●")} {summary}{queueSuffix}";
                    BadgeRunningStatus.Visibility = Visibility.Visible;
                    UpdateTrayStatus(summary);
                }
                else
                {
                    BadgeRunningStatus.Visibility = Visibility.Collapsed;
                    UpdateTrayStatus(null);
                }

                SyncAuthUIEverywhere();
            });
        }

        private static void UpdateFeatureCardStatus(FeatureItem feature, bool isBusy, bool isPaused, TaskProgressSnapshot? snap)
        {
            if (isBusy)
            {
                string progressSuffix = snap != null && snap.Total > 0 ? $" ({snap.Current}/{snap.Total})" : string.Empty;
                feature.StatusText = isPaused ? $"Tạm dừng{progressSuffix}" : $"Đang chạy{progressSuffix}";
                feature.StatusBackground = isPaused ? "#DBEAFE" : "#FEF3C7";
                feature.StatusForeground = isPaused ? "#1D4ED8" : "#B45309";
            }
            else if (feature.IsEnabled)
            {
                feature.StatusText = "Sẵn sàng";
                feature.StatusBackground = "#ECFDF5";
                feature.StatusForeground = "#047857";
            }
            else
            {
                feature.StatusText = "Tạm tắt";
                feature.StatusBackground = "#F3F4F6";
                feature.StatusForeground = "#6B7280";
            }
        }

        private void BtnBackToHub_Click(object sender, RoutedEventArgs e)
        {
            ShowFeatureHub();
        }

        // ==========================================
        // KHAY HỆ THỐNG (SYSTEM TRAY) & ĐÓNG CỬA SỔ CHẠY NGẦM
        // ==========================================
        private void InitializeSystemTray()
        {
            try
            {
                var resInfo = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
                if (resInfo?.Stream != null)
                {
                    using (resInfo.Stream)
                    {
                        _trayIconAsset = new Drawing.Icon(resInfo.Stream);
                    }
                }
            }
            catch { }

            if (_trayIconAsset == null)
            {
                try
                {
                    string? exePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        _trayIconAsset = Drawing.Icon.ExtractAssociatedIcon(exePath);
                    }
                }
                catch { }
            }

            var menu = new WinForms.ContextMenuStrip();

            var openItem = new WinForms.ToolStripMenuItem("Mở Auto Poster");
            openItem.Font = new Drawing.Font(openItem.Font, Drawing.FontStyle.Bold);
            openItem.Click += (_, _) => Dispatcher.Invoke(RestoreFromTray);

            _trayStatusItem = new WinForms.ToolStripMenuItem("Trạng thái: Sẵn sàng")
            {
                Enabled = false
            };

            _trayScheduleItem = new WinForms.ToolStripMenuItem("⏰ Lịch bào xu Shopee: Đang tắt")
            {
                Enabled = false
            };

            _trayStartupItem = new WinForms.ToolStripMenuItem("🚀 Khởi động cùng Windows")
            {
                CheckOnClick = true,
                Checked = WindowsStartupService.IsEnabled()
            };
            _trayStartupItem.Click += (_, _) =>
            {
                bool wantEnable = _trayStartupItem.Checked;
                var (ok, msg) = WindowsStartupService.SetEnabled(wantEnable, startMinimized: true);
                if (!ok)
                {
                    _trayStartupItem.Checked = WindowsStartupService.IsEnabled();
                }
                Dispatcher.Invoke(() => _shopeeLiveView?.SyncStartWithWindowsCheckbox(_trayStartupItem.Checked));
                try
                {
                    _trayIcon?.ShowBalloonTip(2500, AppDisplayName, msg, ok ? WinForms.ToolTipIcon.Info : WinForms.ToolTipIcon.Warning);
                }
                catch { }
            };

            var exitItem = new WinForms.ToolStripMenuItem("Thoát hẳn ứng dụng");
            exitItem.Click += (_, _) => Dispatcher.Invoke(RequestFullExit);

            menu.Items.Add(openItem);
            menu.Items.Add(_trayStatusItem);
            menu.Items.Add(_trayScheduleItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(_trayStartupItem);
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = _trayIconAsset ?? Drawing.SystemIcons.Application,
                Text = $"{AppDisplayName} — Sẵn sàng",
                ContextMenuStrip = menu,
                Visible = true
            };

            _trayIcon.MouseClick += (_, args) =>
            {
                if (args.Button == WinForms.MouseButtons.Left)
                {
                    Dispatcher.Invoke(RestoreFromTray);
                }
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
        }

        private void UpdateTrayStatus(string? runningSummary)
        {
            if (_trayIcon == null) return;

            string fullStatus = string.IsNullOrWhiteSpace(runningSummary)
                ? "Trạng thái: Sẵn sàng"
                : $"Đang chạy: {runningSummary}";

            if (_trayStatusItem != null)
            {
                _trayStatusItem.Text = fullStatus.Length > 70
                    ? fullStatus.Substring(0, 67) + "..."
                    : fullStatus;
            }

            // WinForms NotifyIcon.Text chỉ cho phép tối đa 63 ký tự
            string tooltip = string.IsNullOrWhiteSpace(runningSummary)
                ? $"{AppDisplayName} — Sẵn sàng"
                : $"{AppDisplayName}: {runningSummary}";

            if (tooltip.Length > 63)
                tooltip = tooltip.Substring(0, 60) + "...";

            try
            {
                _trayIcon.Text = tooltip;
            }
            catch { }
        }

        private void HideToTray(bool showBalloon = true)
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = true;
            }

            ShowInTaskbar = false;
            Hide();

            bool busy = IsAnyTaskRunning();
            if (showBalloon && _trayIcon != null && (!_hasShownTrayBalloon || busy))
            {
                _hasShownTrayBalloon = true;
                string tip = busy
                    ? "Các tác vụ vẫn đang chạy ngầm. Nhấp icon ở khay hệ thống để mở lại hoặc chuột phải → Thoát hẳn."
                    : "Auto Poster đã thu gọn vào khay hệ thống. Nhấp icon để mở lại hoặc chuột phải → Thoát hẳn.";
                try
                {
                    _trayIcon.ShowBalloonTip(3000, AppDisplayName, tip, WinForms.ToolTipIcon.Info);
                }
                catch { }
            }
        }

        private void RestoreFromTray()
        {
            ShowInTaskbar = true;
            if (!IsVisible)
            {
                Show();
            }

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
        }

        private void RequestFullExit()
        {
            if (IsAnyTaskRunning())
            {
                RestoreFromTray();
                var confirm = MessageBox.Show(
                    this,
                    "Đang có tác vụ tự động chạy ngầm. Bạn có chắc muốn dừng tất cả và thoát hẳn ứng dụng không?",
                    "Xác nhận thoát Auto Poster",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            StopAllRunningTasks();
            _allowRealExit = true;
            DisposeTrayIcon();
            Close();
        }

        private void StopAllRunningTasks()
        {
            _shopeeScheduleTimer?.Stop();
            _menuCts?.Cancel();
            _autoPosterView?.CancelRunningOperation();
            _strollView?.CancelRunningOperation();
            _visitFriendsView?.CancelRunningOperation();
            _unfollowView?.CancelRunningOperation();
            _leaveGroupsView?.CancelRunningOperation();
            _ttsView?.CancelRunningOperation();
            _shopeeLiveView?.CancelRunningOperation();
        }

        private void DisposeTrayIcon()
        {
            if (_trayIcon != null)
            {
                try
                {
                    _trayIcon.Visible = false;
                    _trayIcon.ContextMenuStrip?.Dispose();
                    _trayIcon.Dispose();
                }
                catch { }
                _trayIcon = null;
            }

            if (_trayIconAsset != null)
            {
                try { _trayIconAsset.Dispose(); } catch { }
                _trayIconAsset = null;
            }
        }

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            // Nhấn nút X: giữ nguyên tất cả tác vụ đang chạy và thu gọn vào khay hệ thống (System Tray)
            if (!_allowRealExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            StopAllRunningTasks();
            DisposeTrayIcon();
        }

        private void MainWindow_Closed(object? sender, EventArgs e)
        {
            DisposeTrayIcon();
        }
    }
}
