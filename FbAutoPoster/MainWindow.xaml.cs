using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using FbAutoPoster.Views;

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
        private const string YouTubeUploadFeatureId = "yt_upload";
        private const string YouTubeStrollFeatureId = "yt_stroll";
        private const string YouTubeVisitFeatureId = "yt_visit";
        private const string YouTubeUnsubFeatureId = "yt_unsub";
        private const string TextToSpeechFeatureId = "util_tts";

        private readonly StorageService _storage = new();
        private readonly FacebookPlaywrightService _fbService = new();
        private readonly YouTubePlaywrightService _ytService = new();
        private readonly FeatureHubView _featureHubView = new();
        private readonly List<FeatureItem> _features = new();

        private readonly FeatureItem _autoPosterFeature;
        private readonly FeatureItem _strollFeature;
        private readonly FeatureItem _unfollowFeature;
        private readonly FeatureItem _leaveGroupsFeature;
        private readonly FeatureItem _visitFriendsFeature;
        private readonly FeatureItem _ytUploadFeature;
        private readonly FeatureItem _ytStrollFeature;
        private readonly FeatureItem _ytVisitFeature;
        private readonly FeatureItem _ytUnsubFeature;
        private readonly FeatureItem _ttsFeature;

        private AutoPosterView? _autoPosterView;
        private StrollView? _strollView;
        private UnfollowView? _unfollowView;
        private LeaveGroupsView? _leaveGroupsView;
        private VisitFriendsView? _visitFriendsView;
        private YouTubeUploadView? _ytUploadView;
        private YouTubeStrollView? _ytStrollView;
        private YouTubeVisitView? _ytVisitView;
        private YouTubeUnsubscribeView? _ytUnsubView;
        private TextToSpeechView? _ttsView;

        private FeaturePlatform _activeDetailPlatform = FeaturePlatform.Facebook;
        private readonly PlatformAuthState _fbAuth = new();
        private readonly PlatformAuthState _ttAuth = new();
        private readonly PlatformAuthState _ytAuth = new();

        private bool _isMenuBusy;
        private CancellationTokenSource? _menuCts;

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
            _ytUploadFeature = new FeatureItem
            {
                Id = YouTubeUploadFeatureId,
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Auto Upload YouTube",
                Subtitle = "Đăng Video & Shorts tự động lên YouTube Studio",
                Description = "Chọn hàng loạt video/Shorts, điền tiêu đề, mô tả, hashtag (#shorts), thumbnail, chế độ hiển thị và tự động xuất bản tuần tự (hỗ trợ Dry Run).",
                IconGlyph = "🎬",
                AccentColor = "#DC2626",
                AccentLightColor = "#FEF2F2",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _ytStrollFeature = new FeatureItem
            {
                Id = YouTubeStrollFeatureId,
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Đi dạo YouTube",
                Subtitle = "Xem thật • Like • Sub • Random Comment",
                Description = "Đi dạo theo từ khóa, link kênh/video, tab Shorts hoặc Trang chủ; xem thật 20–45s rồi Like, Subscribe, Random Comment và Like bình luận đang hiển thị.",
                IconGlyph = "🚶",
                AccentColor = "#059669",
                AccentLightColor = "#ECFDF5",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _ytVisitFeature = new FeatureItem
            {
                Id = YouTubeVisitFeatureId,
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Ghé thăm & Like kênh",
                Subtitle = "Ghé video mới của kênh đã đăng ký / tương tác",
                Description = "Quét danh sách kênh đã đăng ký & thông báo tương tác gần đây, ghé vào các video mới nhất để xem tự nhiên và bấm Like.",
                IconGlyph = "👋",
                AccentColor = "#7C3AED",
                AccentLightColor = "#F5F3FF",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _ytUnsubFeature = new FeatureItem
            {
                Id = YouTubeUnsubFeatureId,
                Platform = FeaturePlatform.YouTube,
                Category = "YouTube",
                Name = "Hủy đăng ký hàng loạt",
                Subtitle = "Lọc & Unsubscribe kênh theo từ khóa + ngoại lệ",
                Description = "Lọc danh sách kênh đã đăng ký theo nhiều từ khóa, bảo vệ bằng danh sách ngoại lệ (Whitelist) và tự động hủy đăng ký tuần tự.",
                IconGlyph = "🚫",
                AccentColor = "#EA580C",
                AccentLightColor = "#FFF7ED",
                StatusText = "Sẵn sàng",
                StatusBackground = "#ECFDF5",
                StatusForeground = "#047857",
                IsAvailable = true,
                IsEnabled = true
            };

            _features.Add(_ytUploadFeature);
            _features.Add(_ytStrollFeature);
            _features.Add(_ytVisitFeature);
            _features.Add(_ytUnsubFeature);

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

            _featureHubView.FeatureSelected += OnFeatureSelected;
            _featureHubView.LoginRequested += platform => HandlePlatformLogin(platform);
            _featureHubView.LogoutRequested += platform => HandlePlatformLogout(platform);
            _featureHubView.SyncRequested += platform => HandlePlatformSync(platform);
            _featureHubView.SetFeatures(_features);

            InitializeLoginStatusFromDisk();
            ShowFeatureHub();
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

            var ytWorkspace = _storage.LoadYouTubeWorkspace();
            bool hasYtProfile = _ytService.HasSavedYouTubeProfile();
            _ytAuth.IsLoggedIn = hasYtProfile && (ytWorkspace.IsYouTubeLoggedIn || ytWorkspace.Channels.Count > 1 || ytWorkspace.GetTotalUniqueSubscriptionCount() > 0);
            _ytAuth.AccountName = !string.IsNullOrWhiteSpace(ytWorkspace.YouTubeAccountName)
                ? ytWorkspace.YouTubeAccountName
                : (ytWorkspace.Channels.FirstOrDefault()?.Name ?? string.Empty);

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
            BtnDetailSyncGroups.Content = _activeDetailPlatform == FeaturePlatform.YouTube ? "Đồng bộ kênh" : "Đồng bộ nhóm";
            BtnDetailLogin.IsEnabled = !anyBusy;
            BtnDetailLogout.IsEnabled = !anyBusy && activeAuth.IsLoggedIn;
            BtnDetailSyncGroups.IsEnabled = !anyBusy;
            UpdateDetailSyncButtonTooltip();
        }

        private PostingIdentity? GetActiveDetailSelectedIdentity()
        {
            if (MainContentHost.Content is AutoPosterView ap) return ap.GetSelectedIdentity();
            if (MainContentHost.Content is StrollView st) return st.GetSelectedIdentity();
            if (MainContentHost.Content is LeaveGroupsView lg) return lg.GetSelectedIdentity();
            if (MainContentHost.Content is UnfollowView uf) return uf.GetSelectedIdentity();
            if (MainContentHost.Content is VisitFriendsView vf) return vf.GetSelectedIdentity();
            return null;
        }

        private YouTubeChannelIdentity? GetActiveDetailSelectedYouTubeChannel()
        {
            if (MainContentHost.Content is YouTubeUploadView u) return u.GetSelectedChannel();
            if (MainContentHost.Content is YouTubeStrollView s) return s.GetSelectedChannel();
            if (MainContentHost.Content is YouTubeVisitView v) return v.GetSelectedChannel();
            if (MainContentHost.Content is YouTubeUnsubscribeView un) return un.GetSelectedChannel();
            return null;
        }

        private void UpdateDetailSyncButtonTooltip()
        {
            if (_activeDetailPlatform == FeaturePlatform.YouTube)
            {
                var ch = GetActiveDetailSelectedYouTubeChannel();
                BtnDetailSyncGroups.ToolTip = ch != null
                    ? $"Đồng bộ kênh đã đăng ký cho: {ch.DisplayName}"
                    : "Đồng bộ danh sách kênh theo kênh YouTube đang chọn";
                return;
            }

            var selected = GetActiveDetailSelectedIdentity();
            BtnDetailSyncGroups.ToolTip = selected != null
                ? $"Đồng bộ nhóm cho tư cách đang chọn: {selected.DisplayName}"
                : "Đồng bộ danh sách nhóm theo tư cách đang chọn";
        }

        private void BtnDetailLogin_Click(object sender, RoutedEventArgs e) => HandlePlatformLogin(_activeDetailPlatform);
        private void BtnDetailLogout_Click(object sender, RoutedEventArgs e) => HandlePlatformLogout(_activeDetailPlatform);
        private void BtnDetailSyncGroups_Click(object sender, RoutedEventArgs e)
        {
            if (_activeDetailPlatform == FeaturePlatform.YouTube)
                HandleYouTubeSync(GetActiveDetailSelectedYouTubeChannel());
            else
                HandlePlatformSync(_activeDetailPlatform, GetActiveDetailSelectedIdentity());
        }

        private async void HandlePlatformLogin(FeaturePlatform platform)
        {
            if (platform == FeaturePlatform.YouTube)
            {
                await HandleYouTubeLoginAsync();
                return;
            }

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

        private async System.Threading.Tasks.Task HandleYouTubeLoginAsync()
        {
            if (IsAnyTaskRunning()) return;
            var ytWs = _storage.LoadYouTubeWorkspace();
            string channel = string.IsNullOrWhiteSpace(ytWs.PreferredBrowserChannel) ? "chrome" : ytWs.PreferredBrowserChannel;

            SetMenuBusyState(true, "Đang mở trình duyệt sạch để đăng nhập YouTube...");
            _menuCts = new CancellationTokenSource();
            try
            {
                bool loggedIn = await _ytService.OpenForManualLoginAsync(channel, LogFromTopBar, _menuCts.Token);
                _ytAuth.IsLoggedIn = loggedIn;

                var latest = _storage.LoadYouTubeWorkspace();
                latest.IsYouTubeLoggedIn = loggedIn;
                _storage.SaveYouTubeWorkspace(latest);

                LogFromTopBar(loggedIn
                    ? "Trạng thái YouTube: Đã đăng nhập (hãy bấm 'Đồng bộ kênh' để nạp danh sách kênh)."
                    : "Chưa phát hiện phiên đăng nhập YouTube mới.");
            }
            catch (OperationCanceledException)
            {
                LogFromTopBar("Đã hủy đăng nhập YouTube.");
            }
            catch (Exception ex)
            {
                LogFromTopBar($"LỖI đăng nhập YouTube: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đăng nhập YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetMenuBusyState(false, string.Empty);
            }
        }

        private void HandlePlatformLogout(FeaturePlatform platform)
        {
            if (platform == FeaturePlatform.YouTube)
            {
                if (IsAnyTaskRunning())
                {
                    MessageBox.Show("Đang có tác vụ chạy, vui lòng dừng tác vụ trước khi đăng xuất.", "Đang bận",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var ytConfirm = MessageBox.Show(
                    "Bạn có chắc muốn đăng xuất YouTube?\nPhiên đăng nhập lưu cục bộ trong thư mục yt_profile sẽ bị xóa (không ảnh hưởng Facebook).",
                    "Xác nhận đăng xuất YouTube",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (ytConfirm != MessageBoxResult.Yes) return;

                try
                {
                    _ytService.LogoutYouTube(LogFromTopBar);
                    _ytAuth.IsLoggedIn = false;
                    _ytAuth.AccountName = string.Empty;

                    var ytWs = _storage.LoadYouTubeWorkspace();
                    ytWs.IsYouTubeLoggedIn = false;
                    ytWs.YouTubeAccountName = string.Empty;
                    _storage.SaveYouTubeWorkspace(ytWs);

                    SyncAuthUIEverywhere();
                    MessageBox.Show("Đã đăng xuất YouTube thành công.", "Đăng xuất YouTube", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    LogFromTopBar($"LỖI đăng xuất YouTube: {ex.Message}");
                    MessageBox.Show(ex.Message, "Lỗi đăng xuất YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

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

        private async void HandleYouTubeSync(YouTubeChannelIdentity? targetChannel = null)
        {
            if (IsAnyTaskRunning()) return;
            var ytWs = _storage.LoadYouTubeWorkspace();
            string browser = string.IsNullOrWhiteSpace(ytWs.PreferredBrowserChannel) ? "chrome" : ytWs.PreferredBrowserChannel;

            bool single = targetChannel != null;
            SetMenuBusyState(true, single
                ? $"Đang đồng bộ kênh đăng ký cho {targetChannel!.DisplayName}..."
                : "Đang đồng bộ tất cả kênh YouTube và danh sách đăng ký...");
            _menuCts = new CancellationTokenSource();
            try
            {
                if (single)
                {
                    var (subs, resolvedName, resolvedHandle) = await _ytService.SyncSubscriptionsForChannelAsync(
                        targetChannel!, browser, LogFromTopBar, _menuCts.Token);

                    var latest = _storage.LoadYouTubeWorkspace();
                    latest.SetSubscriptionsForChannel(targetChannel!.Id, subs);
                    latest.IsYouTubeLoggedIn = true;

                    var chInWs = latest.Channels.FirstOrDefault(x => x.Id == targetChannel.Id);
                    if (chInWs != null && !string.IsNullOrWhiteSpace(resolvedName))
                    {
                        chInWs.Name = resolvedName;
                        if (!string.IsNullOrWhiteSpace(resolvedHandle)) chInWs.Handle = resolvedHandle;
                        if (chInWs.IsPrimary) latest.YouTubeAccountName = resolvedName;
                    }

                    _storage.SaveYouTubeWorkspace(latest);
                    _ytAuth.IsLoggedIn = true;
                    if (!string.IsNullOrWhiteSpace(latest.YouTubeAccountName))
                        _ytAuth.AccountName = latest.YouTubeAccountName;

                    ReloadAllYouTubeViews();
                    RefreshFeatureSummaries();
                    LogFromTopBar($"Đã đồng bộ {subs.Count} kênh đăng ký cho '{targetChannel.DisplayName}'.");
                }
                else
                {
                    var sync = await _ytService.SyncChannelsAndSubscriptionsAsync(browser, LogFromTopBar, _menuCts.Token, ytWs.Channels);
                    var latest = _storage.LoadYouTubeWorkspace();
                    if (sync.Channels.Count > 0) latest.Channels = sync.Channels;
                    foreach (var kv in sync.SubscriptionsByChannel)
                        latest.SetSubscriptionsForChannel(kv.Key, kv.Value);

                    latest.IsYouTubeLoggedIn = true;
                    latest.YouTubeAccountName = latest.Channels.FirstOrDefault()?.Name ?? latest.YouTubeAccountName;
                    _storage.SaveYouTubeWorkspace(latest);

                    _ytAuth.IsLoggedIn = true;
                    _ytAuth.AccountName = latest.YouTubeAccountName;

                    ReloadAllYouTubeViews();
                    RefreshFeatureSummaries();
                    LogFromTopBar($"Đã đồng bộ {latest.Channels.Count} kênh YouTube ({latest.GetTotalUniqueSubscriptionCount()} kênh đang đăng ký).");
                }
            }
            catch (OperationCanceledException)
            {
                LogFromTopBar("Đã hủy đồng bộ YouTube.");
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("chưa đăng nhập", StringComparison.OrdinalIgnoreCase))
                {
                    _ytAuth.IsLoggedIn = false;
                    var latest = _storage.LoadYouTubeWorkspace();
                    latest.IsYouTubeLoggedIn = false;
                    _storage.SaveYouTubeWorkspace(latest);
                }
                LogFromTopBar($"LỖI đồng bộ YouTube: {ex.Message}");
                MessageBox.Show(ex.Message, "Lỗi đồng bộ YouTube", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetMenuBusyState(false, string.Empty);
            }
        }

        private void ReloadAllYouTubeViews()
        {
            _ytUploadView?.ReloadWorkspaceData();
            _ytStrollView?.ReloadWorkspaceData();
            _ytVisitView?.ReloadWorkspaceData();
            _ytUnsubView?.ReloadWorkspaceData();
        }

        private async void HandlePlatformSync(FeaturePlatform platform, PostingIdentity? targetIdentity = null)
        {
            if (platform == FeaturePlatform.YouTube)
            {
                HandleYouTubeSync(null);
                return;
            }

            if (platform != FeaturePlatform.Facebook)
            {
                MessageBox.Show(
                    $"Tính năng đồng bộ cho {platform} đang được phát triển (sắp ra mắt).",
                    "Thông báo",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (IsAnyTaskRunning()) return;

            var workspace = _storage.LoadWorkspace();
            string channel = string.IsNullOrWhiteSpace(workspace.PreferredBrowserChannel) ? "chrome" : workspace.PreferredBrowserChannel;

            bool syncSingleIdentity = targetIdentity != null;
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
                else if (MainContentHost.Content is YouTubeUploadView ytu)
                    ytu.AppendExternalLog(message);
                else if (MainContentHost.Content is YouTubeStrollView yts)
                    yts.AppendExternalLog(message);
                else if (MainContentHost.Content is YouTubeVisitView ytv)
                    ytv.AppendExternalLog(message);
                else if (MainContentHost.Content is YouTubeUnsubscribeView ytun)
                    ytun.AppendExternalLog(message);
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

            var ytWs = _storage.LoadYouTubeWorkspace();
            int ytTotalSubs = ytWs.GetTotalUniqueSubscriptionCount();

            if (_ytUploadView != null)
            {
                var st = _ytUploadView.GetSummaryStats();
                _ytUploadFeature.SummaryInfo = $"{st.SelectedCount}/{st.TotalCount} video sẵn sàng  •  {ytWs.Channels.Count} kênh YouTube";
            }
            else
            {
                var upCfg = _storage.LoadYouTubeUploadConfig();
                _ytUploadFeature.SummaryInfo = $"{upCfg.Videos.Count} video đã chọn  •  {(upCfg.IsShorts ? "Shorts" : "Video")} • {ytWs.Channels.Count} kênh";
            }

            if (_ytStrollView != null && _ytStrollView.LastWatchedCount > 0)
            {
                _ytStrollFeature.SummaryInfo = $"Phiên gần nhất: xem {_ytStrollView.LastWatchedCount} video • {_ytStrollView.LastLikeCount} Like";
            }
            else
            {
                var stCfg = _storage.LoadYouTubeStrollConfig();
                _ytStrollFeature.SummaryInfo = $"Xem {stCfg.MinWatchSeconds}–{stCfg.MaxWatchSeconds}s/video  •  Random Comment {stCfg.CommentEveryMinVideos}–{stCfg.CommentEveryMaxVideos} vid/lần";
            }

            if (_ytVisitView != null)
            {
                var st = _ytVisitView.GetSummaryStats();
                _ytVisitFeature.SummaryInfo = _ytVisitView.LastVisitedCount > 0
                    ? $"Đã ghé {_ytVisitView.LastVisitedCount} kênh  •  {_ytVisitView.LastTotalLikes} lượt Like"
                    : $"Đã chọn {st.SelectedCount}/{st.TotalCount} kênh để ghé thăm & Like";
            }
            else
            {
                var vCfg = _storage.LoadYouTubeVisitConfig();
                _ytVisitFeature.SummaryInfo = vCfg.Targets.Count > 0
                    ? $"Đã lưu {vCfg.Targets.Count} kênh  •  Like {vCfg.LikesPerChannel} video mới/kênh"
                    : $"Quét kênh đăng ký & thông báo  •  Like {vCfg.LikesPerChannel} video/kênh";
            }

            if (_ytUnsubView != null)
            {
                var st = _ytUnsubView.GetSummaryStats();
                _ytUnsubFeature.SummaryInfo = _ytUnsubView.LastUnsubscribedCount > 0
                    ? $"Còn {st.TotalCount} kênh  •  Đã hủy {_ytUnsubView.LastUnsubscribedCount} kênh"
                    : $"Đã chọn hủy {st.SelectedCount}/{st.TotalCount} kênh";
            }
            else
            {
                _ytUnsubFeature.SummaryInfo = $"Hiện có {ytTotalSubs} kênh đã đăng ký theo {ytWs.Channels.Count} kênh YouTube";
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
            else if (feature.Id == YouTubeUploadFeatureId)
                OpenYouTubeUpload();
            else if (feature.Id == YouTubeStrollFeatureId)
                OpenYouTubeStroll();
            else if (feature.Id == YouTubeVisitFeatureId)
                OpenYouTubeVisit();
            else if (feature.Id == YouTubeUnsubFeatureId)
                OpenYouTubeUnsubscribe();
            else if (feature.Id == TextToSpeechFeatureId)
                OpenTextToSpeech();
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

        private void OpenYouTubeUpload()
        {
            if (_ytUploadView == null)
            {
                _ytUploadView = new YouTubeUploadView();
                _ytUploadView.BusyStateChanged += _ => UpdateRunningIndicators();
                _ytUploadView.SelectedChannelChanged += _ => UpdateDetailSyncButtonTooltip();
                _ytUploadView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _ytUploadView;
            ActivateFeatureDetailChrome(FeaturePlatform.YouTube, _ytUploadFeature.Name);
        }

        private void OpenYouTubeStroll()
        {
            if (_ytStrollView == null)
            {
                _ytStrollView = new YouTubeStrollView();
                _ytStrollView.BusyStateChanged += _ => UpdateRunningIndicators();
                _ytStrollView.SelectedChannelChanged += _ => UpdateDetailSyncButtonTooltip();
                _ytStrollView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _ytStrollView;
            ActivateFeatureDetailChrome(FeaturePlatform.YouTube, _ytStrollFeature.Name);
        }

        private void OpenYouTubeVisit()
        {
            if (_ytVisitView == null)
            {
                _ytVisitView = new YouTubeVisitView();
                _ytVisitView.BusyStateChanged += _ => UpdateRunningIndicators();
                _ytVisitView.SelectedChannelChanged += _ => UpdateDetailSyncButtonTooltip();
                _ytVisitView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _ytVisitView;
            ActivateFeatureDetailChrome(FeaturePlatform.YouTube, _ytVisitFeature.Name);
        }

        private void OpenYouTubeUnsubscribe()
        {
            if (_ytUnsubView == null)
            {
                _ytUnsubView = new YouTubeUnsubscribeView();
                _ytUnsubView.BusyStateChanged += _ => UpdateRunningIndicators();
                _ytUnsubView.SelectedChannelChanged += _ => UpdateDetailSyncButtonTooltip();
                _ytUnsubView.ProgressChanged += _ => UpdateRunningIndicators();
            }

            MainContentHost.Content = _ytUnsubView;
            ActivateFeatureDetailChrome(FeaturePlatform.YouTube, _ytUnsubFeature.Name);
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

        private bool IsAnyTaskRunning()
            => _isMenuBusy
               || (_autoPosterView?.IsBusy == true)
               || (_strollView?.IsBusy == true)
               || (_visitFriendsView?.IsBusy == true)
               || (_unfollowView?.IsBusy == true)
               || (_leaveGroupsView?.IsBusy == true)
               || (_ytUploadView?.IsBusy == true)
               || (_ytStrollView?.IsBusy == true)
               || (_ytVisitView?.IsBusy == true)
               || (_ytUnsubView?.IsBusy == true)
               || (_ttsView?.IsBusy == true);

        private void UpdateRunningIndicators()
        {
            Dispatcher.Invoke(() =>
            {
                bool autoPosterBusy = _autoPosterView?.IsBusy == true;
                bool strollBusy = _strollView?.IsBusy == true;
                bool visitFriendsBusy = _visitFriendsView?.IsBusy == true;
                bool unfollowBusy = _unfollowView?.IsBusy == true;
                bool leaveGroupsBusy = _leaveGroupsView?.IsBusy == true;
                bool ytUploadBusy = _ytUploadView?.IsBusy == true;
                bool ytStrollBusy = _ytStrollView?.IsBusy == true;
                bool ytVisitBusy = _ytVisitView?.IsBusy == true;
                bool ytUnsubBusy = _ytUnsubView?.IsBusy == true;
                bool ttsBusy = _ttsView?.IsBusy == true;

                UpdateFeatureCardStatus(_autoPosterFeature, autoPosterBusy, _autoPosterView?.IsPaused == true, _autoPosterView?.CurrentProgress);
                UpdateFeatureCardStatus(_strollFeature, strollBusy, _strollView?.IsPaused == true, _strollView?.CurrentProgress);
                UpdateFeatureCardStatus(_visitFriendsFeature, visitFriendsBusy, _visitFriendsView?.IsPaused == true, _visitFriendsView?.CurrentProgress);
                UpdateFeatureCardStatus(_unfollowFeature, unfollowBusy, _unfollowView?.IsPaused == true, _unfollowView?.CurrentProgress);
                UpdateFeatureCardStatus(_leaveGroupsFeature, leaveGroupsBusy, _leaveGroupsView?.IsPaused == true, _leaveGroupsView?.CurrentProgress);
                UpdateFeatureCardStatus(_ytUploadFeature, ytUploadBusy, _ytUploadView?.IsPaused == true, _ytUploadView?.CurrentProgress);
                UpdateFeatureCardStatus(_ytStrollFeature, ytStrollBusy, _ytStrollView?.IsPaused == true, _ytStrollView?.CurrentProgress);
                UpdateFeatureCardStatus(_ytVisitFeature, ytVisitBusy, _ytVisitView?.IsPaused == true, _ytVisitView?.CurrentProgress);
                UpdateFeatureCardStatus(_ytUnsubFeature, ytUnsubBusy, _ytUnsubView?.IsPaused == true, _ytUnsubView?.CurrentProgress);
                UpdateFeatureCardStatus(_ttsFeature, ttsBusy, false, null);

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
                if (strollBusy) runningNames.Add(FormatTaskTag("Đi dạo FB", _strollView?.IsPaused == true, _strollView?.CurrentProgress));
                if (visitFriendsBusy) runningNames.Add(FormatTaskTag("Ghé thăm FB", _visitFriendsView?.IsPaused == true, _visitFriendsView?.CurrentProgress));
                if (unfollowBusy) runningNames.Add(FormatTaskTag("Unfollow FB", _unfollowView?.IsPaused == true, _unfollowView?.CurrentProgress));
                if (leaveGroupsBusy) runningNames.Add(FormatTaskTag("Rời nhóm FB", _leaveGroupsView?.IsPaused == true, _leaveGroupsView?.CurrentProgress));
                if (ytUploadBusy) runningNames.Add(FormatTaskTag("Upload YT", _ytUploadView?.IsPaused == true, _ytUploadView?.CurrentProgress));
                if (ytStrollBusy) runningNames.Add(FormatTaskTag("Đi dạo YT", _ytStrollView?.IsPaused == true, _ytStrollView?.CurrentProgress));
                if (ytVisitBusy) runningNames.Add(FormatTaskTag("Ghé thăm YT", _ytVisitView?.IsPaused == true, _ytVisitView?.CurrentProgress));
                if (ytUnsubBusy) runningNames.Add(FormatTaskTag("Hủy sub YT", _ytUnsubView?.IsPaused == true, _ytUnsubView?.CurrentProgress));
                if (ttsBusy) runningNames.Add("Text to Speech");

                if (runningNames.Count > 0)
                {
                    bool anyPaused = (_autoPosterView?.IsPaused == true)
                                     || (_strollView?.IsPaused == true)
                                     || (_visitFriendsView?.IsPaused == true)
                                     || (_unfollowView?.IsPaused == true)
                                     || (_leaveGroupsView?.IsPaused == true)
                                     || (_ytUploadView?.IsPaused == true)
                                     || (_ytStrollView?.IsPaused == true)
                                     || (_ytVisitView?.IsPaused == true)
                                     || (_ytUnsubView?.IsPaused == true);
                    TxtRunningStatus.Text = $"{(anyPaused ? "⏸" : "●")} {string.Join(" & ", runningNames)}";
                    BadgeRunningStatus.Visibility = Visibility.Visible;
                }
                else
                {
                    BadgeRunningStatus.Visibility = Visibility.Collapsed;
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

        private void MainWindow_Closing(object? sender, CancelEventArgs e)
        {
            if (IsAnyTaskRunning())
            {
                var confirm = MessageBox.Show(
                    "Đang có tác vụ tự động chạy. Bạn có chắc muốn dừng và đóng ứng dụng không?",
                    "Xác nhận thoát",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (confirm != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }

                _menuCts?.Cancel();
                _autoPosterView?.CancelRunningOperation();
                _strollView?.CancelRunningOperation();
                _visitFriendsView?.CancelRunningOperation();
                _unfollowView?.CancelRunningOperation();
                _leaveGroupsView?.CancelRunningOperation();
                _ytUploadView?.CancelRunningOperation();
                _ytStrollView?.CancelRunningOperation();
                _ytVisitView?.CancelRunningOperation();
                _ytUnsubView?.CancelRunningOperation();
                _ttsView?.CancelRunningOperation();
            }
            else
            {
                _ttsView?.CancelRunningOperation();
            }
        }
    }
}
