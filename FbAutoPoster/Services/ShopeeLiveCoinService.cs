using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    /// <summary>
    /// Service tự động điều khiển thiết bị Android thật qua ADB để tìm phòng Shopee Live có xu thưởng,
    /// theo dõi thời gian chờ và tự động bấm nhận xu (cả Hộp Xu Streamer lẫn Hộp Xem Live hàng ngày).
    /// </summary>
    public sealed class ShopeeLiveCoinService
    {
        private static readonly Regex NumberRegex = new(@"(\d[\d\.,]*)", RegexOptions.Compiled);
        private static readonly Regex TimeMmSsRegex = new(@"(\d{1,2})\s*:\s*(\d{2})", RegexOptions.Compiled);
        private static readonly Regex MinutesRegex = new(@"(\d+)\s*(?:phút|phut|mins?|p\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex SecondsRegex = new(@"(\d+)\s*(?:giây|giay|secs?|s\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly AndroidAdbService _adb;
        private readonly Dictionary<string, DateTime> _recentlyVisitedShops = new(StringComparer.OrdinalIgnoreCase);
        private readonly Random _rng = new();

        public ShopeeLiveCoinService(AndroidAdbService? adb = null)
        {
            _adb = adb ?? new AndroidAdbService();
        }

        private sealed class RoomCoinAnalysis
        {
            public string AnchorName { get; set; } = string.Empty;
            public bool IsInLivePlayer { get; set; }
            public bool IsLiveEnded { get; set; }
            public bool HasExploreButton { get; set; }
            public AndroidUiNode? ExploreNode { get; set; }
            public AndroidUiNode? LikeButtonNode { get; set; }

            // Hộp Xu Streamer (xanh dương)
            public bool HasStreamerCoinBox { get; set; }
            public bool StreamerReadyToClaim { get; set; }
            public bool StreamerExhausted { get; set; }
            public string StreamerTopText { get; set; } = string.Empty;
            public string StreamerCoinText { get; set; } = string.Empty;
            public int StreamerCoinValue { get; set; }
            public int? StreamerWaitSeconds { get; set; }
            public AndroidUiNode? StreamerTapNode { get; set; }

            // Hộp Xem Live hàng ngày (cam, phía trên hộp xanh)
            public bool HasDailyWatchBox { get; set; }
            public bool DailyReadyToClaim { get; set; }
            public string DailyTopText { get; set; } = string.Empty;
            public int DailyCoinValue { get; set; }
            public AndroidUiNode? DailyTapNode { get; set; }
        }

        private sealed class ExploreCoinCard
        {
            public int CoinAmount { get; set; }
            public string BadgeText { get; set; } = string.Empty;
            public string ShopName { get; set; } = string.Empty;
            public int TapX { get; set; }
            public int TapY { get; set; }
        }

        /// <summary>
        /// Mở ứng dụng Shopee (tự khởi chạy nếu chưa chạy) và điều hướng từ Dashboard / bất kỳ màn hình nào
        /// tới đúng tab Live & Video → Live. Nếu không xác định được vị trí sẽ tự Force Stop và mở lại từ đầu.
        /// </summary>
        public async Task<bool> NavigateToShopeeLiveAsync(
            string serial,
            string? adbPath,
            int screenWidth,
            int screenHeight,
            Action<string> log,
            CancellationToken ct)
        {
            await _adb.WakeScreenAsync(serial, adbPath, ct);

            for (int cycle = 0; cycle < 2; cycle++)
            {
                TopActivitySnapshot top;
                if (cycle == 0)
                {
                    top = await _adb.EnsureShopeeRunningAsync(serial, adbPath, log, ct);
                }
                else
                {
                    log("⚠ Không xác định được vị trí hiện tại trong Shopee để vào Livestream — tiến hành Force Stop và mở lại từ đầu!");
                    top = await _adb.ForceRestartShopeeAsync(serial, adbPath, log, ct);
                }

                // Nếu đang ở trình phát Drama (NativePlayerActivity) -> Back ra HomeActivity trước
                if (top.IsInDramaPlayer)
                {
                    log("Đang ở màn hình Shopee Drama — quay lại màn hình chính Live & Video...");
                    await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                    await Task.Delay(1600, ct);
                    top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                }

                if (top.IsInLivePlayer && top.HasVisibleRewardContainer)
                {
                    log("Thiết bị đã đang ở trong màn hình Shopee Live.");
                    return true;
                }

                if (top.IsInLivePlayer && !top.HasVisibleRewardContainer)
                {
                    log("Phát hiện đang ở mục Live nhưng thanh avatar phía trên đang bung mở — vuốt nhẹ để vào toàn màn hình Live...");
                    await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                    await Task.Delay(1800, ct);
                    top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                    if (top.IsInLivePlayer && top.HasVisibleRewardContainer)
                    {
                        log("✓ Đã vào màn hình Shopee Live đầy đủ.");
                        return true;
                    }
                }

                bool tappedBottomLiveTab = false;
                bool tappedTopLiveTab = false;

                for (int attempt = 1; attempt <= 4; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);

                    if (!top.IsShopeeForeground)
                    {
                        top = await _adb.EnsureShopeeRunningAsync(serial, adbPath, log, ct);
                    }

                    if (top.IsInDramaPlayer)
                    {
                        await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                        await Task.Delay(1500, ct);
                        continue;
                    }

                    if (top.IsInLivePlayer && top.HasVisibleRewardContainer)
                    {
                        log("✓ Đã vào màn hình Shopee Live.");
                        return true;
                    }

                    var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (!dump.Success)
                    {
                        if (dump.IsIdleTimeout)
                        {
                            // Khi vừa bấm 'Live & Video' từ Dashboard, Shopee hay mở tab Video/Cho bạn tự phát clip khiến uiautomator timeout -> bấm thẳng tọa độ tab 'Live' ở thanh trên!
                            if (tappedBottomLiveTab && !tappedTopLiveTab)
                            {
                                log("Đang ở mục Live & Video (clip đang tự phát) — bấm thẳng tab 'Live' ở thanh phía trên...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.439), (int)(screenHeight * 0.054), true, ct);
                                tappedTopLiveTab = true;
                                await Task.Delay(2200, ct);
                                await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                                await Task.Delay(1800, ct);
                                continue;
                            }

                            if (!tappedBottomLiveTab && top.TopActivity.Contains("HomeActivity", StringComparison.OrdinalIgnoreCase))
                            {
                                log("Dashboard Shopee đang chạy banner động — bấm trực tiếp tab 'Live & Video' ở thanh dưới...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.583), (int)(screenHeight * 0.949), true, ct);
                                tappedBottomLiveTab = true;
                                await Task.Delay(2400, ct);
                                continue;
                            }

                            // Nếu đã ở HomeActivity và bấm cả 2 rồi thì thử bấm tab Live 1 lần nữa + vuốt thu gọn
                            if (top.TopActivity.Contains("HomeActivity", StringComparison.OrdinalIgnoreCase))
                            {
                                log("Thử chuyển trực tiếp sang tab 'Live' & vuốt thu gọn thanh avatar...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.439), (int)(screenHeight * 0.054), true, ct);
                                await Task.Delay(2000, ct);
                                await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                                await Task.Delay(1800, ct);
                                continue;
                            }
                        }

                        await Task.Delay(1200, ct);
                        continue;
                    }

                    // 1. Kiểm tra đã ở màn hình Live đầy đủ chưa
                    var analysis = AnalyzeLiveScreen(dump.Nodes, screenWidth, screenHeight);
                    if (analysis.IsInLivePlayer)
                    {
                        if (!analysis.HasExploreButton && !analysis.HasStreamerCoinBox && !analysis.HasDailyWatchBox && !analysis.IsLiveEnded)
                        {
                            log("Thanh avatar LIVE phía trên đang bung mở che hộp thưởng — đang vuốt nhẹ để vào phòng Live...");
                            await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                            await Task.Delay(2000, ct);
                            continue;
                        }

                        log($"✓ Đã vào màn hình Shopee Live{(string.IsNullOrWhiteSpace(analysis.AnchorName) ? "" : $" ({analysis.AnchorName})")}.");
                        return true;
                    }

                    // 2. Đóng popup quảng cáo trang chủ / banner khuyến mãi nếu có
                    var closePopup = FindDismissPopupNode(dump.Nodes, screenWidth, screenHeight);
                    if (closePopup != null)
                    {
                        log($"Đóng popup che màn hình ({closePopup.Text} / {closePopup.ResourceId})...");
                        await _adb.TapAsync(serial, adbPath, closePopup.CenterX, closePopup.CenterY, true, ct);
                        await Task.Delay(1200, ct);
                        continue;
                    }

                    // 3. Nếu đã ở màn hình Live & Video nhưng đang ở tab Video / Drama / Cho bạn -> bấm tab 'Live' ở thanh trên cùng
                    var liveTopTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top < screenHeight * 0.16 &&
                        (string.Equals(n.Text, "Live", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n.ContentDesc, "click 1 tab", StringComparison.OrdinalIgnoreCase)));
                    if (liveTopTab != null)
                    {
                        log("Đang chọn tab 'Live' ở thanh phía trên...");
                        await _adb.TapAsync(serial, adbPath, liveTopTab.CenterX, liveTopTab.CenterY, true, ct);
                        tappedTopLiveTab = true;
                        await Task.Delay(2200, ct);
                        await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                        await Task.Delay(1800, ct);
                        continue;
                    }

                    // 4. Từ Dashboard Shopee (Home / Deals / Mall / Thông báo / Tôi) -> bấm mục bottom bar 'Live & Video'
                    var liveBottomTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top > screenHeight * 0.85 &&
                        (string.Equals(n.ContentDesc, "tab_bar_button_video_and_live", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Live & Video", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n.Text, "Live", StringComparison.OrdinalIgnoreCase)));
                    if (liveBottomTab != null)
                    {
                        log($"Đang bấm mục '{(string.IsNullOrWhiteSpace(liveBottomTab.Text) ? "Live & Video" : liveBottomTab.Text)}' từ Dashboard Shopee...");
                        await _adb.TapAsync(serial, adbPath, liveBottomTab.CenterX, liveBottomTab.CenterY, true, ct);
                        tappedBottomLiveTab = true;
                        await Task.Delay(2500, ct);

                        // Kiểm tra nhanh sau khi bấm: nếu chưa vào Live ngay (vì Shopee mở tab Video/Cho bạn mặc định) -> chuyển thẳng sang tab Live!
                        var afterBottom = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                        if (!afterBottom.IsInLivePlayer)
                        {
                            log("Chuyển thẳng sang tab 'Live' ở thanh phía trên...");
                            await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.439), (int)(screenHeight * 0.054), true, ct);
                            tappedTopLiveTab = true;
                            await Task.Delay(2200, ct);
                            await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.72), screenWidth / 2, (int)(screenHeight * 0.34), 260, ct);
                            await Task.Delay(1800, ct);
                        }
                        continue;
                    }

                    // Không thấy thanh điều hướng -> nhấn Back 1 nhịp thử quay về Dashboard trước khi quyết định Force Stop
                    log($"Chưa xác định được màn hình hiện tại (thử {attempt}/4) — gửi nút Quay lại...");
                    await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                    await Task.Delay(1400, ct);
                }

                var checkEnd = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                if (checkEnd.IsInLivePlayer)
                    return true;
            }

            var finalTop = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
            return finalTop.IsInLivePlayer;
        }

        /// <summary>
        /// Mở ứng dụng Shopee (tự khởi chạy nếu chưa chạy) và điều hướng tới tab Live & Video → Drama → trình phát phim Drama.
        /// Nếu không xác định được vị trí sẽ tự Force Stop và mở lại từ đầu.
        /// </summary>
        public async Task<bool> NavigateToShopeeDramaAsync(
            string serial,
            string? adbPath,
            int screenWidth,
            int screenHeight,
            Action<string> log,
            CancellationToken ct)
        {
            await _adb.WakeScreenAsync(serial, adbPath, ct);

            for (int cycle = 0; cycle < 2; cycle++)
            {
                TopActivitySnapshot top = cycle == 0
                    ? await _adb.EnsureShopeeRunningAsync(serial, adbPath, log, ct)
                    : await _adb.ForceRestartShopeeAsync(serial, adbPath, log, ct);

                if (cycle == 1)
                    log("⚠ Không xác định được vị trí hiện tại để vào Drama — đã Force Stop và mở lại Shopee từ đầu.");

                if (top.IsInDramaPlayer)
                {
                    log("Thiết bị đã đang ở trong màn hình phát Shopee Drama.");
                    return true;
                }

                bool tappedBottom = false;
                bool tappedDramaTab = false;

                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                    if (top.IsInDramaPlayer)
                    {
                        log("✓ Đã vào màn hình phát Shopee Drama.");
                        return true;
                    }

                    var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (!dump.Success)
                    {
                        if (dump.IsIdleTimeout)
                        {
                            if (!tappedBottom && !top.IsInLivePlayer && top.TopActivity.Contains("HomeActivity", StringComparison.OrdinalIgnoreCase))
                            {
                                log("Dashboard Shopee đang bận animation — bấm trực tiếp 'Live & Video'...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.583), (int)(screenHeight * 0.949), true, ct);
                                tappedBottom = true;
                                await Task.Delay(2400, ct);
                                continue;
                            }

                            if (!tappedDramaTab)
                            {
                                log("Bấm trực tiếp tab 'Drama' ở thanh phía trên...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.569), (int)(screenHeight * 0.054), true, ct);
                                tappedDramaTab = true;
                                await Task.Delay(2500, ct);
                                continue;
                            }

                            log("Đang ở sảnh Drama (video xem trước đang phát) — chạm vào phim để mở trình phát toàn màn hình...");
                            await _adb.TapAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.64), true, ct);
                            await Task.Delay(2500, ct);
                            continue;
                        }

                        await Task.Delay(1200, ct);
                        continue;
                    }

                    bool onDramaHub = dump.Nodes.Any(n =>
                        n.HasValidBounds &&
                        n.Top < screenHeight * 0.25 &&
                        (n.Text.Contains("Đề xuất cho bạn", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Xem tất cả", StringComparison.OrdinalIgnoreCase)));
                    if (onDramaHub)
                    {
                        int posterX = (int)(screenWidth * (_rng.Next(0, 3) switch { 0 => 0.16, 1 => 0.44, _ => 0.72 }));
                        int posterY = (int)(screenHeight * 0.22);
                        log("Đang chọn một bộ phim trong mục Drama để bắt đầu xem & nhận xu...");
                        await _adb.TapAsync(serial, adbPath, posterX, posterY, true, ct);
                        await Task.Delay(2800, ct);
                        continue;
                    }

                    var closePopup = FindDismissPopupNode(dump.Nodes, screenWidth, screenHeight);
                    if (closePopup != null)
                    {
                        log($"Đóng popup che màn hình ({closePopup.Text} / {closePopup.ResourceId})...");
                        await _adb.TapAsync(serial, adbPath, closePopup.CenterX, closePopup.CenterY, true, ct);
                        await Task.Delay(1200, ct);
                        continue;
                    }

                    var dramaTopTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top < screenHeight * 0.16 &&
                        (string.Equals(n.Text, "Drama", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n.ContentDesc, "click 2 tab", StringComparison.OrdinalIgnoreCase)));
                    if (dramaTopTab != null)
                    {
                        log("Đang chọn tab 'Drama' ở thanh phía trên...");
                        await _adb.TapAsync(serial, adbPath, dramaTopTab.CenterX, dramaTopTab.CenterY, true, ct);
                        tappedDramaTab = true;
                        await Task.Delay(2600, ct);
                        continue;
                    }

                    var liveBottomTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top > screenHeight * 0.85 &&
                        (string.Equals(n.ContentDesc, "tab_bar_button_video_and_live", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Live & Video", StringComparison.OrdinalIgnoreCase)));
                    if (liveBottomTab != null)
                    {
                        log("Đang bấm mục 'Live & Video' từ Dashboard Shopee...");
                        await _adb.TapAsync(serial, adbPath, liveBottomTab.CenterX, liveBottomTab.CenterY, true, ct);
                        tappedBottom = true;
                        await Task.Delay(2400, ct);
                        continue;
                    }

                    log($"Chưa xác định được màn hình hiện tại (thử {attempt}/5) — gửi nút Quay lại...");
                    await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                    await Task.Delay(1400, ct);
                }

                var checkEnd = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                if (checkEnd.IsInDramaPlayer)
                    return true;
            }

            var finalTop = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
            return finalTop.IsInDramaPlayer;
        }

        /// <summary>
        /// Mở ứng dụng Shopee (tự khởi chạy nếu chưa chạy) và điều hướng tới tab Live & Video → tab 'Video'.
        /// Nếu không xác định được vị trí sẽ tự Force Stop và mở lại từ đầu.
        /// </summary>
        public async Task<bool> NavigateToShopeeVideoAsync(
            string serial,
            string? adbPath,
            int screenWidth,
            int screenHeight,
            Action<string> log,
            CancellationToken ct)
        {
            await _adb.WakeScreenAsync(serial, adbPath, ct);

            for (int cycle = 0; cycle < 2; cycle++)
            {
                TopActivitySnapshot top = cycle == 0
                    ? await _adb.EnsureShopeeRunningAsync(serial, adbPath, log, ct)
                    : await _adb.ForceRestartShopeeAsync(serial, adbPath, log, ct);

                if (cycle == 1)
                    log("⚠ Không xác định được vị trí hiện tại để vào Video — đã Force Stop và mở lại Shopee từ đầu.");

                if (top.IsInDramaPlayer)
                {
                    log("Đang thoát trình phát Drama để chuyển sang tab Video...");
                    await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                    await Task.Delay(1600, ct);
                }

                bool tappedBottom = false;
                bool tappedVideoTab = false;

                for (int attempt = 1; attempt <= 5; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (!dump.Success)
                    {
                        if (dump.IsIdleTimeout)
                        {
                            top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                            if (top.IsInLivePlayer || (!tappedVideoTab && tappedBottom))
                            {
                                log("Bấm trực tiếp tab 'Video' ở thanh phía trên...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.335), (int)(screenHeight * 0.054), true, ct);
                                tappedVideoTab = true;
                                await Task.Delay(2500, ct);
                                await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.74), screenWidth / 2, (int)(screenHeight * 0.24), 320, ct);
                                await Task.Delay(1800, ct);
                                return true;
                            }

                            if (!tappedBottom && top.TopActivity.Contains("HomeActivity", StringComparison.OrdinalIgnoreCase))
                            {
                                log("Dashboard Shopee đang bận animation — bấm trực tiếp 'Live & Video'...");
                                await _adb.TapAsync(serial, adbPath, (int)(screenWidth * 0.583), (int)(screenHeight * 0.949), true, ct);
                                tappedBottom = true;
                                await Task.Delay(2400, ct);
                                continue;
                            }

                            if (top.IsShopeeForeground && !top.IsInDramaPlayer && tappedVideoTab)
                            {
                                log("✓ Đã vào luồng phát Shopee Video (video đang chạy).");
                                return true;
                            }
                        }

                        await Task.Delay(1200, ct);
                        continue;
                    }

                    bool isLiveNow = dump.Nodes.Any(n => n.IdEndsWith(":id/tv_anchor_name") && n.HasValidBounds);
                    bool hasVideoCommentBar = dump.Nodes.Any(n => n.Text.Contains("Thêm bình luận", StringComparison.OrdinalIgnoreCase));
                    bool hasVideoPromoBanner = dump.Nodes.Any(n =>
                        n.Text.Contains("ShopeeDrama", StringComparison.OrdinalIgnoreCase) ||
                        n.Text.Contains("XEM NGAY", StringComparison.OrdinalIgnoreCase));

                    if (hasVideoPromoBanner)
                    {
                        log("Đóng banner quảng cáo che màn hình Video...");
                        await _adb.TapAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.81), true, ct);
                        await Task.Delay(1500, ct);
                        continue;
                    }

                    var closePopup = FindDismissPopupNode(dump.Nodes, screenWidth, screenHeight);
                    if (closePopup != null)
                    {
                        log($"Đóng popup che màn hình ({closePopup.Text} / {closePopup.ResourceId})...");
                        await _adb.TapAsync(serial, adbPath, closePopup.CenterX, closePopup.CenterY, true, ct);
                        await Task.Delay(1200, ct);
                        continue;
                    }

                    if (!isLiveNow && hasVideoCommentBar)
                    {
                        log("✓ Đã ở trong màn hình phát Shopee Video.");
                        return true;
                    }

                    var videoTopTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top < screenHeight * 0.16 &&
                        (string.Equals(n.Text, "Video", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n.ContentDesc, "click 0 tab", StringComparison.OrdinalIgnoreCase)));
                    if (videoTopTab != null)
                    {
                        log("Đang chọn tab 'Video' ở thanh phía trên...");
                        await _adb.TapAsync(serial, adbPath, videoTopTab.CenterX, videoTopTab.CenterY, true, ct);
                        tappedVideoTab = true;
                        await Task.Delay(2500, ct);

                        log("Vuốt lên 1 nhịp để vào luồng phát Shopee Video & hiện hộp PHẦN THƯỞNG...");
                        await _adb.SwipeAsync(serial, adbPath, screenWidth / 2, (int)(screenHeight * 0.74), screenWidth / 2, (int)(screenHeight * 0.24), 320, ct);
                        await Task.Delay(2000, ct);
                        return true;
                    }

                    var liveBottomTab = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top > screenHeight * 0.85 &&
                        (string.Equals(n.ContentDesc, "tab_bar_button_video_and_live", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Live & Video", StringComparison.OrdinalIgnoreCase)));
                    if (liveBottomTab != null)
                    {
                        log("Đang bấm mục 'Live & Video' từ Dashboard Shopee...");
                        await _adb.TapAsync(serial, adbPath, liveBottomTab.CenterX, liveBottomTab.CenterY, true, ct);
                        tappedBottom = true;
                        await Task.Delay(2400, ct);
                        continue;
                    }

                    log($"Chưa xác định được màn hình hiện tại (thử {attempt}/5) — gửi nút Quay lại...");
                    await _adb.KeyEventAsync(serial, adbPath, 4, ct);
                    await Task.Delay(1400, ct);
                }
            }

            var finalTop = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
            return finalTop.IsShopeeForeground && !finalTop.IsInLivePlayer && !finalTop.IsInDramaPlayer;
        }

        /// <summary>
        /// Chạy vòng lặp tự động tìm phòng Shopee Live / xem Shopee Drama / lướt Shopee Video.
        /// Hỗ trợ truyền <paramref name="getLiveConfig"/> để áp dụng ngay các thông số thời gian mới khi người dùng chỉnh trong lúc đang chạy.
        /// </summary>
        public async Task<ShopeeLiveStats> RunCoinFarmingAsync(
            ShopeeLiveConfig initialConfig,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            Action<byte[]>? onPreviewPng,
            TaskExecutionController controller,
            CancellationToken ct,
            Func<ShopeeLiveConfig>? getLiveConfig = null)
        {
            Func<ShopeeLiveConfig> readConfig = getLiveConfig ?? (() => initialConfig);
            var config = readConfig();
            var stats = new ShopeeLiveStats
            {
                StartedAt = DateTime.Now,
                CurrentStatus = "Đang kết nối thiết bị..."
            };
            onStatsUpdated(CloneStats(stats));

            string? adbPath = string.IsNullOrWhiteSpace(config.AdbExecutablePath) ? null : config.AdbExecutablePath;
            controller.ReportProgress(0, Math.Max(0, config.TargetTotalCoins), "Đang kết nối thiết bị Android qua ADB...", isIndeterminate: true);

            var (ok, connectMsg, serial) = await _adb.ConnectAsync(config.DeviceAddress, adbPath, ct);
            if (!ok)
                throw new InvalidOperationException($"Không kết nối được thiết bị Android ({config.DeviceAddress}): {connectMsg}");

            log($"✓ {connectMsg}");

            var devInfo = await _adb.GetDeviceDetailsAsync(serial, adbPath, ct);
            if (!devInfo.IsOnline)
                throw new InvalidOperationException($"Thiết bị {serial} không phản hồi (trạng thái: {devInfo.State}).");
            if (!devInfo.IsShopeeInstalled)
                throw new InvalidOperationException($"Thiết bị {serial} chưa cài ứng dụng Shopee Việt Nam (com.shopee.vn).");

            int screenW = devInfo.ScreenWidth > 100 ? devInfo.ScreenWidth : 720;
            int screenH = devInfo.ScreenHeight > 100 ? devInfo.ScreenHeight : 1480;
            log($"Thiết bị: {devInfo.Model} | Android {devInfo.AndroidVersion} | Màn hình: {screenW}×{screenH}");

            // Kiểm tra pin & nhiệt độ ngay trước khi bắt đầu
            if (await CheckAndTriggerDeviceProtectionAsync(config, serial, adbPath, stats, log, onStatsUpdated, ct))
            {
                return stats;
            }

            if (config.KeepScreenAwake)
                await _adb.WakeScreenAsync(serial, adbPath, ct);

            AndroidScreenBrightnessState? savedBrightness = null;
            bool brightnessDimmed = false;
            if (config.DimScreenToMinimum)
            {
                savedBrightness = await _adb.GetScreenBrightnessAsync(serial, adbPath, ct);
                if (await _adb.SetMinimumBrightnessAsync(serial, adbPath, ct))
                {
                    brightnessDimmed = true;
                    string prevInfo = savedBrightness.IsValid
                        ? $" (độ sáng gốc: {savedBrightness.Brightness}/255{(savedBrightness.Mode == 1 ? ", Tự động" : "")})"
                        : string.Empty;
                    log($"🌙 Đã giảm độ sáng màn hình xuống mức tối thiểu (0/255){prevInfo} để hạn chế tăng nhiệt.");
                }
            }

            try
            {
                if (string.Equals(config.FarmingTarget, "sequence", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunSequenceCoinFarmingAsync(
                        readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct);
                }
                if (string.Equals(config.FarmingTarget, "drama", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunDramaCoinFarmingLoopAsync(
                        readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct);
                }
                if (string.Equals(config.FarmingTarget, "video", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunVideoCoinFarmingLoopAsync(
                        readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct);
                }

                return await RunLiveCoinFarmingLoopAsync(
                    readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct);
            }
            finally
            {
                if (brightnessDimmed && savedBrightness != null && savedBrightness.IsValid &&
                    (savedBrightness.Brightness > 0 || savedBrightness.Mode != 0))
                {
                    try
                    {
                        await _adb.RestoreScreenBrightnessAsync(serial, adbPath, savedBrightness);
                        log($"☀ Đã khôi phục độ sáng màn hình ban đầu ({savedBrightness.Brightness}/255{(savedBrightness.Mode == 1 ? ", Tự động" : "")}).");
                    }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Điều phối chuỗi bào xu tuần tự: 1. Drama -> 2. Live -> 3. Video -> 4. Kiểm tra lại Live -> Hết thì tắt Shopee & tắt màn hình nghỉ ngơi.
        /// </summary>
        private async Task<ShopeeLiveStats> RunSequenceCoinFarmingAsync(
            Func<ShopeeLiveConfig> readConfig,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            Action<byte[]>? onPreviewPng,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            bool ShouldStopWholeSequence()
            {
                if (ct.IsCancellationRequested || stats.StoppedByProtection) return true;
                var c = readConfig();
                if (c.TargetTotalCoins > 0 && stats.TotalCoinsClaimed >= c.TargetTotalCoins) return true;
                return false;
            }

            // ====== CHẶNG 1/4: SHOPEE DRAMA ======
            stats.ActiveSequenceStage = 1;
            onStatsUpdated(CloneStats(stats));
            log("════════ [CHẶNG 1/4] BẮT ĐẦU BÀO XU SHOPEE DRAMA ════════");
            try
            {
                await RunDramaCoinFarmingLoopAsync(
                    readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct,
                    stagePrefix: "[1/4 Drama] ",
                    isInSequence: true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"⚠ Chặng 1 (Drama) gặp sự cố: {ex.Message} — chuyển sang chặng 2 (Live)...");
            }

            if (ShouldStopWholeSequence()) return stats;

            // ====== CHẶNG 2/4: SHOPEE LIVE ======
            stats.ActiveSequenceStage = 2;
            onStatsUpdated(CloneStats(stats));
            log("════════ [CHẶNG 2/4] DRAMA ĐÃ XONG → CHUYỂN SANG SHOPEE LIVE ════════");
            try
            {
                await RunLiveCoinFarmingLoopAsync(
                    readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct,
                    stagePrefix: "[2/4 Live] ",
                    getMaxEmptyRooms: c => Math.Max(3, c.SequenceLiveEmptyRoomsToSwitch),
                    isInSequence: true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"⚠ Chặng 2 (Live) gặp sự cố: {ex.Message} — chuyển sang chặng 3 (Video)...");
            }

            if (ShouldStopWholeSequence()) return stats;

            // ====== CHẶNG 3/4: SHOPEE VIDEO ======
            stats.ActiveSequenceStage = 3;
            onStatsUpdated(CloneStats(stats));
            log("════════ [CHẶNG 3/4] LIVE ĐÃ XONG → CHUYỂN SANG SHOPEE VIDEO ════════");
            try
            {
                await RunVideoCoinFarmingLoopAsync(
                    readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct,
                    stagePrefix: "[3/4 Video] ",
                    isInSequence: true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"⚠ Chặng 3 (Video) gặp sự cố: {ex.Message} — chuyển sang chặng 4 (Kiểm tra lại Live)...");
            }

            if (ShouldStopWholeSequence()) return stats;

            // ====== CHẶNG 4/4: QUAY LẠI KIỂM TRA SHOPEE LIVE ======
            stats.ActiveSequenceStage = 4;
            onStatsUpdated(CloneStats(stats));
            _recentlyVisitedShops.Clear();
            log("════════ [CHẶNG 4/4] VIDEO ĐÃ XONG → QUAY LẠI KIỂM TRA SHOPEE LIVE ════════");
            try
            {
                await RunLiveCoinFarmingLoopAsync(
                    readConfig, serial, adbPath, screenW, screenH, stats, log, onStatsUpdated, onPreviewPng, controller, ct,
                    stagePrefix: "[4/4 Check Live] ",
                    getMaxEmptyRooms: c => Math.Max(2, c.SequenceRecheckLiveEmptyRooms),
                    isInSequence: true);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"⚠ Chặng 4 (Kiểm tra lại Live) dừng do: {ex.Message}");
            }

            if (ct.IsCancellationRequested || stats.StoppedByProtection) return stats;

            // ====== HOÀN TẤT TOÀN BỘ CHUỖI -> TẮT APP CHO THIẾT BỊ NGHỈ NGƠI ======
            stats.ActiveSequenceStage = 5;
            stats.FinishedFullSequence = true;
            log($"🏁 HOÀN TẤT TOÀN BỘ CHUỖI (Drama → Live → Video → Check Live)! Tổng phiên đã nhận: +{stats.TotalCoinsClaimed:N0} Xu.");

            if (readConfig().SequenceSleepWhenAllDone)
            {
                stats.CurrentStatus = "😴 Đã bào hết chuỗi — đang tắt Shopee & tắt màn hình nghỉ...";
                onStatsUpdated(CloneStats(stats));
                await _adb.RestDeviceForProtectionAsync(serial, adbPath, log, ct);
                stats.CurrentStatus = "😴 Đã hoàn tất chuỗi & cho thiết bị nghỉ ngơi";
                log("😴 Đã tắt hẳn Shopee và tắt màn hình để thiết bị nghỉ ngơi.");
            }
            else
            {
                stats.CurrentStatus = "🏁 Đã hoàn tất toàn bộ chuỗi bào xu";
            }

            onStatsUpdated(CloneStats(stats));
            return stats;
        }

        private async Task<ShopeeLiveStats> RunLiveCoinFarmingLoopAsync(
            Func<ShopeeLiveConfig> readConfig,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            Action<byte[]>? onPreviewPng,
            TaskExecutionController controller,
            CancellationToken ct,
            string stagePrefix = "",
            Func<ShopeeLiveConfig, int>? getMaxEmptyRooms = null,
            bool isInSequence = false)
        {
            var config = readConfig();
            // Điều hướng vào Shopee Live
            bool inLive = await NavigateToShopeeLiveAsync(serial, adbPath, screenW, screenH, log, ct);
            if (!inLive)
                throw new InvalidOperationException("Không thể tự động điều hướng vào mục Shopee Live. Hãy mở sẵn Shopee trên điện thoại rồi thử lại.");

            await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);

            var sessionStartUtc = DateTime.UtcNow;
            var lastPreviewUtc = DateTime.UtcNow;
            var lastWakeUtc = DateTime.UtcNow;
            var lastHeartUtc = DateTime.UtcNow;
            var lastHealthCheckUtc = DateTime.UtcNow;
            DateTime? lastDailyBoxTapUtc = null;

            string currentRoomKey = string.Empty;
            int claimsInCurrentRoom = 0;
            int consecutiveNoCoinSwitches = 0;
            DateTime roomEnteredUtc = DateTime.UtcNow;
            DateTime currentTierStartUtc = DateTime.UtcNow;
            int currentTierExpectedSeconds = 300;
            int cachedStreamerTapX = (int)(screenW * 0.835);
            int cachedStreamerTapY = (int)(screenH * 0.298);
            int lastKnownStreamerCoinValue = 0;
            int consecutiveIdleTimeouts = 0;
            int consecutiveDumpErrors = 0;
            bool awaitingInitialBoxLoad = true;
            DateTime? lastBlindTapUtc = null;
            int blindTapAttempts = 0;

            while (!ct.IsCancellationRequested)
            {
                config = readConfig();
                var beforePauseUtc = DateTime.UtcNow;
                await controller.WaitIfPausedAsync(ct, log);
                var pausedSpan = DateTime.UtcNow - beforePauseUtc;
                if (pausedSpan.TotalSeconds >= 1)
                {
                    // Bù lại thời gian tạm dừng để không tính nhầm thành hết giờ chờ mốc / hết thời gian phiên
                    sessionStartUtc += pausedSpan;
                    roomEnteredUtc += pausedSpan;
                    currentTierStartUtc += pausedSpan;
                }

                // Kiểm tra giới hạn tổng thời gian phiên
                if (config.MaxSessionMinutes > 0 &&
                    (DateTime.UtcNow - sessionStartUtc).TotalMinutes >= config.MaxSessionMinutes)
                {
                    log($"Đã đạt giới hạn thời gian chạy ({config.MaxSessionMinutes} phút). Kết thúc phiên bào xu.");
                    break;
                }

                // Kiểm tra mục tiêu tổng số Xu
                if (config.TargetTotalCoins > 0 && stats.TotalCoinsClaimed >= config.TargetTotalCoins)
                {
                    log($"🎉 Đã đạt mục tiêu {stats.TotalCoinsClaimed}/{config.TargetTotalCoins} Xu! Kết thúc phiên bào xu.");
                    break;
                }

                // Kiểm tra nhiệt độ & pin định kỳ mỗi 20 giây để bảo vệ thiết bị
                if ((DateTime.UtcNow - lastHealthCheckUtc).TotalSeconds >= 20)
                {
                    lastHealthCheckUtc = DateTime.UtcNow;
                    if (await CheckAndTriggerDeviceProtectionAsync(config, serial, adbPath, stats, log, onStatsUpdated, ct))
                    {
                        break;
                    }
                }

                // Giữ màn hình sáng mỗi 45 giây
                if (config.KeepScreenAwake && (DateTime.UtcNow - lastWakeUtc).TotalSeconds >= 45)
                {
                    await _adb.WakeScreenAsync(serial, adbPath, ct);
                    lastWakeUtc = DateTime.UtcNow;
                }

                // Cập nhật ảnh preview định kỳ mỗi 12 giây
                if (config.AutoRefreshPreview && (DateTime.UtcNow - lastPreviewUtc).TotalSeconds >= 12)
                {
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                // Phân tích màn hình hiện tại
                var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                RoomCoinAnalysis? room = null;

                if (dump.Success)
                {
                    consecutiveIdleTimeouts = 0;
                    consecutiveDumpErrors = 0;

                    // Kiểm tra nếu tài khoản vừa hiện thông báo chạm giới hạn nhận Xu trong ngày
                    string? dailyLimitMsg = FindDailyLimitNotice(dump.Nodes);
                    if (!string.IsNullOrWhiteSpace(dailyLimitMsg))
                    {
                        log($"🛑 Phát hiện thông báo chạm giới hạn nhận Xu trong ngày: \"{dailyLimitMsg}\" → Tự động dừng phiên bào xu!");
                        stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                        onStatsUpdated(CloneStats(stats));
                        var closeLimit = FindDismissPopupNode(dump.Nodes, screenW, screenH);
                        if (closeLimit != null)
                        {
                            await _adb.TapAsync(serial, adbPath, closeLimit.CenterX, closeLimit.CenterY, true, ct);
                        }
                        break;
                    }

                    room = AnalyzeLiveScreen(dump.Nodes, screenW, screenH);

                    if (!room.IsInLivePlayer)
                    {
                        // Có thể có popup che hoặc lỡ văng khỏi tab Live
                        var popupDismiss = FindDismissPopupNode(dump.Nodes, screenW, screenH);
                        if (popupDismiss != null)
                        {
                            log($"Đóng popup xuất hiện trong lúc xem ({popupDismiss.Text})...");
                            await _adb.TapAsync(serial, adbPath, popupDismiss.CenterX, popupDismiss.CenterY, true, ct);
                            await controller.DelayAsync(1200, ct, log);
                            continue;
                        }

                        log("Phát hiện màn hình không còn ở Shopee Live — đang điều hướng quay lại...");
                        bool recovered = await NavigateToShopeeLiveAsync(serial, adbPath, screenW, screenH, log, ct);
                        if (!recovered)
                        {
                            await controller.DelayAsync(3000, ct, log);
                        }
                        continue;
                    }
                }
                else if (dump.IsIdleTimeout)
                {
                    consecutiveIdleTimeouts++;
                    consecutiveDumpErrors = 0;
                    var fastTop = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);

                    if (!fastTop.IsShopeeForeground || !fastTop.IsInLivePlayer)
                    {
                        log("Shopee Live không còn ở màn hình chính — đang mở lại...");
                        await NavigateToShopeeLiveAsync(serial, adbPath, screenW, screenH, log, ct);
                        continue;
                    }

                    if (!fastTop.HasVisibleStreamerCoinBox)
                    {
                        // Nếu đang ở trong Live nhưng cả khung phần thưởng bị ẩn do thanh avatar LIVE bung mở ở trên -> vuốt nhẹ 1 nhịp thu gọn trước
                        if (!fastTop.HasVisibleRewardContainer && awaitingInitialBoxLoad)
                        {
                            log("Thanh avatar LIVE phía trên có thể đang bung mở — vuốt nhẹ để vào toàn màn hình Live...");
                            await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.72), screenW / 2, (int)(screenH * 0.34), 260, ct);
                            awaitingInitialBoxLoad = false;
                            await controller.DelayAsync(2000, ct, log);
                            continue;
                        }

                        if (awaitingInitialBoxLoad && (DateTime.UtcNow - roomEnteredUtc).TotalSeconds < 8)
                        {
                            await controller.DelayAsync(2500, ct, log);
                            continue;
                        }

                        consecutiveNoCoinSwitches++;
                        int maxEmptyFast = getMaxEmptyRooms?.Invoke(config) ?? 0;
                        if (maxEmptyFast > 0 && consecutiveNoCoinSwitches >= maxEmptyFast)
                        {
                            log($"{stagePrefix}Đã kiểm tra liên tiếp {consecutiveNoCoinSwitches} phòng Live không có hộp Xu → kết thúc chặng Live.");
                            break;
                        }

                        log("Kiểm tra nhanh (dumpsys): phòng này không có hộp Xu Streamer → chuyển sang phòng có Xu...");
                        bool switched = await SwitchToNextCoinRoomAsync(
                            config, serial, adbPath, screenW, screenH, null, log, controller, ct);
                        if (switched)
                        {
                            ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                            await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                            lastPreviewUtc = DateTime.UtcNow;
                        }
                        continue;
                    }

                    awaitingInitialBoxLoad = false;

                    // Hộp xu vẫn đang hiển thị (Visible) dù phòng đông chat làm uiautomator không idle được
                    double waitedSec = (DateTime.UtcNow - currentTierStartUtc).TotalSeconds;
                    int remainEst = Math.Max(0, currentTierExpectedSeconds - (int)waitedSec);
                    stats.CurrentStatus = $"Đang chờ mốc {lastKnownStreamerCoinValue} Xu (ước tính còn ~{FormatDuration(remainEst)})";
                    onStatsUpdated(CloneStats(stats));
                    ReportMainProgress(controller, config, stats);

                    if (consecutiveIdleTimeouts == 1 || consecutiveIdleTimeouts % 6 == 0)
                    {
                        log($"Phòng đông chat — theo dõi bằng dumpsys nhanh (đã chờ {FormatDuration((int)waitedSec)} / ~{FormatDuration(currentTierExpectedSeconds)}).");
                    }

                    // Nếu đã chờ vượt thời gian dự kiến + 10s đệm → thử bấm thẳng vào vị trí nút nhận xu đã cache (giới hạn nhịp 25s, tối đa 2 lần)
                    bool canBlindTapNow = waitedSec >= currentTierExpectedSeconds + 10
                                          && blindTapAttempts < 2
                                          && (lastBlindTapUtc == null || (DateTime.UtcNow - lastBlindTapUtc.Value).TotalSeconds >= 25);

                    if (canBlindTapNow)
                    {
                        blindTapAttempts++;
                        lastBlindTapUtc = DateTime.UtcNow;
                        log($"Đã đủ thời gian chờ dự kiến ({FormatDuration((int)waitedSec)}) — bấm thử ô nhận xu lần {blindTapAttempts}/2 ({cachedStreamerTapX}, {cachedStreamerTapY})...");
                        await _adb.TapAsync(serial, adbPath, cachedStreamerTapX, cachedStreamerTapY, true, ct);
                        await controller.DelayAsync(2500, ct, log);
                        await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                        lastPreviewUtc = DateTime.UtcNow;

                        // Kiểm tra lại xem sau khi bấm có đổi trạng thái, báo giới hạn ngày, hụt xu hoặc hết xu không
                        var afterDump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                        if (afterDump.Success)
                        {
                            string? limitMsg = FindDailyLimitNotice(afterDump.Nodes);
                            if (!string.IsNullOrWhiteSpace(limitMsg))
                            {
                                log($"🛑 Tài khoản đã chạm giới hạn nhận Xu hôm nay: \"{limitMsg}\" → Tự động dừng phiên!");
                                stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                                onStatsUpdated(CloneStats(stats));
                                break;
                            }

                            string? missedMsg = FindMissedClaimNotice(afterDump.Nodes);
                            if (!string.IsNullOrWhiteSpace(missedMsg))
                            {
                                log($"⚠ Hụt xu lúc bấm nhận ({missedMsg}) → chuyển phòng mới...");
                                MarkShopVisited(currentRoomKey);
                                await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, null, log, controller, ct);
                                ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                                continue;
                            }

                            var afterRoom = AnalyzeLiveScreen(afterDump.Nodes, screenW, screenH);
                            bool claimedOk = false;
                            if (afterRoom.HasStreamerCoinBox && afterRoom.StreamerCoinValue != lastKnownStreamerCoinValue && lastKnownStreamerCoinValue > 0)
                            {
                                RegisterStreamerClaim(stats, lastKnownStreamerCoinValue, ref claimsInCurrentRoom, ref currentTierStartUtc, afterRoom, log, onStatsUpdated);
                                lastKnownStreamerCoinValue = afterRoom.StreamerCoinValue;
                                currentTierExpectedSeconds = afterRoom.StreamerWaitSeconds ?? 300;
                                lastBlindTapUtc = null;
                                blindTapAttempts = 0;
                                claimedOk = true;
                            }
                            else if (!afterRoom.HasStreamerCoinBox && lastKnownStreamerCoinValue > 0)
                            {
                                RegisterStreamerClaim(stats, lastKnownStreamerCoinValue, ref claimsInCurrentRoom, ref currentTierStartUtc, afterRoom, log, onStatsUpdated);
                                lastBlindTapUtc = null;
                                blindTapAttempts = 0;
                                claimedOk = true;

                                bool reachedLim = config.MaxClaimsPerRoom > 0 && claimsInCurrentRoom >= config.MaxClaimsPerRoom;
                                if (!reachedLim && config.WaitNextBoxSeconds > 0 && !afterRoom.IsLiveEnded)
                                {
                                    var (reRoom, reFast, hitLim) = await WaitForNextCoinBoxAfterClaimAsync(
                                        config, serial, adbPath, screenW, screenH, currentRoomKey, stats, log, onStatsUpdated, controller, ct);
                                    if (hitLim) break;
                                    if (reRoom != null && reRoom.HasStreamerCoinBox && !reRoom.StreamerExhausted)
                                    {
                                        lastKnownStreamerCoinValue = reRoom.StreamerCoinValue;
                                        currentTierExpectedSeconds = reRoom.StreamerWaitSeconds ?? 300;
                                        currentTierStartUtc = DateTime.UtcNow;
                                        continue;
                                    }
                                    if (reFast)
                                    {
                                        currentTierStartUtc = DateTime.UtcNow;
                                        continue;
                                    }
                                }
                            }

                            if (claimedOk && config.MaxClaimsPerRoom > 0 && claimsInCurrentRoom >= config.MaxClaimsPerRoom)
                            {
                                log($"✓ Đã nhận đủ {claimsInCurrentRoom}/{config.MaxClaimsPerRoom} lần tại phòng này → chuyển phòng mới...");
                                MarkShopVisited(currentRoomKey);
                                await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, afterRoom.ExploreNode, log, controller, ct);
                                ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                                continue;
                            }
                        }
                    }

                    int blindMaxWaitSec = config.MaxWaitMinutesPerClaim > 0
                        ? Math.Max(config.MaxWaitMinutesPerClaim * 60 + 45, currentTierExpectedSeconds + 70)
                        : 0;
                    if (blindMaxWaitSec > 0 && waitedSec >= blindMaxWaitSec)
                    {
                        log($"Đã chờ quá {FormatDuration(blindMaxWaitSec)} ở phòng đông chat này mà chưa xác nhận được xu → chuyển phòng mới...");
                        MarkShopVisited(currentRoomKey);
                        await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, null, log, controller, ct);
                        ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                    }

                    await controller.DelayAsync(5000, ct, log);
                    continue;
                }
                else
                {
                    consecutiveDumpErrors++;
                    log($"Cảnh báo đọc UI ({consecutiveDumpErrors}): {dump.ErrorMessage}");

                    bool looksDisconnected = dump.ErrorMessage.Contains("not found", StringComparison.OrdinalIgnoreCase)
                                             || dump.ErrorMessage.Contains("offline", StringComparison.OrdinalIgnoreCase)
                                             || dump.ErrorMessage.Contains("closed", StringComparison.OrdinalIgnoreCase)
                                             || consecutiveDumpErrors >= 3;
                    if (looksDisconnected)
                    {
                        log($"Đang tự động kết nối lại ADB tới {config.DeviceAddress}...");
                        var (reOk, reMsg, newSerial) = await _adb.ConnectAsync(config.DeviceAddress, adbPath, ct);
                        log(reOk ? $"✓ Đã kết nối lại ADB: {reMsg}" : $"⚠ Kết nối lại chưa thành công: {reMsg}");
                        if (reOk)
                        {
                            serial = newSerial;
                            consecutiveDumpErrors = 0;
                        }
                    }

                    await controller.DelayAsync(3500, ct, log);
                    continue;
                }

                // ====== ĐÃ CÓ DỮ LIỆU UI ĐẦY ĐỦ CỦA PHÒNG HIỆN TẠI ======
                string anchorName = string.IsNullOrWhiteSpace(room.AnchorName) ? "(Phòng Live)" : room.AnchorName;
                if (!string.Equals(currentRoomKey, anchorName, StringComparison.OrdinalIgnoreCase))
                {
                    currentRoomKey = anchorName;
                    claimsInCurrentRoom = 0;
                    roomEnteredUtc = DateTime.UtcNow;
                    currentTierStartUtc = DateTime.UtcNow;
                    currentTierExpectedSeconds = room.StreamerWaitSeconds ?? 300;
                    lastKnownStreamerCoinValue = room.StreamerCoinValue;
                    stats.RoomsVisited++;
                    stats.CurrentRoomName = anchorName;
                    log($"▶ Vào phòng: {anchorName}" +
                        (room.HasStreamerCoinBox
                            ? $" | Hộp Xu: {room.StreamerCoinText} ({room.StreamerTopText})"
                            : " | Không có hộp Xu Streamer"));
                }

                // 1. Kiểm tra nếu Live đã kết thúc
                if (room.IsLiveEnded)
                {
                    log($"Phòng '{anchorName}' đã kết thúc phát trực tiếp → chuyển phòng mới...");
                    MarkShopVisited(anchorName);
                    await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, room.ExploreNode, log, controller, ct);
                    ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                    continue;
                }

                // 1.5 Nếu thanh avatar LIVE phía trên đang bung mở che mất nút Khám phá & toàn bộ khung thưởng -> vuốt nhẹ thu gọn lại!
                if (!room.HasExploreButton && !room.HasStreamerCoinBox && !room.HasDailyWatchBox && !room.IsLiveEnded)
                {
                    log("Thanh avatar LIVE phía trên đang bung mở che nút Khám phá & hộp xu — vuốt nhẹ để vào luồng Live...");
                    await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.72), screenW / 2, (int)(screenH * 0.34), 260, ct);
                    await controller.DelayAsync(2000, ct, log);
                    continue;
                }

                // 2. Nhận hộp thưởng xem Live hàng ngày (hộp cam) CHỈ khi hộp xanh chưa sẵn sàng (ưu tiên hộp Xu Streamer nhiều xu & dễ bị hết trước!)
                bool canTapDailyNow = config.ClaimDailyWatchBox
                                      && !room.StreamerReadyToClaim
                                      && room.HasDailyWatchBox
                                      && room.DailyReadyToClaim
                                      && room.DailyTapNode != null
                                      && (lastDailyBoxTapUtc == null || (DateTime.UtcNow - lastDailyBoxTapUtc.Value).TotalSeconds >= 45);
                if (canTapDailyNow)
                {
                    lastDailyBoxTapUtc = DateTime.UtcNow;
                    log($"🎁 Hộp thưởng xem Live (cam) sẵn sàng ({room.DailyCoinValue} Xu) — đang bấm nhận...");
                    await _adb.TapAsync(serial, adbPath, room.DailyTapNode!.CenterX, room.DailyTapNode.CenterY, true, ct);
                    stats.DailyBoxClaimsCount++;
                    if (room.DailyCoinValue > 0)
                        stats.TotalCoinsClaimed += room.DailyCoinValue;
                    onStatsUpdated(CloneStats(stats));
                    await controller.DelayAsync(2000, ct, log);
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                    continue;
                }

                // 2.5 Nếu vừa vào phòng mới < 8 giây mà hộp xu chưa kịp hiện lên màn hình → đợi thêm 2.5s kiểm tra lại 1 nhịp trước khi bỏ qua
                if (!room.HasStreamerCoinBox && awaitingInitialBoxLoad && (DateTime.UtcNow - roomEnteredUtc).TotalSeconds < 8)
                {
                    stats.CurrentStatus = "Đang chờ tải hộp xu của phòng mới...";
                    onStatsUpdated(CloneStats(stats));
                    await controller.DelayAsync(2500, ct, log);
                    continue;
                }
                awaitingInitialBoxLoad = false;

                // 3. Nếu phòng không có hộp Xu Streamer, đã hết xu, thấp hơn Xu tối thiểu, hoặc mốc yêu cầu chờ quá giới hạn phút
                bool belowMinCoin = config.MinCoinReward > 0 && room.StreamerCoinValue > 0 && room.StreamerCoinValue < config.MinCoinReward && !room.StreamerReadyToClaim;
                bool waitTooLong = config.MaxWaitMinutesPerClaim > 0 && !room.StreamerReadyToClaim && room.StreamerWaitSeconds.HasValue && room.StreamerWaitSeconds.Value > config.MaxWaitMinutesPerClaim * 60;
                if (!room.HasStreamerCoinBox || room.StreamerExhausted || belowMinCoin || waitTooLong)
                {
                    string reason = !room.HasStreamerCoinBox
                        ? "không có hộp Xu Streamer"
                        : (room.StreamerExhausted
                            ? "đã hết Xu"
                            : (waitTooLong
                                ? $"mốc yêu cầu chờ {room.StreamerWaitSeconds!.Value / 60} phút > giới hạn {config.MaxWaitMinutesPerClaim} phút"
                                : $"mức thưởng {room.StreamerCoinValue} Xu < tối thiểu {config.MinCoinReward} Xu"));
                    log($"Bỏ qua phòng '{anchorName}' ({reason}) → tìm phòng có Xu...");
                    MarkShopVisited(anchorName);
                    consecutiveNoCoinSwitches++;

                    int maxEmptyLimit = getMaxEmptyRooms?.Invoke(config) ?? 0;
                    if (maxEmptyLimit > 0 && consecutiveNoCoinSwitches >= maxEmptyLimit)
                    {
                        log($"{stagePrefix}Đã quét liên tiếp {consecutiveNoCoinSwitches}/{maxEmptyLimit} phòng Live không có xu đạt chuẩn → coi như hết Live, chuyển chặng kế tiếp!");
                        break;
                    }

                    await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, room.ExploreNode, log, controller, ct);
                    ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);

                    if (consecutiveNoCoinSwitches % 6 == 0)
                    {
                        log($"Đã chuyển {consecutiveNoCoinSwitches} phòng liên tiếp chưa gặp xu đạt chuẩn — nghỉ 4 giây trước khi quét tiếp...");
                        await controller.DelayAsync(4000, ct, log);
                    }

                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                    continue;
                }

                consecutiveNoCoinSwitches = 0;

                // Cập nhật tọa độ cache & mức xu
                if (room.StreamerTapNode != null && room.StreamerTapNode.HasValidBounds)
                {
                    cachedStreamerTapX = room.StreamerTapNode.CenterX;
                    cachedStreamerTapY = room.StreamerTapNode.CenterY;
                }
                if (room.StreamerWaitSeconds.HasValue && room.StreamerWaitSeconds.Value > 0)
                {
                    currentTierExpectedSeconds = room.StreamerWaitSeconds.Value;
                }
                if (room.StreamerCoinValue > 0)
                {
                    lastKnownStreamerCoinValue = room.StreamerCoinValue;
                }

                stats.CurrentRoomName = anchorName;
                stats.CurrentCoinOffer = string.IsNullOrWhiteSpace(room.StreamerCoinText) ? $"{room.StreamerCoinValue} Xu" : room.StreamerCoinText;

                // 4. NẾU HỘP XU STREAMER ĐÃ SẴN SÀNG ("Nhấn để nhận" / "Nhận" / "Lưu") → BẤM NHẬN NGAY!
                if (room.StreamerReadyToClaim && room.StreamerTapNode != null)
                {
                    int claimAmount = room.StreamerCoinValue > 0 ? room.StreamerCoinValue : lastKnownStreamerCoinValue;
                    log($"💰 Phát hiện '{room.StreamerTopText}' ({room.StreamerCoinText}) tại '{anchorName}' — ĐANG BẤM NHẬN XU!");
                    stats.CurrentStatus = $"Đang nhận {claimAmount} Xu...";
                    onStatsUpdated(CloneStats(stats));

                    await _adb.TapAsync(serial, adbPath, room.StreamerTapNode.CenterX, room.StreamerTapNode.CenterY, true, ct);

                    // Nhịp 1 (~1.0s): bắt sớm Toast / popup ngắn báo "Hết xu" hoặc "Đạt giới hạn ngày" trước khi tự biến mất
                    await controller.DelayAsync(1000, ct, log);
                    bool claimConfirmed = true;
                    bool hitDailyLimit = false;
                    string? missedReason = null;
                    RoomCoinAnalysis? afterRoom = null;

                    var earlyDump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (earlyDump.Success)
                    {
                        string? limitMsg = FindDailyLimitNotice(earlyDump.Nodes);
                        if (!string.IsNullOrWhiteSpace(limitMsg))
                        {
                            hitDailyLimit = true;
                            claimConfirmed = false;
                            log($"🛑 Tài khoản đã chạm giới hạn nhận Xu hôm nay: \"{limitMsg}\" → Tự động dừng phiên!");
                            stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                            onStatsUpdated(CloneStats(stats));
                            var closeLimit = FindDismissPopupNode(earlyDump.Nodes, screenW, screenH);
                            if (closeLimit != null)
                                await _adb.TapAsync(serial, adbPath, closeLimit.CenterX, closeLimit.CenterY, true, ct);
                        }
                        else
                        {
                            missedReason = FindMissedClaimNotice(earlyDump.Nodes);
                            if (!string.IsNullOrWhiteSpace(missedReason))
                            {
                                claimConfirmed = false;
                            }
                        }
                    }

                    if (hitDailyLimit)
                    {
                        break;
                    }

                    // Nhịp 2 (~1.6s sau): xác nhận trạng thái cuối của hộp xu & cập nhật ảnh preview
                    await controller.DelayAsync(1600, ct, log);
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;

                    var verifyDump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (verifyDump.Success)
                    {
                        string? limitMsg2 = FindDailyLimitNotice(verifyDump.Nodes);
                        if (!string.IsNullOrWhiteSpace(limitMsg2))
                        {
                            log($"🛑 Tài khoản đã chạm giới hạn nhận Xu hôm nay: \"{limitMsg2}\" → Tự động dừng phiên!");
                            stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                            onStatsUpdated(CloneStats(stats));
                            var closeLimit = FindDismissPopupNode(verifyDump.Nodes, screenW, screenH);
                            if (closeLimit != null)
                                await _adb.TapAsync(serial, adbPath, closeLimit.CenterX, closeLimit.CenterY, true, ct);
                            break;
                        }

                        if (string.IsNullOrWhiteSpace(missedReason))
                        {
                            missedReason = FindMissedClaimNotice(verifyDump.Nodes);
                            if (!string.IsNullOrWhiteSpace(missedReason))
                                claimConfirmed = false;
                        }

                        // Đóng popup chúc mừng / thông báo nếu có
                        var dismiss = FindDismissPopupNode(verifyDump.Nodes, screenW, screenH);
                        if (dismiss != null)
                        {
                            await _adb.TapAsync(serial, adbPath, dismiss.CenterX, dismiss.CenterY, true, ct);
                            await controller.DelayAsync(1000, ct, log);
                            verifyDump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                        }

                        if (verifyDump.Success)
                        {
                            afterRoom = AnalyzeLiveScreen(verifyDump.Nodes, screenW, screenH);

                            // Nếu vẫn y hệt 'Nhấn để nhận' với cùng mức xu → thử bấm lại thêm 1 lần nữa
                            if (claimConfirmed && afterRoom.HasStreamerCoinBox && afterRoom.StreamerReadyToClaim && afterRoom.StreamerCoinValue == claimAmount)
                            {
                                log("Nút nhận vẫn chưa đổi trạng thái — thử bấm lại lần 2...");
                                await _adb.TapAsync(serial, adbPath, afterRoom.StreamerTapNode!.CenterX, afterRoom.StreamerTapNode.CenterY, false, ct);
                                await controller.DelayAsync(1800, ct, log);

                                var retryDump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                                if (retryDump.Success)
                                {
                                    string? retryLimit = FindDailyLimitNotice(retryDump.Nodes);
                                    if (!string.IsNullOrWhiteSpace(retryLimit))
                                    {
                                        log($"🛑 Tài khoản đã chạm giới hạn nhận Xu hôm nay: \"{retryLimit}\" → Tự động dừng phiên!");
                                        stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                                        onStatsUpdated(CloneStats(stats));
                                        break;
                                    }

                                    string? retryMissed = FindMissedClaimNotice(retryDump.Nodes);
                                    if (!string.IsNullOrWhiteSpace(retryMissed))
                                    {
                                        missedReason = retryMissed;
                                        claimConfirmed = false;
                                    }
                                    else
                                    {
                                        afterRoom = AnalyzeLiveScreen(retryDump.Nodes, screenW, screenH);
                                        if (afterRoom.HasStreamerCoinBox && afterRoom.StreamerReadyToClaim && afterRoom.StreamerCoinValue == claimAmount)
                                        {
                                            missedReason = "Nút nhận vẫn không phản hồi sau 2 lần bấm";
                                            claimConfirmed = false;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    if (claimConfirmed)
                    {
                        RegisterStreamerClaim(stats, claimAmount, ref claimsInCurrentRoom, ref currentTierStartUtc, afterRoom, log, onStatsUpdated);
                        if (afterRoom != null && afterRoom.HasStreamerCoinBox)
                        {
                            lastKnownStreamerCoinValue = afterRoom.StreamerCoinValue;
                            currentTierExpectedSeconds = afterRoom.StreamerWaitSeconds ?? 300;
                        }
                    }
                    else
                    {
                        log($"⚠ Không nhận được Xu tại '{anchorName}' ({missedReason ?? "phòng vừa hết xu ngay lúc bấm"}). Không cộng vào tổng Xu → chuyển phòng mới!");
                        stats.CurrentStatus = "Hụt xu / phòng vừa hết xu";
                        onStatsUpdated(CloneStats(stats));
                        MarkShopVisited(anchorName);
                        await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, afterRoom?.ExploreNode ?? room.ExploreNode, log, controller, ct);
                        ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                        await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                        lastPreviewUtc = DateTime.UtcNow;
                        continue;
                    }

                    lastBlindTapUtc = null;
                    blindTapAttempts = 0;

                    ReportMainProgress(controller, config, stats);

                    // Kiểm tra xem đã đủ số lần nhận tối đa trong phòng này hay hết xu chưa
                    bool reachedRoomLimit = config.MaxClaimsPerRoom > 0 && claimsInCurrentRoom >= config.MaxClaimsPerRoom;
                    bool boxTemporarilyHidden = !reachedRoomLimit
                                                && afterRoom != null
                                                && !afterRoom.HasStreamerCoinBox
                                                && !afterRoom.IsLiveEnded
                                                && !afterRoom.StreamerExhausted;

                    if (boxTemporarilyHidden && config.WaitNextBoxSeconds > 0)
                    {
                        var (reappearedRoom, reappearedFast, hitLimitWhileWaiting) = await WaitForNextCoinBoxAfterClaimAsync(
                            config, serial, adbPath, screenW, screenH, anchorName, stats, log, onStatsUpdated, controller, ct);

                        if (hitLimitWhileWaiting)
                        {
                            break;
                        }

                        if (reappearedRoom != null)
                        {
                            afterRoom = reappearedRoom;
                            if (afterRoom.HasStreamerCoinBox)
                            {
                                lastKnownStreamerCoinValue = afterRoom.StreamerCoinValue;
                                currentTierExpectedSeconds = afterRoom.StreamerWaitSeconds ?? 300;
                                currentTierStartUtc = DateTime.UtcNow;
                                if (afterRoom.StreamerTapNode != null && afterRoom.StreamerTapNode.HasValidBounds)
                                {
                                    cachedStreamerTapX = afterRoom.StreamerTapNode.CenterX;
                                    cachedStreamerTapY = afterRoom.StreamerTapNode.CenterY;
                                }
                            }
                        }
                        else if (reappearedFast)
                        {
                            // Phát hiện hộp xu mới đã hiện lại qua dumpsys nhanh dù phòng đông chat
                            currentTierStartUtc = DateTime.UtcNow;
                            currentTierExpectedSeconds = 300;
                            continue;
                        }
                    }

                    bool noMoreInRoom = afterRoom != null && (!afterRoom.HasStreamerCoinBox || afterRoom.StreamerExhausted || afterRoom.IsLiveEnded);

                    if (reachedRoomLimit || noMoreInRoom)
                    {
                        string moveReason = afterRoom?.IsLiveEnded == true
                            ? "phiên live đã kết thúc"
                            : (noMoreInRoom
                                ? $"phòng đã hết mốc xu (đã chờ hồi {config.WaitNextBoxSeconds}s)"
                                : $"đã nhận đủ {claimsInCurrentRoom}/{config.MaxClaimsPerRoom} lần tại phòng này");
                        log($"✓ Hoàn tất phòng '{anchorName}' ({moveReason}) → tìm phòng mới có Xu...");
                        MarkShopVisited(anchorName);
                        await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, afterRoom?.ExploreNode ?? room.ExploreNode, log, controller, ct);
                        ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                        await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                        lastPreviewUtc = DateTime.UtcNow;
                    }
                    else if (afterRoom != null && afterRoom.HasStreamerCoinBox)
                    {
                        log($"↪ Tiếp tục ở lại phòng '{anchorName}' chờ mốc kế tiếp: {afterRoom.StreamerCoinText} ({afterRoom.StreamerTopText}).");
                    }

                    continue;
                }

                // 5. ĐANG CHỜ ĐẾM NGƯỢC TRONG PHÒNG
                double elapsedTierSec = (DateTime.UtcNow - currentTierStartUtc).TotalSeconds;
                int effectiveMaxWaitSec = config.MaxWaitMinutesPerClaim > 0
                    ? Math.Max(config.MaxWaitMinutesPerClaim * 60 + 45, currentTierExpectedSeconds + 45)
                    : 0;
                if (effectiveMaxWaitSec > 0 && elapsedTierSec >= effectiveMaxWaitSec)
                {
                    log($"Đã chờ quá {FormatDuration(effectiveMaxWaitSec)} tại '{anchorName}' mà chưa nhận được xu → chuyển phòng mới...");
                    MarkShopVisited(anchorName);
                    await SwitchToNextCoinRoomAsync(config, serial, adbPath, screenW, screenH, room.ExploreNode, log, controller, ct);
                    ResetRoomTracking(ref currentRoomKey, ref claimsInCurrentRoom, ref roomEnteredUtc, ref currentTierStartUtc, ref currentTierExpectedSeconds, ref lastKnownStreamerCoinValue, ref awaitingInitialBoxLoad, ref lastBlindTapUtc, ref blindTapAttempts);
                    continue;
                }

                int remainSec = Math.Max(0, currentTierExpectedSeconds - (int)elapsedTierSec);
                stats.CurrentRoomName = string.IsNullOrEmpty(stagePrefix) ? anchorName : $"{stagePrefix}{anchorName}";
                stats.CurrentStatus = $"{room.StreamerTopText} ({room.StreamerCoinText}) • đã chờ {FormatDuration((int)elapsedTierSec)}";
                onStatsUpdated(CloneStats(stats));
                ReportMainProgress(controller, config, stats);

                // Thả tim nhẹ ngẫu nhiên mỗi 50–85 giây để tự nhiên như người xem thật
                if (config.HumanLikeHeartTap && (DateTime.UtcNow - lastHeartUtc).TotalSeconds >= _rng.Next(50, 85))
                {
                    if (room.LikeButtonNode != null && room.LikeButtonNode.HasValidBounds)
                    {
                        await _adb.TapAsync(serial, adbPath, room.LikeButtonNode.CenterX, room.LikeButtonNode.CenterY, true, ct);
                    }
                    else
                    {
                        await _adb.TapAsync(serial, adbPath, (int)(screenW * 0.92), (int)(screenH * 0.88), true, ct);
                    }
                    lastHeartUtc = DateTime.UtcNow;
                }

                // Nghỉ 5 giây giữa mỗi nhịp kiểm tra (rút ngắn còn 2.5s khi sắp tới giờ nhận!)
                int pollMs = remainSec <= 20 ? 2500 : 5000;
                await controller.DelayAsync(pollMs, ct, log);
            }

            if (!stats.StoppedByProtection && !isInSequence)
            {
                stats.CurrentStatus = "Đã hoàn tất";
                onStatsUpdated(CloneStats(stats));
            }
            return stats;
        }

        /// <summary>
        /// Vòng lặp tự động xem phim Shopee Drama, tự lướt tập / đổi bộ phim và định kỳ vào trang PHẦN THƯỞNG
        /// để điểm danh, nhận các rương mốc (1p / 5p / 60p / 90p) và đối chiếu số dư Xu tăng thêm thực tế.
        /// </summary>
        private async Task<ShopeeLiveStats> RunDramaCoinFarmingLoopAsync(
            Func<ShopeeLiveConfig> readConfig,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            Action<byte[]>? onPreviewPng,
            TaskExecutionController controller,
            CancellationToken ct,
            string stagePrefix = "",
            bool isInSequence = false)
        {
            var config = readConfig();
            bool inDrama = await NavigateToShopeeDramaAsync(serial, adbPath, screenW, screenH, log, ct);
            if (!inDrama)
                throw new InvalidOperationException("Không thể tự động điều hướng vào trình phát Shopee Drama. Hãy mở mục Live & Video → Drama trên điện thoại rồi thử lại.");

            stats.CurrentRoomName = $"{stagePrefix}Shopee Drama";
            stats.CurrentCoinOffer = "Mốc 1p–90p";
            if (!isInSequence) stats.RoomsVisited = 1;
            else stats.RoomsVisited++;
            stats.CurrentStatus = "Đang chuẩn bị xem Shopee Drama...";
            onStatsUpdated(CloneStats(stats));

            await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);

            int? lastKnownBalance = null;
            bool checkedInToday = false;

            // Chỉ mở bảng PHẦN THƯỞNG đầu phiên nếu người dùng bật Điểm danh ngày hoặc bật kiểm tra số dư định kỳ (> 0)
            if (config.DramaAutoDailyCheckIn || config.DramaCheckRewardMinutes > 0)
            {
                var initReward = await CheckAndClaimFeedRewardsAsync(
                    config, serial, adbPath, screenW, screenH, isVideoMode: false, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                lastKnownBalance = initReward.CurrentBalance;
                checkedInToday = initReward.CheckedInToday;
                if (initReward.AllMilestonesDone)
                {
                    log("🎉 Toàn bộ mốc thưởng Xem Drama hôm nay đã hoàn thành!");
                    stats.CurrentStatus = "Đã xong mốc Drama hôm nay";
                    onStatsUpdated(CloneStats(stats));
                    return stats;
                }
            }

            var sessionStartUtc = DateTime.UtcNow;
            var lastSwipeUtc = DateTime.UtcNow;
            var lastRewardCheckUtc = DateTime.UtcNow;
            var lastHealthCheckUtc = DateTime.UtcNow;
            var lastPreviewUtc = DateTime.UtcNow;
            var lastWakeUtc = DateTime.UtcNow;
            var lastHeartUtc = DateTime.UtcNow;
            var lastActivityCheckUtc = DateTime.UtcNow;
            var lastVisualScanUtc = DateTime.UtcNow;
            int consecutiveFullWhiteScans = 0;
            int consecutiveMissingRewardBoxScans = 0;
            bool exhaustedByMissingBox = false;

            byte[]? lastFrameSignature = null;
            DateTime? freezeStartedUtc = null;
            int freezeSwipeEscalation = 0;

            double? anchorProgressRatio = null;
            DateTime? progressStuckStartedUtc = null;
            int? lastDetectedProgressBarY = null;

            double? anchorCapsuleWhiteRatio = null;
            DateTime? capsuleStuckStartedUtc = null;

            int episodesInCurrentSeries = 1;

            while (!ct.IsCancellationRequested)
            {
                config = readConfig();
                int totalSessionMin = config.DramaSessionMinutes;
                int rewardCheckIntervalSec = config.DramaCheckRewardMinutes > 0 ? config.DramaCheckRewardMinutes * 60 : 0;
                int swipeIntervalSec = config.DramaSwipeIntervalSeconds;

                var beforePauseUtc = DateTime.UtcNow;
                await controller.WaitIfPausedAsync(ct, log);
                var pausedSpan = DateTime.UtcNow - beforePauseUtc;
                if (pausedSpan.TotalSeconds >= 1)
                {
                    sessionStartUtc += pausedSpan;
                    lastSwipeUtc += pausedSpan;
                    lastRewardCheckUtc += pausedSpan;
                    if (freezeStartedUtc.HasValue) freezeStartedUtc = freezeStartedUtc.Value + pausedSpan;
                    if (progressStuckStartedUtc.HasValue) progressStuckStartedUtc = progressStuckStartedUtc.Value + pausedSpan;
                    if (capsuleStuckStartedUtc.HasValue) capsuleStuckStartedUtc = capsuleStuckStartedUtc.Value + pausedSpan;
                }

                double elapsedSessionMin = (DateTime.UtcNow - sessionStartUtc).TotalMinutes;

                // 1. Kiểm tra thời lượng phiên xem Drama
                if (totalSessionMin > 0 && elapsedSessionMin >= totalSessionMin)
                {
                    log($"Đã đủ thời gian xem Drama ({totalSessionMin} phút) — kiểm tra & nhận thưởng lần cuối...");
                    var finalReward = await CheckAndClaimFeedRewardsAsync(
                        config, serial, adbPath, screenW, screenH, isVideoMode: false, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                    lastKnownBalance = finalReward.CurrentBalance;
                    break;
                }

                // 2. Kiểm tra mục tiêu tổng số Xu
                if (config.TargetTotalCoins > 0 && stats.TotalCoinsClaimed >= config.TargetTotalCoins)
                {
                    log($"🎉 Đã đạt mục tiêu +{stats.TotalCoinsClaimed}/{config.TargetTotalCoins} Xu trong phiên Drama!");
                    break;
                }

                // 3. Kiểm tra bảo vệ thiết bị (nhiệt độ & pin) mỗi 20 giây
                if ((DateTime.UtcNow - lastHealthCheckUtc).TotalSeconds >= 20)
                {
                    lastHealthCheckUtc = DateTime.UtcNow;
                    if (await CheckAndTriggerDeviceProtectionAsync(config, serial, adbPath, stats, log, onStatsUpdated, ct))
                    {
                        break;
                    }
                }

                // 4. Giữ màn hình sáng mỗi 45 giây
                if (config.KeepScreenAwake && (DateTime.UtcNow - lastWakeUtc).TotalSeconds >= 45)
                {
                    await _adb.WakeScreenAsync(serial, adbPath, ct);
                    lastWakeUtc = DateTime.UtcNow;
                }

                // 5. Xác nhận máy vẫn đang ở trong màn hình phát Drama mỗi 25 giây (~80ms bằng dumpsys, không gây treo)
                if ((DateTime.UtcNow - lastActivityCheckUtc).TotalSeconds >= 25)
                {
                    lastActivityCheckUtc = DateTime.UtcNow;
                    var top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                    if (!top.IsShopeeForeground || !top.IsInDramaPlayer)
                    {
                        log("Phát hiện thiết bị thoát khỏi trình phát Drama — đang tự mở lại Shopee Drama...");
                        bool recovered = await NavigateToShopeeDramaAsync(serial, adbPath, screenW, screenH, log, ct);
                        lastFrameSignature = null;
                        freezeStartedUtc = null;
                        freezeSwipeEscalation = 0;
                        anchorProgressRatio = null;
                        progressStuckStartedUtc = null;
                        lastDetectedProgressBarY = null;
                        anchorCapsuleWhiteRatio = null;
                        capsuleStuckStartedUtc = null;
                        consecutiveMissingRewardBoxScans = 0;
                        if (!recovered)
                        {
                            var (reOk, reMsg, newSerial) = await _adb.ConnectAsync(config.DeviceAddress, adbPath, ct);
                            if (reOk)
                            {
                                serial = newSerial;
                                log($"✓ Đã kết nối lại ADB: {reMsg}");
                            }
                        }
                    }
                }

                // 6. Quét hình ảnh mỗi ~6 giây: kiểm tra khung nhận xu mỗi phút còn hiển thị không, bắt NGAY rương 🎁 Bất ngờ + phát hiện đứng hình / kịch tập cuối!
                if ((DateTime.UtcNow - lastVisualScanUtc).TotalSeconds >= 6)
                {
                    lastVisualScanUtc = DateTime.UtcNow;
                    byte[]? scanPng = await _adb.CaptureScreenshotPngAsync(serial, adbPath, ct);
                    if (scanPng != null && scanPng.Length > 0)
                    {
                        if (config.AutoRefreshPreview && (DateTime.UtcNow - lastPreviewUtc).TotalSeconds >= 12)
                        {
                            onPreviewPng?.Invoke(scanPng);
                            lastPreviewUtc = DateTime.UtcNow;
                        }

                        // 6a. Kiểm tra khung thông báo nhận xu mỗi phút còn hiển thị không (áp dụng cả chạy lẻ lẫn chuỗi tự động)
                        bool claimedInstant = false;
                        var visualState = InspectFeedRewardBoxPixels(scanPng);
                        if (visualState.IsRewardBoxVisible)
                        {
                            consecutiveMissingRewardBoxScans = 0;
                        }
                        else
                        {
                            consecutiveMissingRewardBoxScans++;
                            if (consecutiveMissingRewardBoxScans >= 4)
                            {
                                var topNow = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                                if (topNow.IsShopeeForeground && topNow.IsInDramaPlayer)
                                {
                                    exhaustedByMissingBox = true;
                                    log($"{stagePrefix}🏁 Khung thông báo nhận xu mỗi phút trên Drama đã biến mất (~{consecutiveMissingRewardBoxScans * 6}s liên tiếp) → Đã bào hết xu Drama hôm nay!");
                                    stats.CurrentStatus = "Đã hết xu Drama hôm nay";
                                    onStatsUpdated(CloneStats(stats));
                                    break;
                                }
                                consecutiveMissingRewardBoxScans = 0;
                            }
                        }

                        if (config.DramaAutoClaimMilestones)
                        {
                            if (visualState.IsFullWhiteStatic)
                                consecutiveFullWhiteScans++;
                            else
                                consecutiveFullWhiteScans = 0;

                            if (visualState.IsSurpriseChestReady || consecutiveFullWhiteScans >= 2)
                            {
                                consecutiveFullWhiteScans = 0;
                                claimedInstant = true;
                                lastFrameSignature = null;
                                freezeStartedUtc = null;
                                freezeSwipeEscalation = 0;
                                anchorProgressRatio = null;
                                progressStuckStartedUtc = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                                if (config.AutoRefreshPreview)
                                    onPreviewPng?.Invoke(scanPng);
                                log(visualState.IsSurpriseChestReady
                                    ? "🎁 Phát hiện rương GIẢI THƯỞNG BẤT NGỜ vừa xuất hiện trên Drama — bấm nhận ngay!"
                                    : "🎁 Phát hiện ô thưởng Drama đã đầy 100% chờ bấm nhận — đang bấm nhận...");

                                var instantRes = await CheckAndClaimFeedRewardsAsync(
                                    config, serial, adbPath, screenW, screenH, isVideoMode: false, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                                lastKnownBalance = instantRes.CurrentBalance;
                                checkedInToday = instantRes.CheckedInToday;
                                if (instantRes.AllMilestonesDone)
                                {
                                    exhaustedByMissingBox = true;
                                    log("🎉 Toàn bộ mốc thưởng Xem Drama hôm nay đã hoàn thành! Kết thúc phiên.");
                                    stats.CurrentStatus = "Đã xong mốc Drama hôm nay";
                                    onStatsUpdated(CloneStats(stats));
                                    break;
                                }
                                await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                                lastPreviewUtc = DateTime.UtcNow;
                            }
                        }

                        // 6b. Phát hiện kịch tập cuối (thanh progress thời gian video hoặc thanh nạp xu đứng yên dù khung hình lặp lại) & đứng hình!
                        if (!claimedInstant && config.FreezeTimeoutSeconds > 0)
                        {
                            var nowUtc = DateTime.UtcNow;

                            // Tín hiệu 1: Tự động dò động thanh progress thời gian video ở vùng dưới màn hình (78%..99.2% H — không cố định vị trí Y)
                            bool isProgressStuck = false;
                            DramaProgressBarReading? currProg = MeasureDramaVideoProgressBar(scanPng, lastDetectedProgressBarY);
                            if (currProg.HasValue)
                            {
                                lastDetectedProgressBarY = currProg.Value.BarY;
                                if (!anchorProgressRatio.HasValue || Math.Abs(currProg.Value.ProgressRatio - anchorProgressRatio.Value) >= 0.015)
                                {
                                    anchorProgressRatio = currProg.Value.ProgressRatio;
                                    progressStuckStartedUtc = nowUtc;
                                }
                                else if (progressStuckStartedUtc.HasValue &&
                                         (nowUtc - progressStuckStartedUtc.Value).TotalSeconds >= config.FreezeTimeoutSeconds)
                                {
                                    isProgressStuck = true;
                                }
                            }

                            // Tín hiệu 2: Thanh nạp xu màu trắng bên trong khung 'Xem 1 phút nhận' ngừng tăng
                            bool isCoinTimerStuck = false;
                            int coinTimerTimeoutSec = Math.Max(24, config.FreezeTimeoutSeconds + 6);
                            if (visualState.IsRewardBoxVisible && !visualState.IsSurpriseChestReady && !visualState.IsFullWhiteStatic)
                            {
                                if (!anchorCapsuleWhiteRatio.HasValue || Math.Abs(visualState.CapsuleWhiteRatio - anchorCapsuleWhiteRatio.Value) >= 0.02)
                                {
                                    anchorCapsuleWhiteRatio = visualState.CapsuleWhiteRatio;
                                    capsuleStuckStartedUtc = nowUtc;
                                }
                                else if (capsuleStuckStartedUtc.HasValue &&
                                         (nowUtc - capsuleStuckStartedUtc.Value).TotalSeconds >= coinTimerTimeoutSec)
                                {
                                    isCoinTimerStuck = true;
                                }
                            }
                            else
                            {
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                            }

                            // Tín hiệu 3: Khung hình trung tâm đứng yên
                            bool isFrameFrozenNow = false;
                            bool isFrameFrozenTimeout = false;
                            byte[]? currSig = ComputeVideoCenterSignature(scanPng);
                            if (currSig != null)
                            {
                                if (lastFrameSignature != null && IsVideoFrameFrozen(lastFrameSignature, currSig))
                                {
                                    isFrameFrozenNow = true;
                                    freezeStartedUtc ??= nowUtc;
                                    if ((nowUtc - freezeStartedUtc.Value).TotalSeconds >= config.FreezeTimeoutSeconds)
                                        isFrameFrozenTimeout = true;
                                }
                                else
                                {
                                    freezeStartedUtc = null;
                                    freezeSwipeEscalation = 0;
                                    lastFrameSignature = currSig;
                                }
                            }

                            if (isProgressStuck && !isFrameFrozenNow)
                            {
                                // Khung hình vẫn chạy/lặp lại nhưng thanh thời gian video đứng im -> Dấu hiệu đặc trưng của tập cuối lặp lại!
                                string progInfo = currProg.HasValue
                                    ? $" (~{currProg.Value.ProgressRatio * 100:0}%, y={currProg.Value.BarY})"
                                    : string.Empty;
                                log($"🔄 Thanh thời gian video Drama{progInfo} không thay đổi quá {config.FreezeTimeoutSeconds}s (tập cuối đang phát lặp lại) — tự chuyển sang bộ Drama mới!");
                                await SwitchToNewDramaSeriesAsync(serial, adbPath, screenW, screenH, log, controller, ct);
                                episodesInCurrentSeries = 1;
                                stats.RoomsVisited++;
                                freezeSwipeEscalation = 0;
                                freezeStartedUtc = null;
                                lastFrameSignature = null;
                                anchorProgressRatio = null;
                                progressStuckStartedUtc = null;
                                lastDetectedProgressBarY = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                                lastSwipeUtc = DateTime.UtcNow;

                                await controller.DelayAsync(1800, ct, log);
                                await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                                lastPreviewUtc = DateTime.UtcNow;
                            }
                            else if (isCoinTimerStuck)
                            {
                                log($"🔄 Thanh đếm giờ nhận xu Drama ngừng chạy quá {coinTimerTimeoutSec}s (tập đã xem/lặp lại) — tự chuyển sang bộ Drama mới!");
                                await SwitchToNewDramaSeriesAsync(serial, adbPath, screenW, screenH, log, controller, ct);
                                episodesInCurrentSeries = 1;
                                stats.RoomsVisited++;
                                freezeSwipeEscalation = 0;
                                freezeStartedUtc = null;
                                lastFrameSignature = null;
                                anchorProgressRatio = null;
                                progressStuckStartedUtc = null;
                                lastDetectedProgressBarY = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                                lastSwipeUtc = DateTime.UtcNow;

                                await controller.DelayAsync(1800, ct, log);
                                await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                                lastPreviewUtc = DateTime.UtcNow;
                            }
                            else if (isFrameFrozenTimeout || isProgressStuck)
                            {
                                freezeSwipeEscalation++;
                                freezeStartedUtc = null;
                                lastFrameSignature = null;
                                anchorProgressRatio = null;
                                progressStuckStartedUtc = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;

                                if (freezeSwipeEscalation == 1)
                                {
                                    log($"⚠ Phát hiện video Drama đứng hình / thanh tiến trình dừng quá {config.FreezeTimeoutSeconds}s — thử vuốt sang tập kế tiếp...");
                                    await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.76), screenW / 2, (int)(screenH * 0.24), 320, ct);
                                    episodesInCurrentSeries++;
                                    stats.RoomsVisited++;
                                    lastSwipeUtc = DateTime.UtcNow;
                                }
                                else
                                {
                                    log($"⚠ Video vẫn đứng hình sau khi vuốt (khả năng đã hết tập cuối bộ phim) — tự quay ra chọn bộ Drama mới!");
                                    await SwitchToNewDramaSeriesAsync(serial, adbPath, screenW, screenH, log, controller, ct);
                                    episodesInCurrentSeries = 1;
                                    stats.RoomsVisited++;
                                    freezeSwipeEscalation = 0;
                                    lastSwipeUtc = DateTime.UtcNow;
                                }

                                await controller.DelayAsync(1800, ct, log);
                                await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                                lastPreviewUtc = DateTime.UtcNow;
                            }
                        }
                    }
                }

                // 6.5. Định kỳ mở trang PHẦN THƯỞNG để đối chiếu số dư Xu tự cộng (chỉ chạy khi người dùng đặt > 0 phút)
                if (rewardCheckIntervalSec > 0 && (DateTime.UtcNow - lastRewardCheckUtc).TotalSeconds >= rewardCheckIntervalSec)
                {
                    lastRewardCheckUtc = DateTime.UtcNow;
                    lastFrameSignature = null;
                    freezeStartedUtc = null;
                    anchorProgressRatio = null;
                    progressStuckStartedUtc = null;
                    anchorCapsuleWhiteRatio = null;
                    capsuleStuckStartedUtc = null;
                    var rewardRes = await CheckAndClaimFeedRewardsAsync(
                        config, serial, adbPath, screenW, screenH, isVideoMode: false, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                    lastKnownBalance = rewardRes.CurrentBalance;
                    checkedInToday = rewardRes.CheckedInToday;

                    if (rewardRes.AllMilestonesDone)
                    {
                        exhaustedByMissingBox = true;
                        log("🎉 Toàn bộ mốc thưởng Xem Drama hôm nay đã hoàn thành! Kết thúc phiên.");
                        stats.CurrentStatus = "Đã xong mốc Drama hôm nay";
                        onStatsUpdated(CloneStats(stats));
                        break;
                    }

                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                // 7. Chuyển tập / đổi bộ phim định kỳ (nếu người dùng đặt Lướt tập > 0)
                if (swipeIntervalSec > 0 && (DateTime.UtcNow - lastSwipeUtc).TotalSeconds >= swipeIntervalSec)
                {
                    lastSwipeUtc = DateTime.UtcNow;
                    lastFrameSignature = null;
                    freezeStartedUtc = null;
                    freezeSwipeEscalation = 0;
                    anchorProgressRatio = null;
                    progressStuckStartedUtc = null;
                    anchorCapsuleWhiteRatio = null;
                    capsuleStuckStartedUtc = null;

                    if (config.DramaSwitchSeriesAfterEpisodes > 0 && episodesInCurrentSeries >= config.DramaSwitchSeriesAfterEpisodes)
                    {
                        log($"🔄 Đã xem {episodesInCurrentSeries} tập của bộ hiện tại — quay ra chọn bộ Drama mới...");
                        await SwitchToNewDramaSeriesAsync(serial, adbPath, screenW, screenH, log, controller, ct);
                        episodesInCurrentSeries = 1;
                        stats.RoomsVisited++;
                    }
                    else
                    {
                        log($"⏭ Vuốt sang tập Drama kế tiếp (tập #{episodesInCurrentSeries + 1})...");
                        await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.76), screenW / 2, (int)(screenH * 0.24), 320, ct);
                        episodesInCurrentSeries++;
                        stats.RoomsVisited++;
                    }

                    await controller.DelayAsync(1800, ct, log);
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                // 8. Thả tim nhẹ tự nhiên mỗi 70–115 giây
                if (config.HumanLikeHeartTap && (DateTime.UtcNow - lastHeartUtc).TotalSeconds >= _rng.Next(70, 115))
                {
                    await _adb.TapAsync(serial, adbPath, (int)(screenW * 0.92), (int)(screenH * 0.65), true, ct);
                    lastHeartUtc = DateTime.UtcNow;
                }

                // 9. Cập nhật ảnh xem trước thiết bị mỗi 15 giây
                if (config.AutoRefreshPreview && (DateTime.UtcNow - lastPreviewUtc).TotalSeconds >= 15)
                {
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                // Cập nhật trạng thái & thanh tiến trình
                string balText = lastKnownBalance.HasValue ? $"Số dư: {lastKnownBalance.Value:N0} Xu" : "Đang quét rương 🎁";
                string rewardHint = rewardCheckIntervalSec > 0
                    ? $"đồng bộ Xu sau {FormatDuration(Math.Max(0, rewardCheckIntervalSec - (int)(DateTime.UtcNow - lastRewardCheckUtc).TotalSeconds))}"
                    : "tự bắt rương 🎁 Bất ngờ";
                stats.CurrentRoomName = $"{stagePrefix}Shopee Drama (Tập #{episodesInCurrentSeries})";
                stats.CurrentCoinOffer = balText;
                stats.CurrentStatus = $"Đã xem {(int)elapsedSessionMin}p • {rewardHint}";
                onStatsUpdated(CloneStats(stats));

                if (totalSessionMin > 0)
                {
                    controller.ReportProgress(
                        (int)Math.Min(totalSessionMin, elapsedSessionMin),
                        totalSessionMin,
                        $"{stagePrefix}Shopee Drama: {(int)elapsedSessionMin}/{totalSessionMin} phút | +{stats.TotalCoinsClaimed:N0} Xu | {balText}",
                        isIndeterminate: false,
                        isRunning: true);
                }
                else
                {
                    ReportMainProgress(controller, config, stats);
                }

                await controller.DelayAsync(5000, ct, log);
            }

            if (!stats.StoppedByProtection && !isInSequence && !exhaustedByMissingBox)
            {
                stats.CurrentStatus = "Đã hoàn tất phiên Drama";
                onStatsUpdated(CloneStats(stats));
            }
            return stats;
        }

        /// <summary>
        /// Vòng lặp tự động lướt Shopee Video, định kỳ bấm ô PHẦN THƯỞNG để nhận Giải thưởng bất ngờ (🎁 Bất ngờ),
        /// điểm danh hàng ngày, nhận rương mốc 32p/90p và đo chính xác số dư Xu tăng thêm.
        /// </summary>
        private async Task<ShopeeLiveStats> RunVideoCoinFarmingLoopAsync(
            Func<ShopeeLiveConfig> readConfig,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            Action<byte[]>? onPreviewPng,
            TaskExecutionController controller,
            CancellationToken ct,
            string stagePrefix = "",
            bool isInSequence = false)
        {
            var config = readConfig();
            bool inVideo = await NavigateToShopeeVideoAsync(serial, adbPath, screenW, screenH, log, ct);
            if (!inVideo)
                throw new InvalidOperationException("Không thể tự động điều hướng vào tab Shopee Video. Hãy mở mục Live & Video → Video trên điện thoại rồi thử lại.");

            stats.CurrentRoomName = $"{stagePrefix}Shopee Video";
            stats.CurrentCoinOffer = "Mốc 1p–90p";
            if (!isInSequence) stats.RoomsVisited = 1;
            else stats.RoomsVisited++;
            stats.CurrentStatus = "Đang chuẩn bị lướt Shopee Video...";
            onStatsUpdated(CloneStats(stats));

            await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);

            int? lastKnownBalance = null;
            bool checkedInToday = false;

            if (config.VideoAutoDailyCheckIn || config.VideoCheckRewardMinutes > 0)
            {
                var initReward = await CheckAndClaimFeedRewardsAsync(
                    config, serial, adbPath, screenW, screenH, isVideoMode: true, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                lastKnownBalance = initReward.CurrentBalance;
                checkedInToday = initReward.CheckedInToday;
                if (initReward.AllMilestonesDone)
                {
                    log("🎉 Toàn bộ mốc thưởng Xem Live & Video hôm nay đã hoàn thành!");
                    stats.CurrentStatus = "Đã xong mốc Video hôm nay";
                    onStatsUpdated(CloneStats(stats));
                    return stats;
                }
            }

            var sessionStartUtc = DateTime.UtcNow;
            var lastSwipeUtc = DateTime.UtcNow;
            var lastRewardCheckUtc = DateTime.UtcNow;
            var lastHealthCheckUtc = DateTime.UtcNow;
            var lastPreviewUtc = DateTime.UtcNow;
            var lastWakeUtc = DateTime.UtcNow;
            var lastHeartUtc = DateTime.UtcNow;
            var lastActivityCheckUtc = DateTime.UtcNow;
            var lastVisualScanUtc = DateTime.UtcNow;
            int consecutiveFullWhiteScans = 0;
            int consecutiveMissingRewardBoxScans = 0;
            bool exhaustedByMissingBox = false;

            byte[]? lastFrameSignature = null;
            DateTime? freezeStartedUtc = null;
            double? anchorCapsuleWhiteRatio = null;
            DateTime? capsuleStuckStartedUtc = null;

            int videosWatched = 1;
            int lastBaseSwipeSec = config.VideoSwipeIntervalSeconds;
            int nextSwipeSec = lastBaseSwipeSec > 0 ? Math.Max(8, lastBaseSwipeSec + _rng.Next(-3, 5)) : 0;

            while (!ct.IsCancellationRequested)
            {
                config = readConfig();
                int totalSessionMin = config.VideoSessionMinutes;
                int rewardCheckIntervalSec = config.VideoCheckRewardMinutes > 0 ? config.VideoCheckRewardMinutes * 60 : 0;
                int baseSwipeSec = config.VideoSwipeIntervalSeconds;
                if (baseSwipeSec != lastBaseSwipeSec)
                {
                    lastBaseSwipeSec = baseSwipeSec;
                    nextSwipeSec = baseSwipeSec > 0 ? Math.Max(8, baseSwipeSec + _rng.Next(-3, 5)) : 0;
                }

                var beforePauseUtc = DateTime.UtcNow;
                await controller.WaitIfPausedAsync(ct, log);
                var pausedSpan = DateTime.UtcNow - beforePauseUtc;
                if (pausedSpan.TotalSeconds >= 1)
                {
                    sessionStartUtc += pausedSpan;
                    lastSwipeUtc += pausedSpan;
                    lastRewardCheckUtc += pausedSpan;
                    if (freezeStartedUtc.HasValue) freezeStartedUtc = freezeStartedUtc.Value + pausedSpan;
                    if (capsuleStuckStartedUtc.HasValue) capsuleStuckStartedUtc = capsuleStuckStartedUtc.Value + pausedSpan;
                }

                double elapsedSessionMin = (DateTime.UtcNow - sessionStartUtc).TotalMinutes;

                // 1. Kiểm tra thời lượng phiên lướt Video
                if (totalSessionMin > 0 && elapsedSessionMin >= totalSessionMin)
                {
                    log($"Đã đủ thời gian xem Video ({totalSessionMin} phút) — kiểm tra & nhận thưởng lần cuối...");
                    var finalReward = await CheckAndClaimFeedRewardsAsync(
                        config, serial, adbPath, screenW, screenH, isVideoMode: true, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                    lastKnownBalance = finalReward.CurrentBalance;
                    break;
                }

                // 2. Kiểm tra mục tiêu tổng số Xu
                if (config.TargetTotalCoins > 0 && stats.TotalCoinsClaimed >= config.TargetTotalCoins)
                {
                    log($"🎉 Đã đạt mục tiêu +{stats.TotalCoinsClaimed}/{config.TargetTotalCoins} Xu trong phiên Shopee Video!");
                    break;
                }

                // 3. Kiểm tra bảo vệ thiết bị (nhiệt độ & pin) mỗi 20 giây
                if ((DateTime.UtcNow - lastHealthCheckUtc).TotalSeconds >= 20)
                {
                    lastHealthCheckUtc = DateTime.UtcNow;
                    if (await CheckAndTriggerDeviceProtectionAsync(config, serial, adbPath, stats, log, onStatsUpdated, ct))
                    {
                        break;
                    }
                }

                // 4. Giữ màn hình sáng mỗi 45 giây
                if (config.KeepScreenAwake && (DateTime.UtcNow - lastWakeUtc).TotalSeconds >= 45)
                {
                    await _adb.WakeScreenAsync(serial, adbPath, ct);
                    lastWakeUtc = DateTime.UtcNow;
                }

                // 5. Xác nhận máy vẫn đang ở Shopee Video (không bị văng app hay nhảy sang Live/Drama) mỗi 25s
                if ((DateTime.UtcNow - lastActivityCheckUtc).TotalSeconds >= 25)
                {
                    lastActivityCheckUtc = DateTime.UtcNow;
                    var top = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                    if (!top.IsShopeeForeground || top.IsInLivePlayer || top.IsInDramaPlayer)
                    {
                        log("Phát hiện màn hình lệch khỏi Shopee Video — đang điều hướng quay lại tab Video...");
                        bool recovered = await NavigateToShopeeVideoAsync(serial, adbPath, screenW, screenH, log, ct);
                        lastFrameSignature = null;
                        freezeStartedUtc = null;
                        anchorCapsuleWhiteRatio = null;
                        capsuleStuckStartedUtc = null;
                        consecutiveMissingRewardBoxScans = 0;
                        if (!recovered)
                        {
                            var (reOk, reMsg, newSerial) = await _adb.ConnectAsync(config.DeviceAddress, adbPath, ct);
                            if (reOk)
                            {
                                serial = newSerial;
                                log($"✓ Đã kết nối lại ADB: {reMsg}");
                            }
                        }
                    }
                }

                // 6. Quét hình ảnh mỗi ~6 giây: kiểm tra khung nhận xu mỗi phút còn hiển thị không, bắt NGAY rương 🎁 Bất ngờ + phát hiện video đứng hình!
                if ((DateTime.UtcNow - lastVisualScanUtc).TotalSeconds >= 6)
                {
                    lastVisualScanUtc = DateTime.UtcNow;
                    byte[]? scanPng = await _adb.CaptureScreenshotPngAsync(serial, adbPath, ct);
                    if (scanPng != null && scanPng.Length > 0)
                    {
                        if (config.AutoRefreshPreview && (DateTime.UtcNow - lastPreviewUtc).TotalSeconds >= 12)
                        {
                            onPreviewPng?.Invoke(scanPng);
                            lastPreviewUtc = DateTime.UtcNow;
                        }

                        bool claimedInstant = false;
                        var visualState = InspectFeedRewardBoxPixels(scanPng);
                        if (visualState.IsRewardBoxVisible)
                        {
                            consecutiveMissingRewardBoxScans = 0;
                        }
                        else
                        {
                            consecutiveMissingRewardBoxScans++;
                            if (consecutiveMissingRewardBoxScans >= 4)
                            {
                                var topNow = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                                if (topNow.IsShopeeForeground && !topNow.IsInLivePlayer && !topNow.IsInDramaPlayer)
                                {
                                    exhaustedByMissingBox = true;
                                    log($"{stagePrefix}🏁 Khung thông báo nhận xu mỗi phút trên Video đã biến mất (~{consecutiveMissingRewardBoxScans * 6}s liên tiếp) → Đã bào hết xu Video hôm nay!");
                                    stats.CurrentStatus = "Đã hết xu Video hôm nay";
                                    onStatsUpdated(CloneStats(stats));
                                    break;
                                }
                                consecutiveMissingRewardBoxScans = 0;
                            }
                        }

                        if (config.VideoAutoClaimMilestones)
                        {
                            if (visualState.IsFullWhiteStatic)
                                consecutiveFullWhiteScans++;
                            else
                                consecutiveFullWhiteScans = 0;

                            if (visualState.IsSurpriseChestReady || consecutiveFullWhiteScans >= 2)
                            {
                                consecutiveFullWhiteScans = 0;
                                claimedInstant = true;
                                lastFrameSignature = null;
                                freezeStartedUtc = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                                if (config.AutoRefreshPreview)
                                    onPreviewPng?.Invoke(scanPng);
                                log(visualState.IsSurpriseChestReady
                                    ? "🎁 Phát hiện rương GIẢI THƯỞNG BẤT NGỜ vừa xuất hiện trên Video — bấm nhận ngay!"
                                    : "🎁 Phát hiện ô thưởng Video đã đầy 100% chờ bấm nhận — đang bấm nhận...");

                                var instantRes = await CheckAndClaimFeedRewardsAsync(
                                    config, serial, adbPath, screenW, screenH, isVideoMode: true, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                                lastKnownBalance = instantRes.CurrentBalance;
                                checkedInToday = instantRes.CheckedInToday;
                                if (instantRes.AllMilestonesDone)
                                {
                                    exhaustedByMissingBox = true;
                                    log("🎉 Toàn bộ mốc thưởng Xem Live & Video hôm nay đã hoàn thành! Kết thúc phiên.");
                                    stats.CurrentStatus = "Đã xong mốc Video hôm nay";
                                    onStatsUpdated(CloneStats(stats));
                                    break;
                                }
                                await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                                lastPreviewUtc = DateTime.UtcNow;
                            }
                        }

                        if (!claimedInstant && config.FreezeTimeoutSeconds > 0)
                        {
                            var nowUtc = DateTime.UtcNow;
                            bool isCoinTimerStuck = false;
                            int coinTimerTimeoutSec = Math.Max(24, config.FreezeTimeoutSeconds + 6);
                            if (visualState.IsRewardBoxVisible && !visualState.IsSurpriseChestReady && !visualState.IsFullWhiteStatic)
                            {
                                if (!anchorCapsuleWhiteRatio.HasValue || Math.Abs(visualState.CapsuleWhiteRatio - anchorCapsuleWhiteRatio.Value) >= 0.02)
                                {
                                    anchorCapsuleWhiteRatio = visualState.CapsuleWhiteRatio;
                                    capsuleStuckStartedUtc = nowUtc;
                                }
                                else if (capsuleStuckStartedUtc.HasValue &&
                                         (nowUtc - capsuleStuckStartedUtc.Value).TotalSeconds >= coinTimerTimeoutSec)
                                {
                                    isCoinTimerStuck = true;
                                }
                            }
                            else
                            {
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                            }

                            bool isFrameFrozenTimeout = false;
                            byte[]? currSig = ComputeVideoCenterSignature(scanPng);
                            if (currSig != null)
                            {
                                if (lastFrameSignature != null && IsVideoFrameFrozen(lastFrameSignature, currSig))
                                {
                                    freezeStartedUtc ??= nowUtc;
                                    if ((nowUtc - freezeStartedUtc.Value).TotalSeconds >= config.FreezeTimeoutSeconds)
                                        isFrameFrozenTimeout = true;
                                }
                                else
                                {
                                    freezeStartedUtc = null;
                                    lastFrameSignature = currSig;
                                }
                            }

                            if (isFrameFrozenTimeout || isCoinTimerStuck)
                            {
                                freezeStartedUtc = null;
                                lastFrameSignature = null;
                                anchorCapsuleWhiteRatio = null;
                                capsuleStuckStartedUtc = null;
                                videosWatched++;
                                stats.RoomsVisited = videosWatched;
                                lastSwipeUtc = DateTime.UtcNow;
                                log(isCoinTimerStuck
                                    ? $"⚠ Thanh đếm giờ nhận xu Video ngừng chạy quá {coinTimerTimeoutSec}s — tự vuốt sang video kế tiếp..."
                                    : $"⚠ Phát hiện video đứng hình quá {config.FreezeTimeoutSeconds}s — tự vuốt sang video kế tiếp...");
                                await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.76), screenW / 2, (int)(screenH * 0.22), 300, ct);
                                await controller.DelayAsync(1500, ct, log);
                            }
                        }
                    }
                }

                // 6.5. Định kỳ bấm ô PHẦN THƯỞNG để đối chiếu số dư Xu tự cộng (chỉ chạy khi người dùng đặt > 0 phút)
                if (rewardCheckIntervalSec > 0 && (DateTime.UtcNow - lastRewardCheckUtc).TotalSeconds >= rewardCheckIntervalSec)
                {
                    lastRewardCheckUtc = DateTime.UtcNow;
                    lastFrameSignature = null;
                    freezeStartedUtc = null;
                    anchorCapsuleWhiteRatio = null;
                    capsuleStuckStartedUtc = null;
                    var rewardRes = await CheckAndClaimFeedRewardsAsync(
                        config, serial, adbPath, screenW, screenH, isVideoMode: true, lastKnownBalance, checkedInToday, stats, log, onStatsUpdated, controller, ct);
                    lastKnownBalance = rewardRes.CurrentBalance;
                    checkedInToday = rewardRes.CheckedInToday;

                    if (rewardRes.AllMilestonesDone)
                    {
                        exhaustedByMissingBox = true;
                        log("🎉 Toàn bộ mốc thưởng Xem Live & Video hôm nay đã hoàn thành! Kết thúc phiên.");
                        stats.CurrentStatus = "Đã xong mốc Video hôm nay";
                        onStatsUpdated(CloneStats(stats));
                        break;
                    }

                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                // 7. Lướt sang video ngắn tiếp theo theo chu kỳ tự nhiên
                if (nextSwipeSec > 0 && (DateTime.UtcNow - lastSwipeUtc).TotalSeconds >= nextSwipeSec)
                {
                    lastSwipeUtc = DateTime.UtcNow;
                    lastFrameSignature = null;
                    freezeStartedUtc = null;
                    anchorCapsuleWhiteRatio = null;
                    capsuleStuckStartedUtc = null;
                    nextSwipeSec = Math.Max(8, baseSwipeSec + _rng.Next(-3, 5));
                    videosWatched++;
                    stats.RoomsVisited = videosWatched;
                    log($"⏭ Lướt sang video tiếp theo (video #{videosWatched})...");
                    await _adb.SwipeAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.76), screenW / 2, (int)(screenH * 0.22), 300, ct);
                    await controller.DelayAsync(1400, ct, log);
                }

                // 8. Thả tim nhẹ ngẫu nhiên mỗi 55–95 giây
                if (config.HumanLikeHeartTap && (DateTime.UtcNow - lastHeartUtc).TotalSeconds >= _rng.Next(55, 95))
                {
                    await _adb.TapAsync(serial, adbPath, (int)(screenW * 0.92), (int)(screenH * 0.65), true, ct);
                    lastHeartUtc = DateTime.UtcNow;
                }

                // 9. Cập nhật ảnh xem trước thiết bị mỗi 15 giây
                if (config.AutoRefreshPreview && (DateTime.UtcNow - lastPreviewUtc).TotalSeconds >= 15)
                {
                    await RefreshPreviewIfEnabledAsync(config, serial, adbPath, onPreviewPng, ct);
                    lastPreviewUtc = DateTime.UtcNow;
                }

                string balText = lastKnownBalance.HasValue ? $"Số dư: {lastKnownBalance.Value:N0} Xu" : "Đang quét rương 🎁";
                string rewardHint = rewardCheckIntervalSec > 0
                    ? $"đồng bộ Xu sau {FormatDuration(Math.Max(0, rewardCheckIntervalSec - (int)(DateTime.UtcNow - lastRewardCheckUtc).TotalSeconds))}"
                    : "tự bắt rương 🎁 Bất ngờ";
                stats.CurrentRoomName = $"{stagePrefix}Shopee Video (#{videosWatched})";
                stats.CurrentCoinOffer = balText;
                stats.CurrentStatus = $"Đã xem {(int)elapsedSessionMin}p • {rewardHint}";
                onStatsUpdated(CloneStats(stats));

                if (totalSessionMin > 0)
                {
                    controller.ReportProgress(
                        (int)Math.Min(totalSessionMin, elapsedSessionMin),
                        totalSessionMin,
                        $"{stagePrefix}Shopee Video: {(int)elapsedSessionMin}/{totalSessionMin} phút | +{stats.TotalCoinsClaimed:N0} Xu | {balText}",
                        isIndeterminate: false,
                        isRunning: true);
                }
                else
                {
                    ReportMainProgress(controller, config, stats);
                }

                await controller.DelayAsync(4000, ct, log);
            }

            if (!stats.StoppedByProtection && !isInSequence && !exhaustedByMissingBox)
            {
                stats.CurrentStatus = "Đã hoàn tất phiên Video";
                onStatsUpdated(CloneStats(stats));
            }
            return stats;
        }

        private sealed class FeedRewardCheckResult
        {
            public int? CurrentBalance { get; set; }
            public bool CheckedInToday { get; set; }
            public bool AllMilestonesDone { get; set; }
        }

        private async Task<FeedRewardCheckResult> CheckAndClaimFeedRewardsAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            bool isVideoMode,
            int? previousBalance,
            bool alreadyCheckedIn,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            string modeTitle = isVideoMode ? "Video" : "Drama";
            bool autoCheckIn = isVideoMode ? config.VideoAutoDailyCheckIn : config.DramaAutoDailyCheckIn;
            bool autoClaimMilestones = isVideoMode ? config.VideoAutoClaimMilestones : config.DramaAutoClaimMilestones;

            var result = new FeedRewardCheckResult
            {
                CurrentBalance = previousBalance,
                CheckedInToday = alreadyCheckedIn
            };

            // Hộp PHẦN THƯỞNG trên cả Drama và Video nằm ở [503,140][699,266] trên 720x1480
            int rewardBoxX = (int)(screenW * 0.835);
            int rewardBoxY = (int)(screenH * 0.152);

            log($"🎁 Đang bấm ô PHẦN THƯỞNG {modeTitle} để nhận Giải thưởng bất ngờ / kiểm tra số dư Xu...");
            await _adb.TapAsync(serial, adbPath, rewardBoxX, rewardBoxY, true, ct);
            await controller.DelayAsync(2200, ct, log);

            var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
            if (!dump.Success)
            {
                await controller.DelayAsync(1200, ct, log);
                dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
            }

            if (!dump.Success)
            {
                log($"Chưa đọc được phản hồi hộp PHẦN THƯỞNG — tiếp tục xem {modeTitle}...");
                return result;
            }

            // ====== TRƯỜNG HỢP 1: POPUP "CHÚC MỪNG BẠN NHẬN THƯỞNG" TỪ RƯƠNG 🎁 BẤT NGỜ ======
            var (isSurprisePopup, surpriseCoins, surpriseDismissNode) = TryParseSurpriseRewardPopup(dump.Nodes, screenW, screenH);
            if (isSurprisePopup)
            {
                stats.DailyBoxClaimsCount++;
                stats.StreamerClaimsCount++;
                if (surpriseCoins > 0)
                {
                    stats.TotalCoinsClaimed += surpriseCoins;
                    if (result.CurrentBalance.HasValue)
                        result.CurrentBalance += surpriseCoins;
                }

                log($"🎉 ĐÃ NHẬN GIẢI THƯỞNG BẤT NGỜ (🎁 Bất ngờ): +{(surpriseCoins > 0 ? surpriseCoins.ToString("N0") : "?")} Xu! (Tổng phiên: +{stats.TotalCoinsClaimed:N0} Xu)");
                stats.CurrentStatus = $"🎉 Vừa nhận Giải thưởng bất ngờ +{surpriseCoins:N0} Xu!";
                onStatsUpdated(CloneStats(stats));

                if (surpriseDismissNode != null)
                {
                    await _adb.TapAsync(serial, adbPath, surpriseDismissNode.CenterX, surpriseDismissNode.CenterY, true, ct);
                }
                else
                {
                    await _adb.TapAsync(serial, adbPath, screenW / 2, (int)(screenH * 0.605), true, ct);
                }

                await controller.DelayAsync(1400, ct, log);
                return result;
            }

            bool onRewardPage = dump.Nodes.Any(n =>
                n.Text.Contains("Xu hiện có", StringComparison.OrdinalIgnoreCase) ||
                n.Text.Contains("Xem Drama", StringComparison.OrdinalIgnoreCase) ||
                n.Text.Contains("Xem Live & Video", StringComparison.OrdinalIgnoreCase) ||
                n.Text.Contains("Điểm danh hàng ngày", StringComparison.OrdinalIgnoreCase));

            if (!onRewardPage)
            {
                var anyDismiss = FindDismissPopupNode(dump.Nodes, screenW, screenH);
                if (anyDismiss != null)
                {
                    log($"Đóng popup trên màn hình {modeTitle} ({anyDismiss.Text})...");
                    await _adb.TapAsync(serial, adbPath, anyDismiss.CenterX, anyDismiss.CenterY, true, ct);
                    await controller.DelayAsync(1000, ct, log);
                }
                else
                {
                    log($"Chưa mở được trang PHẦN THƯỞNG — tiếp tục xem {modeTitle}...");
                }
                return result;
            }

            // 1. Đọc số dư 'Xu hiện có' để đo chính xác lượng Xu tăng thêm
            int? balanceBeforeActions = ParseShopeeRewardBalance(dump.Nodes, screenH);
            if (balanceBeforeActions.HasValue)
            {
                if (previousBalance.HasValue && balanceBeforeActions.Value > previousBalance.Value)
                {
                    int watchGain = balanceBeforeActions.Value - previousBalance.Value;
                    stats.TotalCoinsClaimed += watchGain;
                    stats.StreamerClaimsCount++;
                    log($"✅ Cộng dồn Xu xem {modeTitle}: +{watchGain:N0} Xu (Số dư: {previousBalance.Value:N0} → {balanceBeforeActions.Value:N0} Xu).");
                    onStatsUpdated(CloneStats(stats));
                }
                else if (!previousBalance.HasValue)
                {
                    log($"💰 Số dư Xu hiện có đầu phiên: {balanceBeforeActions.Value:N0} Xu.");
                }
                result.CurrentBalance = balanceBeforeActions;
            }

            bool performedAnyClaim = false;

            // 2. Tự bấm Điểm danh hàng ngày (nếu bật và thấy nút 'Điểm danh' bên phải)
            if (autoCheckIn && !alreadyCheckedIn)
            {
                var checkInBtn = dump.Nodes.FirstOrDefault(n =>
                    n.HasValidBounds &&
                    n.CenterX > screenW * 0.55 &&
                    string.Equals(n.Text, "Điểm danh", StringComparison.OrdinalIgnoreCase));
                if (checkInBtn != null)
                {
                    log("📅 Phát hiện nút 'Điểm danh' hàng ngày — đang bấm nhận xu điểm danh...");
                    await _adb.TapAsync(serial, adbPath, checkInBtn.CenterX, checkInBtn.CenterY, true, ct);
                    performedAnyClaim = true;
                    result.CheckedInToday = true;
                    await controller.DelayAsync(2000, ct, log);

                    var afterCheckIn = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (afterCheckIn.Success)
                    {
                        var closeDlg = FindDismissPopupNode(afterCheckIn.Nodes, screenW, screenH);
                        if (closeDlg != null)
                        {
                            await _adb.TapAsync(serial, adbPath, closeDlg.CenterX, closeDlg.CenterY, true, ct);
                            await controller.DelayAsync(1000, ct, log);
                            afterCheckIn = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                        }
                        if (afterCheckIn.Success)
                            dump = afterCheckIn;
                    }
                }
                else if (dump.Nodes.Any(n => n.Text.Contains("Đã điểm danh", StringComparison.OrdinalIgnoreCase)))
                {
                    result.CheckedInToday = true;
                }
            }

            // 3. Tự bấm nhận các nút thưởng (TUYỆT ĐỐI không bấm vào 'Rút', 'Xem', 'Xem Ngay'!)
            if (autoClaimMilestones)
            {
                for (int claimRound = 0; claimRound < 4; claimRound++)
                {
                    var claimNode = dump.Nodes.FirstOrDefault(n =>
                        n.HasValidBounds &&
                        n.Top > screenH * 0.42 &&
                        n.Bottom < screenH * 0.85 &&
                        !string.Equals(n.Text, "Rút", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(n.Text, "Xem", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(n.Text, "Xem Ngay", StringComparison.OrdinalIgnoreCase) &&
                        (string.Equals(n.Text, "Nhận", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(n.Text, "Mở", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Nhận ngay", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Nhận thưởng", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Nhấn để nhận", StringComparison.OrdinalIgnoreCase) ||
                         n.Text.Contains("Bấm để nhận", StringComparison.OrdinalIgnoreCase)));

                    if (claimNode == null) break;

                    log($"🎁 Phát hiện nút thưởng {modeTitle} '{claimNode.Text}' — đang bấm nhận...");
                    await _adb.TapAsync(serial, adbPath, claimNode.CenterX, claimNode.CenterY, true, ct);
                    performedAnyClaim = true;
                    stats.DailyBoxClaimsCount++;
                    await controller.DelayAsync(2000, ct, log);

                    var afterClaim = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                    if (!afterClaim.Success) break;

                    var closeDlg = FindDismissPopupNode(afterClaim.Nodes, screenW, screenH);
                    if (closeDlg != null)
                    {
                        await _adb.TapAsync(serial, adbPath, closeDlg.CenterX, closeDlg.CenterY, true, ct);
                        await controller.DelayAsync(1000, ct, log);
                        afterClaim = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                        if (!afterClaim.Success) break;
                    }
                    dump = afterClaim;
                }
            }

            // 4. Đọc lại số dư sau khi bấm điểm danh / nhận rương
            if (performedAnyClaim)
            {
                int? balanceAfterActions = ParseShopeeRewardBalance(dump.Nodes, screenH);
                if (balanceAfterActions.HasValue && result.CurrentBalance.HasValue && balanceAfterActions.Value > result.CurrentBalance.Value)
                {
                    int bonus = balanceAfterActions.Value - result.CurrentBalance.Value;
                    stats.TotalCoinsClaimed += bonus;
                    stats.StreamerClaimsCount++;
                    log($"✅ Nhận thưởng thành công +{bonus:N0} Xu! (Số dư mới: {balanceAfterActions.Value:N0} Xu)");
                    onStatsUpdated(CloneStats(stats));
                    result.CurrentBalance = balanceAfterActions;
                }
            }

            // Kiểm tra xem mục nhiệm vụ chính ('Xem Drama' hoặc 'Xem Live & Video') đã báo Hoàn thành chưa
            string expectedSection = isVideoMode ? "Xem Live & Video" : "Xem Drama";
            var missionHeader = dump.Nodes.FirstOrDefault(n =>
                n.Top > screenH * 0.45 &&
                n.Text.Contains(expectedSection, StringComparison.OrdinalIgnoreCase));
            if (missionHeader != null)
            {
                result.AllMilestonesDone = dump.Nodes.Any(n =>
                    n.HasValidBounds &&
                    Math.Abs(n.Top - missionHeader.Top) <= 120 &&
                    n.CenterX > screenW * 0.55 &&
                    (n.Text.Contains("Hoàn thành", StringComparison.OrdinalIgnoreCase) ||
                     n.Text.Contains("Đã nhận hết", StringComparison.OrdinalIgnoreCase)));
            }

            // 5. Quay lại luồng phát (ưu tiên nút 'Xem' / 'Xem Ngay', dự phòng Back)
            var watchBtn = dump.Nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                n.CenterX > screenW * 0.55 &&
                n.Top > screenH * 0.45 &&
                n.Bottom < screenH * 0.72 &&
                (string.Equals(n.Text, "Xem", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Xem Ngay", StringComparison.OrdinalIgnoreCase)));
            if (watchBtn != null && !result.AllMilestonesDone)
            {
                await _adb.TapAsync(serial, adbPath, watchBtn.CenterX, watchBtn.CenterY, true, ct);
            }
            else
            {
                await _adb.KeyEventAsync(serial, adbPath, 4, ct);
            }

            await controller.DelayAsync(1800, ct, log);
            return result;
        }

        private async Task SwitchToNewDramaSeriesAsync(
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            Action<string> log,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            await _adb.KeyEventAsync(serial, adbPath, 4, ct); // Back về sảnh Drama
            await controller.DelayAsync(1800, ct, log);
            // Cuộn ngang dải Đề xuất sang bộ phim khác
            await _adb.SwipeAsync(serial, adbPath, (int)(screenW * 0.80), (int)(screenH * 0.22), (int)(screenW * 0.20), (int)(screenH * 0.22), 350, ct);
            await controller.DelayAsync(1000, ct, log);
            await NavigateToShopeeDramaAsync(serial, adbPath, screenW, screenH, log, ct);
        }

        /// <summary>
        /// Tạo dấu vân tay ảnh 16×16 điểm độ sáng vùng trung tâm video ([20%..80% W, 26%..72% H]) để phát hiện đứng hình cực nhanh (<0.5ms).
        /// </summary>
        private static byte[]? ComputeVideoCenterSignature(byte[] pngBytes)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                using var bmp = new Bitmap(ms);
                int w = bmp.Width;
                int h = bmp.Height;
                if (w < 200 || h < 400) return null;

                const int grid = 16;
                var sig = new byte[grid * grid];
                double startX = w * 0.20;
                double spanX = w * 0.60;
                double startY = h * 0.26;
                double spanY = h * 0.46;

                int idx = 0;
                for (int gy = 0; gy < grid; gy++)
                {
                    int py = Math.Clamp((int)(startY + (gy + 0.5) * spanY / grid), 0, h - 1);
                    for (int gx = 0; gx < grid; gx++)
                    {
                        int px = Math.Clamp((int)(startX + (gx + 0.5) * spanX / grid), 0, w - 1);
                        Color c = bmp.GetPixel(px, py);
                        sig[idx++] = (byte)((c.R * 30 + c.G * 59 + c.B * 11) / 100);
                    }
                }

                return sig;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsVideoFrameFrozen(byte[] prevSig, byte[] currSig)
        {
            if (prevSig.Length != currSig.Length || prevSig.Length == 0) return false;
            int totalDiff = 0;
            int unchangedPixels = 0;
            for (int i = 0; i < prevSig.Length; i++)
            {
                int d = Math.Abs(prevSig[i] - currSig[i]);
                totalDiff += d;
                if (d <= 3) unchangedPixels++;
            }

            double avgDiff = totalDiff / (double)prevSig.Length;
            double sameRatio = unchangedPixels / (double)prevSig.Length;
            return avgDiff < 2.2 && sameRatio >= 0.94;
        }

        private readonly record struct RewardBoxVisualState(
            bool IsRewardBoxVisible,
            bool IsSurpriseChestReady,
            bool IsFullWhiteStatic,
            double CapsuleWhiteRatio);

        /// <summary>
        /// Phân tích cực nhanh (<1ms) vùng khung thông báo nhận xu mỗi phút ở góc trên phải
        /// (gồm 2 dải: tiêu đề đỏ/cam 'Xem 1 phút nhận' [71%..95.5% W, 12.6%..14.6% H] và viên thuốc 'XX Xu' / '🎁 Bất ngờ' [72%..95.5% W, 14.9%..17.3% H])
        /// từ ảnh chụp màn hình để phát hiện:
        /// 1. Khung thông báo nhận xu mỗi phút còn hiển thị hay đã biến mất (hết xu hôm nay)
        /// 2. Khoảnh khắc "Bấm để nhận | 🎁 Bất ngờ" xuất hiện ngẫu nhiên
        /// 3. Tỉ lệ đầy của thanh trắng đếm giờ nhận xu trong viên thuốc
        /// </summary>
        private static RewardBoxVisualState InspectFeedRewardBoxPixels(byte[] pngBytes)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                using var bmp = new Bitmap(ms);
                int w = bmp.Width;
                int h = bmp.Height;
                if (w < 200 || h < 400) return default;

                // Dải 1: Tiêu đề đỏ/cam 'Xem 1 phút nhận' / 'Bấm để nhận' ([71%..95.5% W, 12.6%..14.6% H])
                // Thực đo trên thiết bị thật: ~69–71% pixel đỏ/cam khi khung hiển thị, ~0% khi đã hết xu biến mất.
                int hx1 = (int)(w * 0.71);
                int hx2 = Math.Min(w - 1, (int)(w * 0.955));
                int hy1 = (int)(h * 0.126);
                int hy2 = Math.Min(h - 1, (int)(h * 0.146));
                int headerTotal = 0;
                int headerWarm = 0;
                for (int y = hy1; y < hy2; y += 2)
                {
                    for (int x = hx1; x < hx2; x += 2)
                    {
                        Color c = bmp.GetPixel(x, y);
                        headerTotal++;
                        if (c.R > 205 && c.G < 160 && c.B < 135)
                            headerWarm++;
                    }
                }

                double warmHeaderRatio = headerTotal > 0 ? headerWarm / (double)headerTotal : 0;

                // Dải 2: Viên thuốc phía dưới ([72%..95.5% W, 14.9%..17.3% H])
                int x1 = (int)(w * 0.72);
                int x2 = Math.Min(w - 1, (int)(w * 0.955));
                int y1 = (int)(h * 0.149);
                int y2 = Math.Min(h - 1, (int)(h * 0.173));
                int rightSplitX = (int)(w * 0.90);

                int total = 0;
                int white = 0;
                int peachOrange = 0;
                int rightTotal = 0;
                int rightWhite = 0;
                int red = 0;
                int yellow = 0;

                // Quét bước 2px để cực nhẹ CPU (<0.5ms) mà vẫn giữ nguyên độ chính xác tỉ lệ
                for (int y = y1; y < y2; y += 2)
                {
                    for (int x = x1; x < x2; x += 2)
                    {
                        Color c = bmp.GetPixel(x, y);
                        total++;
                        bool isWhite = c.R > 240 && c.G > 235 && c.B > 225;
                        if (isWhite) white++;
                        else if (c.R > 220 && c.G > 110 && c.G < 225 && c.B > 70 && c.B < 195) peachOrange++;

                        if (x >= rightSplitX)
                        {
                            rightTotal++;
                            if (isWhite) rightWhite++;
                        }

                        if (c.R > 200 && c.G < 85 && c.B < 95)
                            red++;
                        else if (c.R > 235 && c.G > 180 && c.B < 70)
                            yellow++;
                    }
                }

                if (total <= 0 || rightTotal <= 0) return default;

                double whiteRatio = white / (double)total;
                double peachRatio = peachOrange / (double)total;
                double rightWhiteRatio = rightWhite / (double)rightTotal;
                double redRatio = red / (double)total;
                double yellowRatio = yellow / (double)total;

                // Khung nhận xu mỗi phút đang hiển thị khi ĐỒNG THỜI có dải tiêu đề đỏ/cam phía trên VÀ viên thuốc chứa xu vàng/rương đỏ phía dưới
                bool hasCapsule = (whiteRatio + peachRatio) >= 0.45 && (yellowRatio >= 0.015 || redRatio >= 0.003);
                bool isBoxVisible = warmHeaderRatio >= 0.35 && hasCapsule;

                // Khi có 🎁 Bất ngờ: thanh trắng phủ kín bên phải (~96%), rương đỏ (~1.0% vs 0%), không còn xu vàng (~0.07% vs 4.3%)
                bool isSurpriseChest = isBoxVisible && rightWhiteRatio >= 0.68 && whiteRatio >= 0.40 && redRatio >= 0.0035 && yellowRatio < 0.02;

                // Dự phòng: trường hợp mốc thưởng là đồng xu vàng nhưng đã đầy trắng 100% và đứng chờ bấm
                bool isFullWhiteCoin = isBoxVisible && !isSurpriseChest && rightWhiteRatio >= 0.90 && whiteRatio >= 0.50 && yellowRatio >= 0.02;

                return new RewardBoxVisualState(isBoxVisible, isSurpriseChest, isFullWhiteCoin, whiteRatio);
            }
            catch
            {
                return default;
            }
        }

        private readonly record struct DramaProgressBarReading(double ProgressRatio, int BarY);

        /// <summary>
        /// Tự động dò tìm động vị trí thanh progress thời gian video màu trắng trên toàn bộ dải dưới màn hình
        /// (78%..99.2% H — tự thích nghi mọi tỷ lệ màn hình, thanh điều hướng, hoặc khi Shopee đẩy thanh progress lên/xuống theo thẻ sản phẩm/chú thích).
        /// Kiểm tra độ mảnh theo chiều dọc (tương phản rõ với vùng trên & dưới thanh) và độ trung tính màu trắng để không nhận nhầm cảnh sáng hay phụ đề.
        /// Trả về (ProgressRatio [0..1], BarY) hoặc null nếu không tìm thấy thanh progress rõ ràng.
        /// </summary>
        private static DramaProgressBarReading? MeasureDramaVideoProgressBar(byte[] pngBytes, int? preferredBarY = null)
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                using var bmp = new Bitmap(ms);
                int w = bmp.Width;
                int h = bmp.Height;
                if (w < 200 || h < 400) return null;

                int contrastOffsetY = Math.Clamp((int)(h * 0.0055), 5, 12);
                int yStart = Math.Clamp((int)(h * 0.78), contrastOffsetY + 1, h - 8);
                int yEnd = Math.Clamp((int)(h * 0.992), yStart + 1, h - 3);

                int roiTop = Math.Max(0, yStart - contrastOffsetY);
                int roiBottom = h - 1;
                int roiHeight = roiBottom - roiTop + 1;

                var rect = new Rectangle(0, roiTop, w, roiHeight);
                var bmpData = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                int stride = Math.Abs(bmpData.Stride);
                byte[] buf = new byte[stride * roiHeight];
                try
                {
                    Marshal.Copy(bmpData.Scan0, buf, 0, buf.Length);
                }
                finally
                {
                    bmp.UnlockBits(bmpData);
                }

                int maxStartX = Math.Max(14, (int)(w * 0.08));
                int minBarLen = Math.Max(6, (int)(w * 0.008));

                double bestScore = -1;
                int bestY = -1;
                int bestStartX = 0;
                int bestEndX = 0;

                for (int y = yStart; y <= yEnd; y++)
                {
                    int rowOff = (y - roiTop) * stride;
                    int runStartX = -1;
                    int runEndX = -1;
                    int nonWhiteStreak = 0;

                    for (int x = 0; x < w; x += 2)
                    {
                        int p = rowOff + x * 4;
                        byte b = buf[p];
                        byte g = buf[p + 1];
                        byte r = buf[p + 2];

                        int maxC = r >= g ? (r >= b ? r : b) : (g >= b ? g : b);
                        int minC = r <= g ? (r <= b ? r : b) : (g <= b ? g : b);
                        bool isNeutralWhite = r >= 180 && g >= 180 && b >= 180 && (maxC - minC) <= 40;

                        if (isNeutralWhite)
                        {
                            if (runStartX < 0)
                            {
                                if (x > maxStartX) break;
                                runStartX = x;
                            }
                            runEndX = x;
                            nonWhiteStreak = 0;
                        }
                        else
                        {
                            if (runStartX < 0)
                            {
                                if (x > maxStartX) break;
                            }
                            else
                            {
                                nonWhiteStreak++;
                                if (nonWhiteStreak >= 3) break;
                            }
                        }
                    }

                    if (runStartX < 0) continue;
                    int runLen = runEndX - runStartX;
                    if (runLen < minBarLen) continue;

                    // Kiểm tra độ mảnh theo chiều dọc: vùng phía trên (y - contrastOffsetY) và phía dưới (y + contrastOffsetY) phải tối hơn thanh trắng
                    int aboveY = y - contrastOffsetY;
                    int belowY = Math.Min(roiBottom, y + contrastOffsetY);
                    bool hasBelowRoom = (belowY - y) >= 3;

                    int aboveRowOff = (aboveY - roiTop) * stride;
                    int belowRowOff = (belowY - roiTop) * stride;

                    int sampleStep = Math.Max(2, runLen / 20);
                    int samples = 0;
                    int aboveContrast = 0;
                    int belowContrast = 0;
                    int belowLumaSum = 0;

                    for (int sx = runStartX; sx <= runEndX; sx += sampleStep)
                    {
                        int pC = rowOff + sx * 4;
                        int lumaC = (buf[pC + 2] * 30 + buf[pC + 1] * 59 + buf[pC] * 11) / 100;

                        int pA = aboveRowOff + sx * 4;
                        int lumaA = (buf[pA + 2] * 30 + buf[pA + 1] * 59 + buf[pA] * 11) / 100;

                        int pB = belowRowOff + sx * 4;
                        int lumaB = (buf[pB + 2] * 30 + buf[pB + 1] * 59 + buf[pB] * 11) / 100;

                        samples++;
                        if (lumaC - lumaA >= 28) aboveContrast++;
                        if (lumaC - lumaB >= 28) belowContrast++;
                        belowLumaSum += lumaB;
                    }

                    if (samples <= 0) continue;
                    double aboveRatio = aboveContrast / (double)samples;
                    double belowRatio = hasBelowRoom ? (belowContrast / (double)samples) : 1.0;
                    double avgBelowLuma = belowLumaSum / (double)samples;

                    if (hasBelowRoom)
                    {
                        if (aboveRatio < 0.55 || belowRatio < 0.55) continue;
                    }
                    else
                    {
                        if (aboveRatio < 0.65) continue;
                    }

                    double score = (aboveRatio + belowRatio) * 40.0;
                    score += runStartX <= 8 ? 25.0 : Math.Max(0.0, 18.0 - runStartX * 0.3);
                    score += Math.Max(0.0, (180.0 - avgBelowLuma) / 180.0) * 20.0;
                    score += Math.Min(15.0, (runLen / (double)w) * 15.0);
                    if (preferredBarY.HasValue && Math.Abs(y - preferredBarY.Value) <= contrastOffsetY)
                        score += 18.0;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestY = y;
                        bestStartX = runStartX;
                        bestEndX = runEndX;
                    }
                }

                if (bestY < 0) return null;

                double effectiveTrackWidth = Math.Max(1.0, w - 2.0 * bestStartX);
                double ratio = Math.Clamp((bestEndX - bestStartX) / effectiveTrackWidth, 0.0, 1.0);
                return new DramaProgressBarReading(ratio, bestY);
            }
            catch
            {
                return null;
            }
        }

        private static (bool IsPopup, int CoinsWon, AndroidUiNode? DismissNode) TryParseSurpriseRewardPopup(
            List<AndroidUiNode> nodes,
            int screenW,
            int screenH)
        {
            // Nếu đang ở trang danh sách PHẦN THƯỞNG (có 'Xu hiện có' hoặc 'Điểm danh hàng ngày') thì TUYỆT ĐỐI không nhận nhầm là popup nhận rương!
            bool isRewardOverviewPage = nodes.Any(n =>
                !string.IsNullOrWhiteSpace(n.Text) &&
                (n.Text.Contains("Xu hiện có", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Điểm danh hàng ngày", StringComparison.OrdinalIgnoreCase)));
            if (isRewardOverviewPage)
                return (false, 0, null);

            var titleNode = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                !string.IsNullOrWhiteSpace(n.Text) &&
                (n.Text.Contains("Chúc mừng bạn nhận thưởng", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Chúc mừng nhận thưởng", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Chúc mừng bạn đã nhận", StringComparison.OrdinalIgnoreCase)));

            if (titleNode == null)
                return (false, 0, null);

            // Số Xu thưởng nằm ở vùng trung tâm phía dưới tiêu đề (vd [347,624][455,707] text="150" hoặc "150 Xu")
            var coinNode = nodes
                .Where(n =>
                    n.HasValidBounds &&
                    !string.IsNullOrWhiteSpace(n.Text) &&
                    n.Top >= titleNode.Bottom &&
                    n.Bottom <= (int)(screenH * 0.70) &&
                    Regex.IsMatch(n.Text.Trim(), @"^\+?\d[\d\.,]*(\s*Xu)?$", RegexOptions.IgnoreCase))
                .OrderByDescending(n => n.Height)
                .FirstOrDefault();

            int coins = coinNode != null ? ExtractCoinNumber(coinNode.Text) : 0;

            var dismissNode = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                n.Top > titleNode.Bottom &&
                (string.Equals(n.Text, "Đã hiểu", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Nhận ngay", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Nhận", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "OK", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Đóng", StringComparison.OrdinalIgnoreCase)))
                ?? FindDismissPopupNode(nodes, screenW, screenH);

            return (true, coins, dismissNode);
        }

        private static int? ParseShopeeRewardBalance(List<AndroidUiNode> nodes, int screenH)
        {
            var labelNode = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                n.Text.Contains("Xu hiện có", StringComparison.OrdinalIgnoreCase));
            if (labelNode == null) return null;

            var valueNode = nodes
                .Where(n =>
                    n.HasValidBounds &&
                    !string.IsNullOrWhiteSpace(n.Text) &&
                    n.Top >= labelNode.Bottom - 8 &&
                    n.Top <= labelNode.Bottom + (int)(screenH * 0.08) &&
                    Math.Abs(n.Left - labelNode.Left) <= 120 &&
                    Regex.IsMatch(n.Text.Trim(), @"^\d[\d\.,]*$"))
                .OrderBy(n => n.Top)
                .FirstOrDefault();

            if (valueNode == null) return null;
            int val = ExtractCoinNumber(valueNode.Text);
            return val >= 0 ? val : null;
        }

        /// <summary>
        /// Đọc cảm biến pin & nhiệt độ trên thiết bị thật; nếu vượt ngưỡng bảo vệ (xác nhận 2 lần chống nhiễu)
        /// sẽ tắt hẳn app Shopee, dọn nền, tắt màn hình và yêu cầu dừng phiên bào xu ngay lập tức.
        /// </summary>
        private async Task<bool> CheckAndTriggerDeviceProtectionAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            CancellationToken ct)
        {
            var bat = await _adb.GetBatteryInfoAsync(serial, adbPath, ct);
            if (!bat.IsValid) return false;

            stats.BatteryInfo = bat;
            onStatsUpdated(CloneStats(stats));

            if (!config.EnableDeviceProtection) return false;

            string? reason = EvaluateProtectionTrigger(config, bat);
            if (string.IsNullOrWhiteSpace(reason)) return false;

            // Đọc xác nhận lần 2 sau 2.5 giây để tránh nhiễu cảm biến tức thời
            log($"⚠ Cảnh báo sức khỏe thiết bị: {reason} — đang kiểm tra xác nhận lại sau 2.5s...");
            await Task.Delay(2500, ct);

            var batConfirm = await _adb.GetBatteryInfoAsync(serial, adbPath, ct);
            if (batConfirm.IsValid)
            {
                stats.BatteryInfo = batConfirm;
                onStatsUpdated(CloneStats(stats));
                reason = EvaluateProtectionTrigger(config, batConfirm);
            }

            if (string.IsNullOrWhiteSpace(reason))
            {
                log($"✓ Nhiệt độ/pin đã ổn định trở lại ({stats.BatteryInfo.ShortBadgeText}) — tiếp tục chạy.");
                return false;
            }

            log($"🛡️ KÍCH HOẠT BẢO VỆ THIẾT BỊ: {reason}");
            stats.StoppedByProtection = true;
            stats.ProtectionReason = reason;
            stats.CurrentStatus = $"🛡️ Đã dừng bảo vệ máy ({reason})";
            onStatsUpdated(CloneStats(stats));

            if (config.CloseAppsAndSleepOnProtect)
            {
                await _adb.RestDeviceForProtectionAsync(serial, adbPath, log, ct);
            }

            log("🛡️ Đã dừng toàn bộ tác vụ để thiết bị được nghỉ ngơi hạ nhiệt / hồi pin.");
            return true;
        }

        private static string? EvaluateProtectionTrigger(ShopeeLiveConfig config, AndroidBatteryInfo bat)
        {
            if (bat.IsOverheatHealth)
                return $"Android báo quá nhiệt (OVERHEAT, {bat.TemperatureCelsius:0.0}°C)";

            if (config.MaxTemperatureCelsius > 0 && bat.TemperatureCelsius >= config.MaxTemperatureCelsius)
                return $"Nhiệt độ máy quá cao: {bat.TemperatureCelsius:0.0}°C ≥ ngưỡng {config.MaxTemperatureCelsius:0.0}°C";

            if (config.MinBatteryPercent > 0 && bat.BatteryPercent <= config.MinBatteryPercent)
                return $"Pin quá yếu: {bat.BatteryPercent}% ≤ ngưỡng {config.MinBatteryPercent}%";

            return null;
        }

        /// <summary>
        /// Sau khi vừa nhận xu xong, một số phòng Shopee Live ẩn hộp xu khoảng 15–20 giây rồi mới hiện lại mốc kế tiếp.
        /// Hàm này giữ nguyên trong phòng và kiểm tra lại liên tục tối đa WaitNextBoxSeconds giây trước khi kết luận hết xu.
        /// </summary>
        private async Task<(RoomCoinAnalysis? ReappearedRoom, bool ReappearedFast, bool HitDailyLimit)> WaitForNextCoinBoxAfterClaimAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            string anchorName,
            ShopeeLiveStats stats,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            int waitLimitSec = Math.Max(5, config.WaitNextBoxSeconds);
            log($"⏳ Hộp xu tạm ẩn sau khi nhận — ở lại '{anchorName}' chờ tối đa {waitLimitSec}s xem có hiện mốc mới không...");

            var startedUtc = DateTime.UtcNow;
            while (!ct.IsCancellationRequested)
            {
                await controller.WaitIfPausedAsync(ct, log);

                int elapsedSec = (int)(DateTime.UtcNow - startedUtc).TotalSeconds;
                if (elapsedSec >= waitLimitSec)
                    break;

                stats.CurrentStatus = $"Chờ hộp xu mới hiện lại ({elapsedSec}/{waitLimitSec}s)...";
                onStatsUpdated(CloneStats(stats));
                ReportMainProgress(controller, config, stats);

                int stepMs = Math.Min(2500, Math.Max(500, (waitLimitSec - elapsedSec) * 1000));
                await controller.DelayAsync(stepMs, ct, log);

                var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                if (dump.Success)
                {
                    string? limitMsg = FindDailyLimitNotice(dump.Nodes);
                    if (!string.IsNullOrWhiteSpace(limitMsg))
                    {
                        log($"🛑 Phát hiện thông báo chạm giới hạn Xu ngày: \"{limitMsg}\" → Tự động dừng phiên!");
                        stats.CurrentStatus = "Đã đạt giới hạn Xu hôm nay";
                        onStatsUpdated(CloneStats(stats));
                        return (null, false, true);
                    }

                    var analyzed = AnalyzeLiveScreen(dump.Nodes, screenW, screenH);
                    if (analyzed.IsLiveEnded)
                    {
                        log($"Phòng '{anchorName}' vừa kết thúc live trong lúc chờ hồi hộp xu.");
                        return (analyzed, false, false);
                    }

                    if (analyzed.HasStreamerCoinBox)
                    {
                        int tookSec = Math.Max(1, (int)(DateTime.UtcNow - startedUtc).TotalSeconds);
                        if (analyzed.StreamerExhausted)
                        {
                            log($"Hộp xu hiện lại báo đã hết xu ({analyzed.StreamerTopText}) sau {tookSec}s.");
                        }
                        else
                        {
                            log($"✓ Hộp xu mới đã hiện lại sau {tookSec}s: {analyzed.StreamerCoinText} ({analyzed.StreamerTopText})!");
                        }
                        return (analyzed, false, false);
                    }
                }
                else if (dump.IsIdleTimeout)
                {
                    var fastTop = await _adb.GetTopActivitySnapshotAsync(serial, adbPath, ct);
                    if (!fastTop.IsShopeeForeground || !fastTop.IsInLivePlayer)
                        break;

                    if (fastTop.HasVisibleStreamerCoinBox)
                    {
                        int tookSec = Math.Max(1, (int)(DateTime.UtcNow - startedUtc).TotalSeconds);
                        log($"✓ Phát hiện hộp xu mới đã hiện lại sau {tookSec}s (qua dumpsys nhanh)!");
                        return (null, true, false);
                    }
                }
            }

            return (null, false, false);
        }

        private void RegisterStreamerClaim(
            ShopeeLiveStats stats,
            int claimAmount,
            ref int claimsInCurrentRoom,
            ref DateTime currentTierStartUtc,
            RoomCoinAnalysis? afterRoom,
            Action<string> log,
            Action<ShopeeLiveStats> onStatsUpdated)
        {
            claimsInCurrentRoom++;
            stats.StreamerClaimsCount++;
            if (claimAmount > 0)
                stats.TotalCoinsClaimed += claimAmount;
            currentTierStartUtc = DateTime.UtcNow;

            string nextInfo = afterRoom != null && afterRoom.HasStreamerCoinBox
                ? $" | Mốc tiếp: {afterRoom.StreamerCoinText} ({afterRoom.StreamerTopText})"
                : string.Empty;
            log($"✅ ĐÃ NHẬN +{claimAmount} Xu! (Tổng phiên: {stats.TotalCoinsClaimed} Xu / {stats.StreamerClaimsCount} lần){nextInfo}");

            stats.CurrentStatus = $"Vừa nhận +{claimAmount} Xu!";
            onStatsUpdated(CloneStats(stats));
        }

        private async Task<bool> SwitchToNextCoinRoomAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            AndroidUiNode? exploreNode,
            Action<string> log,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            PruneOldVisitedShops(config.AvoidRevisitRoomMinutes);

            if (string.Equals(config.DiscoveryMode, "explore", StringComparison.OrdinalIgnoreCase))
            {
                bool picked = await TryPickCoinRoomFromExploreAsync(
                    config, serial, adbPath, screenW, screenH, exploreNode, log, controller, ct);
                if (picked)
                    return true;

                log("Không chọn được thẻ mới trong 'Khám phá' → chuyển dự phòng bằng cách vuốt lên phòng kế tiếp.");
            }

            // Vuốt lên sang phòng livestream tiếp theo
            await _adb.SwipeAsync(
                serial,
                adbPath,
                screenW / 2,
                (int)(screenH * 0.76),
                screenW / 2,
                (int)(screenH * 0.22),
                320,
                ct);
            await controller.DelayAsync(2400, ct, log);
            return true;
        }

        private async Task<bool> TryPickCoinRoomFromExploreAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            int screenW,
            int screenH,
            AndroidUiNode? exploreNode,
            Action<string> log,
            TaskExecutionController controller,
            CancellationToken ct)
        {
            int tapX = exploreNode != null && exploreNode.HasValidBounds
                ? exploreNode.CenterX
                : (int)(screenW * 0.89);
            int tapY = exploreNode != null && exploreNode.HasValidBounds
                ? exploreNode.CenterY
                : (int)(screenH * 0.156);

            log("Mở ngăn 'Khám phá' để tìm phòng livestream có thưởng Xu...");
            await _adb.TapAsync(serial, adbPath, tapX, tapY, true, ct);
            await controller.DelayAsync(2000, ct, log);

            for (int scrollAttempt = 0; scrollAttempt < 4; scrollAttempt++)
            {
                ct.ThrowIfCancellationRequested();
                await controller.WaitIfPausedAsync(ct, log);

                var dump = await _adb.DumpUiHierarchyAsync(serial, adbPath, ct);
                if (!dump.Success)
                {
                    await controller.DelayAsync(800, ct, log);
                    continue;
                }

                // Kiểm tra xem ngăn Khám phá có đang mở không (nếu vẫn thấy tv_anchor_name chiếm chính và không thấy các thẻ Live)
                var cards = ParseExploreCoinCards(dump.Nodes, screenW, screenH);
                if (cards.Count > 0)
                {
                    // Lọc các shop chưa bào gần đây & đạt mức Xu tối thiểu, ưu tiên nhiều Xu nhất
                    var candidates = cards
                        .Where(c => string.IsNullOrWhiteSpace(c.ShopName) || !_recentlyVisitedShops.ContainsKey(c.ShopName))
                        .Where(c => config.MinCoinReward <= 0 || c.CoinAmount >= config.MinCoinReward)
                        .OrderByDescending(c => c.CoinAmount)
                        .ToList();

                    // Nếu lọc gắt quá không còn phòng nào thì nới lỏng bỏ qua bộ lọc MinCoinReward trước
                    if (candidates.Count == 0 && scrollAttempt >= 2)
                    {
                        candidates = cards
                            .Where(c => string.IsNullOrWhiteSpace(c.ShopName) || !_recentlyVisitedShops.ContainsKey(c.ShopName))
                            .OrderByDescending(c => c.CoinAmount)
                            .ToList();
                    }

                    if (candidates.Count > 0)
                    {
                        var best = candidates[0];
                        log($"🎯 Tìm thấy phòng có thưởng Xu: '{(string.IsNullOrWhiteSpace(best.ShopName) ? "Shop Live" : best.ShopName)}' ({best.BadgeText}) — đang vào phòng...");
                        await _adb.TapAsync(serial, adbPath, best.TapX, best.TapY, true, ct);
                        await controller.DelayAsync(2800, ct, log);
                        return true;
                    }
                }

                // Cuộn xuống trong ngăn Khám phá để tìm thêm phòng có Xu
                if (scrollAttempt < 3)
                {
                    await _adb.SwipeAsync(
                        serial,
                        adbPath,
                        (int)(screenW * 0.56),
                        (int)(screenH * 0.78),
                        (int)(screenW * 0.56),
                        (int)(screenH * 0.25),
                        380,
                        ct);
                    await controller.DelayAsync(1500, ct, log);
                }
            }

            // Đóng ngăn Khám phá nếu không tìm thấy phòng phù hợp
            await _adb.KeyEventAsync(serial, adbPath, 4, ct); // KEYCODE_BACK
            await controller.DelayAsync(1000, ct, log);
            return false;
        }

        private static List<ExploreCoinCard> ParseExploreCoinCards(List<AndroidUiNode> nodes, int screenW, int screenH)
        {
            var result = new List<ExploreCoinCard>();
            int midX = screenW / 2;

            // Trên màn hình Khám phá, mỗi thẻ có xu có badge "Lên đến 9900+", "Lên đến 3000", "Lên đến 1800", hoặc "200 Xu"
            var badgeNodes = nodes.Where(n =>
                n.HasValidBounds &&
                !string.IsNullOrWhiteSpace(n.Text) &&
                n.Top >= 20 &&
                n.Bottom <= screenH - 120 &&
                (n.Text.Contains("Lên đến", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Up to", StringComparison.OrdinalIgnoreCase) ||
                 Regex.IsMatch(n.Text, @"^\d[\d\.,]*\s*Xu$", RegexOptions.IgnoreCase)))
                .ToList();

            foreach (var badge in badgeNodes)
            {
                int coinAmount = ExtractCoinNumber(badge.Text);
                if (coinAmount <= 0) continue;

                bool isRightCol = badge.CenterX >= midX;
                // Tên shop trên cùng cột, nằm phía dưới badge từ ~250px đến ~460px (tỉ lệ theo chiều cao màn hình)
                int minShopY = badge.Bottom + (int)(screenH * 0.18);
                int maxShopY = badge.Bottom + (int)(screenH * 0.34);

                var nearbyTexts = nodes
                    .Where(n =>
                        n.HasValidBounds &&
                        !string.IsNullOrWhiteSpace(n.Text) &&
                        (isRightCol ? n.CenterX >= midX : n.CenterX < midX) &&
                        n.Top >= minShopY &&
                        n.Bottom <= maxShopY &&
                        !n.Text.Contains("Giá chỉ có trên Live", StringComparison.OrdinalIgnoreCase) &&
                        !n.Text.Contains("Shop bạn theo dõi", StringComparison.OrdinalIgnoreCase) &&
                        !n.Text.Contains("Lên đến", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(n => n.Top)
                    .ToList();

                string shopName = nearbyTexts.FirstOrDefault()?.Text ?? string.Empty;

                // Tọa độ bấm an toàn nằm giữa ảnh thumbnail của thẻ livestream
                int tapX = isRightCol ? (int)(screenW * 0.74) : (int)(screenW * 0.32);
                int tapY = Math.Clamp(badge.Bottom + (int)(screenH * 0.13), 80, screenH - 100);

                result.Add(new ExploreCoinCard
                {
                    CoinAmount = coinAmount,
                    BadgeText = badge.Text,
                    ShopName = shopName,
                    TapX = tapX,
                    TapY = tapY
                });
            }

            return result;
        }

        private static RoomCoinAnalysis AnalyzeLiveScreen(List<AndroidUiNode> nodes, int screenW, int screenH)
        {
            var res = new RoomCoinAnalysis();

            var anchorNode = nodes.FirstOrDefault(n => n.IdEndsWith(":id/tv_anchor_name") && !string.IsNullOrWhiteSpace(n.Text));
            if (anchorNode != null)
            {
                res.AnchorName = anchorNode.Text;
                res.IsInLivePlayer = true;
            }

            var exploreNode = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                (n.IdEndsWith(":id/explore_text") ||
                 (string.Equals(n.Text, "Khám phá", StringComparison.OrdinalIgnoreCase) && n.Top < screenH * 0.25)));
            if (exploreNode != null)
            {
                res.HasExploreButton = true;
                res.ExploreNode = exploreNode;
                res.IsInLivePlayer = true;
            }

            res.LikeButtonNode = nodes.FirstOrDefault(n => n.IdEndsWith(":id/tv_likes") && n.HasValidBounds);

            // Kiểm tra phiên live kết thúc
            res.IsLiveEnded = nodes.Any(n =>
                !string.IsNullOrWhiteSpace(n.Text) &&
                (n.Text.Contains("Phiên live đã kết thúc", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Live đã kết thúc", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("đã kết thúc phát trực tiếp", StringComparison.OrdinalIgnoreCase) ||
                 n.Text.Contains("Livestream đã kết thúc", StringComparison.OrdinalIgnoreCase)));

            // ====== 1. HỘP XU STREAMER (MÀU XANH: box_view_coin_streamer_v2) ======
            var streamerBox = nodes.FirstOrDefault(n => n.IdEndsWith(":id/box_view_coin_streamer_v2") && n.HasValidBounds);
            var topTextNode = nodes.FirstOrDefault(n => n.IdEndsWith(":id/tv_top_text") && n.HasValidBounds);
            var coinCountNode = nodes.FirstOrDefault(n => n.IdEndsWith(":id/tv_coin_count") && n.HasValidBounds);
            var capsuleNode = nodes.FirstOrDefault(n => n.IdEndsWith(":id/layout_coin_capsule") && n.HasValidBounds);

            if (streamerBox != null || topTextNode != null || coinCountNode != null)
            {
                res.IsInLivePlayer = true;
                res.HasStreamerCoinBox = true;
                res.StreamerTopText = topTextNode?.Text ?? string.Empty;
                res.StreamerCoinText = coinCountNode?.Text ?? string.Empty;
                res.StreamerCoinValue = ExtractCoinNumber(res.StreamerCoinText);
                res.StreamerTapNode = capsuleNode ?? streamerBox ?? coinCountNode ?? topTextNode;
                res.StreamerWaitSeconds = ParseWaitSeconds(res.StreamerTopText);
                res.StreamerExhausted = IsExhaustedText(res.StreamerTopText) || IsExhaustedText(res.StreamerCoinText);
                res.StreamerReadyToClaim = !res.StreamerExhausted &&
                                           (IsClaimableText(res.StreamerTopText) || IsClaimableText(res.StreamerCoinText));
            }

            // ====== 2. HỘP THƯỞNG XEM LIVE HÀNG NGÀY (MÀU CAM: rn_controller BÊN TRONG box_view_reward_container_v2) ======
            // Lưu ý: Shopee có 1 rn_controller toàn màn hình [0,0][W,H] đứng trước trong cây XML — BẮT BUỘC phải lọc đúng rn_controller nằm gọn trong box_view_reward_container_v2!
            var rewardContainer = nodes.FirstOrDefault(n => n.IdEndsWith(":id/box_view_reward_container_v2") && n.HasValidBounds);
            var rnController = rewardContainer == null
                ? null
                : nodes.FirstOrDefault(n =>
                    n.IdEndsWith(":id/rn_controller") &&
                    n.HasValidBounds &&
                    n.Width < screenW / 2 &&
                    n.Height < screenH / 3 &&
                    rewardContainer.ContainsBounds(n));

            if (rnController != null)
            {
                res.IsInLivePlayer = true;
                int maxDailyBottom = streamerBox != null ? streamerBox.Top + 4 : rnController.Bottom;
                var rnTexts = nodes
                    .Where(n =>
                        n.HasValidBounds &&
                        !string.IsNullOrWhiteSpace(n.Text) &&
                        rnController.ContainsBounds(n) &&
                        n.Bottom <= maxDailyBottom &&
                        !n.IdEndsWith(":id/tv_top_text") &&
                        !n.IdEndsWith(":id/tv_coin_count"))
                    .OrderBy(n => n.Top)
                    .ToList();

                if (rnTexts.Count > 0)
                {
                    res.HasDailyWatchBox = true;
                    string combined = string.Join(" | ", rnTexts.Select(x => x.Text));
                    res.DailyTopText = rnTexts[0].Text;
                    var xuNode = rnTexts.FirstOrDefault(x => x.Text.Contains("Xu", StringComparison.OrdinalIgnoreCase));
                    res.DailyCoinValue = xuNode != null ? ExtractCoinNumber(xuNode.Text) : 0;

                    res.DailyReadyToClaim = rnTexts.Any(x => IsClaimableText(x.Text)) && !IsExhaustedText(combined);

                    // Tìm khối clickable phía dưới tiêu đề "PHẦN THƯỞNG"
                    res.DailyTapNode = nodes
                        .Where(n =>
                            n.HasValidBounds &&
                            n.Clickable &&
                            rnController.ContainsBounds(n) &&
                            n.Bottom <= maxDailyBottom &&
                            n.Top >= rnController.Top + rnController.Height / 4)
                        .OrderByDescending(n => n.Width * n.Height)
                        .FirstOrDefault() ?? xuNode ?? rnTexts[0];
                }
            }

            return res;
        }

        private static AndroidUiNode? FindDismissPopupNode(List<AndroidUiNode> nodes, int screenW, int screenH)
        {
            // Không bao giờ bấm nhầm vào hộp phần thưởng bên phải hoặc thanh bottom bar
            var textMatch = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                !string.IsNullOrWhiteSpace(n.Text) &&
                n.Top > screenH * 0.12 &&
                n.Bottom < screenH * 0.88 &&
                (string.Equals(n.Text, "Đóng", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Đã hiểu", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Bỏ qua", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "Để sau", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(n.Text, "OK", StringComparison.OrdinalIgnoreCase)));
            if (textMatch != null) return textMatch;

            var closeIcon = nodes.FirstOrDefault(n =>
                n.HasValidBounds &&
                n.Clickable &&
                n.Top > screenH * 0.10 &&
                n.Bottom < screenH * 0.85 &&
                n.Width <= 110 && n.Height <= 110 &&
                (n.ResourceId.Contains("close_btn", StringComparison.OrdinalIgnoreCase) ||
                 n.ResourceId.Contains("iv_close", StringComparison.OrdinalIgnoreCase) ||
                 n.ResourceId.Contains("popup_close", StringComparison.OrdinalIgnoreCase) ||
                 n.ContentDesc.Contains("close popup", StringComparison.OrdinalIgnoreCase)));
            return closeIcon;
        }

        private static string? FindDailyLimitNotice(List<AndroidUiNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (string.IsNullOrWhiteSpace(n.Text)) continue;
                // Bỏ qua tin nhắn chat của người xem trong livestream
                if (n.IdEndsWith(":id/tv_message") || n.IdEndsWith(":id/rtv_pin")) continue;

                string t = n.Text.Trim();
                if (t.Contains("đạt giới hạn", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("giới hạn nhận xu", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("giới hạn xu", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("tối đa xu", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("đã nhận tối đa", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("hết lượt nhận xu hôm nay", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("quá số lần nhận", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("daily limit", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("reached the limit", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("coin limit", StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }

            return null;
        }

        private static string? FindMissedClaimNotice(List<AndroidUiNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (string.IsNullOrWhiteSpace(n.Text)) continue;
                // Bỏ qua tin nhắn chat của người xem trong livestream
                if (n.IdEndsWith(":id/tv_message") || n.IdEndsWith(":id/rtv_pin")) continue;

                string t = n.Text.Trim();
                if (t.Contains("rất tiếc", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("đã hết xu", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("xu đã hết", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("không còn xu", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("đã được nhận hết", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("hết lượt nhận", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("nhận thất bại", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("chậm tay", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("out of coins", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("all claimed", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("fully claimed", StringComparison.OrdinalIgnoreCase))
                {
                    return t;
                }
            }

            return null;
        }

        private static bool IsClaimableText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();

            return t.Contains("Nhấn để nhận", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Bấm để nhận", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Bấm nhận", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Nhận ngay", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Nhận xu", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Tap to claim", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(t, "Nhận", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(t, "Lưu", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(t, "Claim", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsExhaustedText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            return t.Contains("Hết xu", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Đã hết", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Đã nhận hết", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Hết lượt", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Sold out", StringComparison.OrdinalIgnoreCase)
                   || t.Contains("Fully redeemed", StringComparison.OrdinalIgnoreCase);
        }

        private static int ExtractCoinNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            var m = NumberRegex.Match(text);
            if (!m.Success) return 0;

            string digits = m.Groups[1].Value.Replace(".", string.Empty).Replace(",", string.Empty);
            return int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) ? val : 0;
        }

        private static int? ParseWaitSeconds(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            var mmss = TimeMmSsRegex.Match(text);
            if (mmss.Success)
            {
                int m = int.Parse(mmss.Groups[1].Value);
                int s = int.Parse(mmss.Groups[2].Value);
                return m * 60 + s;
            }

            var mins = MinutesRegex.Match(text);
            if (mins.Success && int.TryParse(mins.Groups[1].Value, out int minVal) && minVal > 0)
            {
                return minVal * 60;
            }

            var secs = SecondsRegex.Match(text);
            if (secs.Success && int.TryParse(secs.Groups[1].Value, out int secVal) && secVal > 0)
            {
                return secVal;
            }

            return null;
        }

        private void MarkShopVisited(string shopName)
        {
            if (string.IsNullOrWhiteSpace(shopName) || shopName == "(Phòng Live)") return;
            _recentlyVisitedShops[shopName.Trim()] = DateTime.UtcNow;
        }

        private void PruneOldVisitedShops(int keepMinutes)
        {
            if (keepMinutes <= 0)
            {
                _recentlyVisitedShops.Clear();
                return;
            }

            var cutoff = DateTime.UtcNow.AddMinutes(-keepMinutes);
            var expired = _recentlyVisitedShops.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList();
            foreach (var k in expired)
                _recentlyVisitedShops.Remove(k);
        }

        private static void ResetRoomTracking(
            ref string currentRoomKey,
            ref int claimsInCurrentRoom,
            ref DateTime roomEnteredUtc,
            ref DateTime currentTierStartUtc,
            ref int currentTierExpectedSeconds,
            ref int lastKnownStreamerCoinValue,
            ref bool awaitingInitialBoxLoad,
            ref DateTime? lastBlindTapUtc,
            ref int blindTapAttempts)
        {
            currentRoomKey = string.Empty;
            claimsInCurrentRoom = 0;
            roomEnteredUtc = DateTime.UtcNow;
            currentTierStartUtc = DateTime.UtcNow;
            currentTierExpectedSeconds = 300;
            lastKnownStreamerCoinValue = 0;
            awaitingInitialBoxLoad = true;
            lastBlindTapUtc = null;
            blindTapAttempts = 0;
        }

        private async Task RefreshPreviewIfEnabledAsync(
            ShopeeLiveConfig config,
            string serial,
            string? adbPath,
            Action<byte[]>? onPreviewPng,
            CancellationToken ct)
        {
            if (!config.AutoRefreshPreview || onPreviewPng == null) return;
            try
            {
                byte[]? png = await _adb.CaptureScreenshotPngAsync(serial, adbPath, ct);
                if (png != null && png.Length > 0)
                    onPreviewPng(png);
            }
            catch { }
        }

        private static void ReportMainProgress(TaskExecutionController controller, ShopeeLiveConfig config, ShopeeLiveStats stats)
        {
            string msg = $"{stats.CurrentRoomName} — {stats.CurrentStatus} | Tổng: +{stats.TotalCoinsClaimed} Xu ({stats.StreamerClaimsCount} lần)";
            if (config.TargetTotalCoins > 0)
            {
                controller.ReportProgress(stats.TotalCoinsClaimed, config.TargetTotalCoins, msg, isIndeterminate: false, isRunning: true);
            }
            else
            {
                controller.ReportProgress(stats.StreamerClaimsCount, 0, msg, isIndeterminate: true, isRunning: true);
            }
        }

        private static string FormatDuration(int totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            int m = totalSeconds / 60;
            int s = totalSeconds % 60;
            return m > 0 ? $"{m}p{s:D2}s" : $"{s}s";
        }

        private static ShopeeLiveStats CloneStats(ShopeeLiveStats s) => new()
        {
            TotalCoinsClaimed = s.TotalCoinsClaimed,
            StreamerClaimsCount = s.StreamerClaimsCount,
            DailyBoxClaimsCount = s.DailyBoxClaimsCount,
            RoomsVisited = s.RoomsVisited,
            CurrentRoomName = s.CurrentRoomName,
            CurrentCoinOffer = s.CurrentCoinOffer,
            CurrentStatus = s.CurrentStatus,
            StartedAt = s.StartedAt,
            BatteryInfo = s.BatteryInfo == null ? null : new AndroidBatteryInfo
            {
                IsValid = s.BatteryInfo.IsValid,
                BatteryPercent = s.BatteryInfo.BatteryPercent,
                TemperatureCelsius = s.BatteryInfo.TemperatureCelsius,
                IsCharging = s.BatteryInfo.IsCharging,
                IsOverheatHealth = s.BatteryInfo.IsOverheatHealth
            },
            StoppedByProtection = s.StoppedByProtection,
            ProtectionReason = s.ProtectionReason,
            ActiveSequenceStage = s.ActiveSequenceStage,
            FinishedFullSequence = s.FinishedFullSequence
        };
    }
}
