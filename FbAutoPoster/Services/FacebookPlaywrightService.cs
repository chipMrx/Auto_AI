using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FbAutoPoster.Models;
using Microsoft.Playwright;

namespace FbAutoPoster.Services
{
    public class SyncResult
    {
        public List<PostingIdentity> Identities { get; set; } = new();
        public List<FacebookGroupItem> Groups { get; set; } = new();
        public Dictionary<string, List<FacebookGroupItem>> GroupsByIdentity { get; set; } = new();
    }

    public class FacebookPlaywrightService
    {
        private static readonly Regex ComposerTriggerRegex = new(
            "Bạn viết gì đi|Write something|Tạo bài viết|Create a public post|Bắt đầu thảo luận|Start a discussion",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PrimaryConfirmButtonRegex = new(
            @"^(Xác nhận|Xác nhận đăng|Xác nhận và tiếp tục|Tiếp|Tiếp theo|Tiếp tục|Tiếp tục đăng|Tiếp tục với tư cách\b.*|Đã hiểu|Tôi đã hiểu|Hiểu rồi|Đồng ý|Tôi đồng ý|Đồng ý với quy tắc|Đồng ý và tiếp tục|Chấp nhận|Bắt đầu|OK|Okay|Được|Hoàn tất|Xong|Gửi|Confirm|Confirm and continue|Next|Continue|Continue posting|Continue as\b.*|Got it|I understand|Understood|Agree|I agree|Agree to rules|Agree and continue|Accept|Get started|Done|Finish|Submit)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SecondaryDismissButtonRegex = new(
            @"^(Bỏ qua|Để sau|Không phải bây giờ|Lúc khác|Skip|Not now|Maybe later|Later)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex InlineAckButtonRegex = new(
            @"^(Đã hiểu|Tôi đã hiểu|Hiểu rồi|Got it|I understand|Understood|OK)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ComposerStepNextButtonRegex = new(
            @"^(Tiếp|Tiếp theo|Tiếp tục|Xác nhận|Next|Continue|Confirm)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex PostSubmitConfirmButtonRegex = new(
            @"^(Xác nhận|Xác nhận đăng|Vẫn đăng|Tiếp tục đăng|Đăng ngay|Tiếp|Tiếp theo|Tiếp tục|Đã hiểu|Tôi đã hiểu|Hiểu rồi|Đồng ý|Tôi đồng ý|Chấp nhận|OK|Okay|Hoàn tất|Xong|Bỏ qua|Để sau|Không phải bây giờ|Confirm|Post anyway|Continue posting|Next|Continue|Got it|I understand|Understood|Agree|Accept|Done|Finish|Skip|Not now)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AgreementCheckboxContextRegex = new(
            @"quy tắc|đồng ý|xác nhận|chấp nhận|tuân thủ|hiểu|rules|agree|confirm|accept|understand|acknowledge",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExcludedDialogAriaRegex = new(
            @"^(Đoạn chat|Chat with|Messenger|Thông báo|Notifications|Menu|Tài khoản|Account)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ExcludedTextboxAriaRegex = new(
            @"^(Tin nhắn|Message|Viết bình luận|Write a comment|Tìm kiếm|Search)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class DialogButtonCandidate
        {
            [JsonPropertyName("index")]
            public int Index { get; set; }

            [JsonPropertyName("text")]
            public string Text { get; set; } = string.Empty;

            [JsonPropertyName("ariaLabel")]
            public string AriaLabel { get; set; } = string.Empty;

            [JsonPropertyName("disabled")]
            public bool Disabled { get; set; }

            [JsonPropertyName("visible")]
            public bool Visible { get; set; }

            public string DisplayLabel => !string.IsNullOrWhiteSpace(Text) ? Text : AriaLabel;
        }

        private sealed class DialogCheckboxCandidate
        {
            [JsonPropertyName("index")]
            public int Index { get; set; }

            [JsonPropertyName("checked")]
            public bool Checked { get; set; }

            [JsonPropertyName("visible")]
            public bool Visible { get; set; }

            [JsonPropertyName("contextText")]
            public string ContextText { get; set; } = string.Empty;
        }

        private readonly string _profileDir;
        private string? _cachedPersonalAccountName;

        public FacebookPlaywrightService()
        {
            _profileDir = AppPaths.ProfileDirectory;
            Directory.CreateDirectory(_profileDir);
        }

        public string ProfileDirectory => _profileDir;

        /// <summary>
        /// Kiểm tra nhanh trên đĩa xem đã có dữ liệu phiên trình duyệt cục bộ (fb_profile) hay chưa.
        /// </summary>
        public bool HasSavedFacebookProfile()
        {
            string cookies1 = Path.Combine(_profileDir, "Default", "Network", "Cookies");
            string cookies2 = Path.Combine(_profileDir, "Default", "Cookies");
            return (File.Exists(cookies1) && new FileInfo(cookies1).Length > 0)
                   || (File.Exists(cookies2) && new FileInfo(cookies2).Length > 0);
        }

        /// <summary>
        /// Xóa toàn bộ phiên đăng nhập Facebook cục bộ trong thư mục fb_profile (Đăng xuất).
        /// </summary>
        public void LogoutFacebook(Action<string>? log = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryAcquireExclusive("Đăng xuất Facebook", out var exclusiveGuard, out string busyErr))
                throw new InvalidOperationException(busyErr);
            using var _ = exclusiveGuard;

            try
            {
                if (Directory.Exists(_profileDir))
                {
                    Directory.Delete(_profileDir, recursive: true);
                }
                Directory.CreateDirectory(_profileDir);
                _cachedPersonalAccountName = null;
                log?.Invoke("Đã đăng xuất Facebook và xóa phiên lưu cục bộ (fb_profile).");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Không thể xóa phiên đăng nhập vì thư mục fb_profile đang được trình duyệt sử dụng. Hãy đóng cửa sổ trình duyệt Facebook rồi thử lại. ({ex.Message})", ex);
            }
        }

        /// <summary>
        /// Mở trình duyệt với Profile cục bộ để người dùng tự đăng nhập Facebook (hỗ trợ 2FA).
        /// Trả về true nếu phát hiện cookie đăng nhập (c_user) trước khi người dùng đóng cửa sổ.
        /// </summary>
        public async Task<bool> OpenForManualLoginAsync(string browserChannel, Action<string> log, CancellationToken ct)
        {
            if (!FacebookSessionCoordinator.Shared.TryAcquireExclusive("Đăng nhập Facebook", out var exclusiveGuard, out string busyErr))
                throw new InvalidOperationException(busyErr);
            using var _ = exclusiveGuard;

            using var playwright = await Playwright.CreateAsync();
            var context = await LaunchPersistentBrowserAsync(playwright, browserChannel, headless: false, log);
            bool userClosed = false;
            bool detectedLoggedIn = false;

            async Task RefreshCookieStateAsync()
            {
                try
                {
                    var cookies = await context.CookiesAsync(new[] { "https://www.facebook.com" });
                    detectedLoggedIn = cookies.Any(c =>
                        string.Equals(c.Name, "c_user", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(c.Value));
                }
                catch
                {
                    // Bỏ qua nếu cửa sổ đang đóng
                }
            }

            try
            {
                var tcs = new TaskCompletionSource<bool>();
                context.Close += (_, _) =>
                {
                    userClosed = true;
                    tcs.TrySetResult(true);
                };
                using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

                var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();
                page.FrameNavigated += async (_, frame) =>
                {
                    if (frame == page.MainFrame)
                    {
                        await RefreshCookieStateAsync();
                    }
                };

                log("Đang mở Facebook... Hãy đăng nhập tài khoản (và xác nhận 2FA nếu có), sau đó ĐÓNG cửa sổ trình duyệt khi xong.");
                await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await RefreshCookieStateAsync();

                await tcs.Task;
                log("Đã lưu phiên đăng nhập cục bộ trong thư mục fb_profile.");
            }
            catch (PlaywrightException) when (userClosed)
            {
                // Người dùng đóng trình duyệt bằng dấu X — bỏ qua lỗi đóng trùng
                log("Đã lưu phiên đăng nhập cục bộ trong thư mục fb_profile.");
            }
            finally
            {
                if (!userClosed)
                {
                    await RefreshCookieStateAsync();
                    try { await context.DisposeAsync(); } catch { }
                }
            }

            return detectedLoggedIn || HasSavedFacebookProfile();
        }

        private static string CreateStablePageId(string url, string name)
        {
            string seed = !string.IsNullOrWhiteSpace(url)
                ? url.Trim().TrimEnd('/').ToLowerInvariant()
                : NormalizeProfileName(name).ToLowerInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
            return "page_" + Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
        }

        private static string NormalizeIdentityUrl(string? url)
            => string.IsNullOrWhiteSpace(url) ? string.Empty : url.Trim().TrimEnd('/').ToLowerInvariant();

        /// <summary>
        /// Đồng bộ danh sách nhóm CHỈ cho 1 tư cách đăng nhập cụ thể (dùng trên từng màn hình chức năng).
        /// Tận dụng phiên Chrome đang hoạt động nếu cùng tư cách và xếp hàng tuần tự qua bộ điều phối chung.
        /// </summary>
        public async Task<(List<FacebookGroupItem> Groups, string? ResolvedPersonalName)> SyncGroupsForIdentityAsync(
            PostingIdentity targetIdentity,
            string browserChannel,
            Action<string> log,
            CancellationToken ct)
        {
            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Đồng bộ nhóm", targetIdentity, browserChannel, out var lease, out string err))
                throw new InvalidOperationException(err);

            await using (lease!)
            {
                if (lease.IsReusingRunningBrowser)
                    log($"♻ Tận dụng Chrome đang hoạt động ({targetIdentity.DisplayName}) — đã đưa Đồng bộ nhóm vào hàng đợi...");

                List<FacebookGroupItem> groups = new();
                string? resolvedPersonalName = null;

                await lease.EnqueueAndWaitAsync(
                    $"Đồng bộ nhóm ({targetIdentity.DisplayName})",
                    TimeSpan.Zero,
                    async (page, workCt) =>
                    {
                        log($"Đang đồng bộ nhóm cho tư cách: {targetIdentity.DisplayName}...");
                        if (targetIdentity.Type == IdentityType.PersonalAccount)
                        {
                            var session = await GetFacebookSessionIdentityAsync(page);
                            if (!session.IsActingAsPage && !IsGenericPersonalPlaceholder(session.ActiveName))
                            {
                                resolvedPersonalName = session.ActiveName;
                            }
                        }

                        groups = await ScrapeJoinedGroupsOnCurrentPageAsync(page, log, workCt);
                        log($"✓ Đồng bộ hoàn tất cho '{targetIdentity.DisplayName}': {groups.Count} nhóm.");
                    },
                    log,
                    null,
                    null,
                    ct);

                return (groups, resolvedPersonalName);
            }
        }

        /// <summary>
        /// Quét toàn bộ tư cách (Cá nhân + Fanpage đang quản lý) và đồng bộ danh sách Group theo TỪNG tư cách (dùng ở màn hình Quản lý).
        /// </summary>
        public async Task<SyncResult> SyncGroupsAndIdentitiesAsync(
            string browserChannel,
            Action<string> log,
            CancellationToken ct,
            IReadOnlyList<PostingIdentity>? existingIdentities = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryAcquireExclusive("Đồng bộ tất cả tư cách", out var exclusiveGuard, out string busyErr))
                throw new InvalidOperationException(busyErr);
            using var _ = exclusiveGuard;

            var result = new SyncResult();

            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchPersistentBrowserAsync(playwright, browserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            // 1. Kiểm tra đăng nhập & lấy tên tài khoản cá nhân
            log("Đang kiểm tra trạng thái đăng nhập Facebook...");
            await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (page.Url.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Bạn chưa đăng nhập Facebook. Vui lòng bấm nút 'Đăng nhập' trước.");
            }

            // Đảm bảo đang ở tài khoản cá nhân trước khi đồng bộ để lấy đúng tên cá nhân và danh sách Fanpage
            var initialSession = await GetFacebookSessionIdentityAsync(page);
            if (initialSession.IsActingAsPage)
            {
                log($"Phát hiện trình duyệt đang ở chế độ Fanpage '{initialSession.ActiveName}' — đang chuyển về tài khoản cá nhân để đồng bộ...");
                await TrySwitchIdentityAsync(page, new PostingIdentity
                {
                    Id = "acc_personal",
                    Name = "Tài khoản cá nhân",
                    ProfileUrl = "https://www.facebook.com/me",
                    Type = IdentityType.PersonalAccount
                }, log, ct);
                initialSession = await GetFacebookSessionIdentityAsync(page);
            }

            string? detectedPersonalName = !string.IsNullOrWhiteSpace(initialSession.ActiveName)
                ? initialSession.ActiveName
                : await TryReadCurrentProfileNameAsync(page);
            if (IsGenericPersonalPlaceholder(detectedPersonalName) && !string.IsNullOrWhiteSpace(initialSession.PersonalUserId))
            {
                detectedPersonalName = await ResolvePersonalAccountNameAsync(page, initialSession.PersonalUserId, log, ct);
            }

            string personalName = !string.IsNullOrWhiteSpace(detectedPersonalName)
                ? detectedPersonalName
                : "Tài khoản cá nhân";
            if (!IsGenericPersonalPlaceholder(personalName))
            {
                _cachedPersonalAccountName = personalName;
            }

            var personalIdentity = new PostingIdentity
            {
                Id = "acc_personal",
                Name = personalName,
                ProfileUrl = "https://www.facebook.com/me",
                Type = IdentityType.PersonalAccount
            };
            result.Identities.Add(personalIdentity);
            log($"Tài khoản cá nhân: {personalName}");

            // 2. Quét danh sách Fanpage đang quản lý
            log("Đang quét danh sách Fanpage đang quản lý...");
            try
            {
                await page.GotoAsync("https://www.facebook.com/pages/?category=your_pages", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await Task.Delay(3000, ct);

                var pageItems = await page.EvaluateAsync<string[][]>(@"() => {
                    const found = new Map();
                    const ignoredTexts = new Set([
                        'tin nhắn', 'messages', 'tạo bài viết', 'create post', 'quảng cáo', 'ads',
                        'quảng cáo bài viết', 'boost post', 'tạo quảng cáo', 'create ad',
                        'thông báo', 'notifications', 'quản lý', 'manage', 'chuyển ngay', 'switch now',
                        'xem trang', 'view page', 'tạo trang', 'create new page', 'xem tất cả', 'see all',
                        'meta business suite', 'bảng điều khiển chuyên nghiệp', 'professional dashboard'
                    ]);
                    const links = document.querySelectorAll('a[href]');
                    for (const a of links) {
                        const href = a.href || '';
                        const text = (a.innerText || '').trim().split('\n')[0].trim();
                        if (!text || text.length < 2 || text.length > 100) continue;
                        if (ignoredTexts.has(text.toLowerCase())) continue;
                        if (href.includes('/latest/') || href.includes('/ad_center') || href.includes('/inbox') ||
                            href.includes('/composer') || href.includes('/professional_dashboard')) continue;

                        if (href.includes('facebook.com/profile.php?id=') ||
                            (href.includes('facebook.com/') && !href.includes('/pages/') && !href.includes('/groups/') &&
                             !href.includes('/events/') && !href.includes('/notifications') && !href.includes('/messages') &&
                             !href.includes('/settings') && !href.includes('/help') && !href.includes('/ads'))) {
                            const mainContainer = a.closest('[role=""main""]');
                            if (mainContainer) {
                                const cleanUrl = href.split('?')[0];
                                if (!found.has(cleanUrl)) {
                                    found.set(cleanUrl, text);
                                }
                            }
                        }
                    }
                    return Array.from(found.entries());
                }");

                if (pageItems != null)
                {
                    foreach (var row in pageItems)
                    {
                        if (row.Length < 2) continue;
                        string url = row[0];
                        string name = row[1];
                        if (string.Equals(name, personalName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (name.Contains("Tạo Trang", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Create new Page", StringComparison.OrdinalIgnoreCase)) continue;

                        // Giữ lại ID cũ nếu Fanpage đã tồn tại trong workspace để không làm hỏng cấu hình đã lưu
                        string normalizedUrl = NormalizeIdentityUrl(url);
                        var matchedExisting = existingIdentities?.FirstOrDefault(x =>
                            x.Type == IdentityType.FanPage &&
                            ((!string.IsNullOrEmpty(normalizedUrl) && NormalizeIdentityUrl(x.ProfileUrl) == normalizedUrl) ||
                             ProfileNamesMatch(x.Name, name)));

                        string stableId = matchedExisting?.Id ?? CreateStablePageId(url, name);
                        if (result.Identities.Any(x => string.Equals(x.Id, stableId, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        result.Identities.Add(new PostingIdentity
                        {
                            Id = stableId,
                            Name = name,
                            ProfileUrl = url,
                            Type = IdentityType.FanPage
                        });
                    }
                }
                log($"Tìm thấy {result.Identities.Count - 1} Fanpage quản lý.");
            }
            catch (Exception ex)
            {
                log($"Cảnh báo khi quét Fanpage: {ex.Message} (bạn vẫn có thể thêm Fanpage thủ công).");
            }

            // 3. Lần lượt đồng bộ danh sách Group theo TẤT CẢ các tư cách (Tài khoản cá nhân + từng Fanpage)
            log($"Bắt đầu đồng bộ danh sách nhóm cho tất cả {result.Identities.Count} tư cách đăng nhập...");
            int totalGroupsAcrossIdentities = 0;

            for (int idx = 0; idx < result.Identities.Count; idx++)
            {
                ct.ThrowIfCancellationRequested();
                var identity = result.Identities[idx];
                log($"=== [{idx + 1}/{result.Identities.Count}] Đồng bộ nhóm cho tư cách: {identity.DisplayName} ===");

                try
                {
                    await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(1800, ct);

                    await TrySwitchIdentityAsync(page, identity, log, ct);

                    // Xác nhận đúng tư cách trước khi quét nhóm (tránh quét nhầm nhóm của tư cách trước đó nếu Fanpage không chuyển được)
                    var verifySession = await GetFacebookSessionIdentityAsync(page);
                    if (identity.Type == IdentityType.FanPage && !verifySession.IsActingAsPage)
                    {
                        log($"  Cảnh báo: Không chuyển sang được Fanpage '{identity.Name}' — bỏ qua quét nhóm cho tư cách này.");
                        result.GroupsByIdentity[identity.Id] = new List<FacebookGroupItem>();
                        continue;
                    }

                    var groups = await ScrapeJoinedGroupsOnCurrentPageAsync(page, log, ct);
                    result.GroupsByIdentity[identity.Id] = groups;
                    totalGroupsAcrossIdentities += groups.Count;

                    if (identity.Type == IdentityType.PersonalAccount)
                    {
                        result.Groups = groups;
                    }

                    log($"  ✓ Đã lưu {groups.Count} nhóm cho tư cách '{identity.DisplayName}'.");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log($"  Cảnh báo: Lỗi khi đồng bộ nhóm cho '{identity.DisplayName}': {ex.Message}");
                    if (!result.GroupsByIdentity.ContainsKey(identity.Id))
                        result.GroupsByIdentity[identity.Id] = new List<FacebookGroupItem>();
                }
            }

            // Chuyển trình duyệt về lại Tài khoản cá nhân sau khi đồng bộ xong tất cả tư cách
            if (result.Identities.Count > 1)
            {
                try
                {
                    await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(1500, ct);
                    var endSession = await GetFacebookSessionIdentityAsync(page);
                    if (endSession.IsActingAsPage)
                    {
                        await TrySwitchIdentityAsync(page, personalIdentity, log, ct);
                    }
                }
                catch
                {
                    // Không làm gián đoạn kết quả đồng bộ đã thành công
                }
            }

            log($"Đồng bộ toàn bộ hoàn tất: {result.Identities.Count} tư cách, tổng {totalGroupsAcrossIdentities} lượt nhóm theo từng tư cách.");
            return result;
        }

        private async Task<List<FacebookGroupItem>> ScrapeJoinedGroupsOnCurrentPageAsync(
            IPage page,
            Action<string> log,
            CancellationToken ct)
        {
            log("Đang truy cập danh sách Nhóm đã tham gia (facebook.com/groups/joins/)...");
            await page.GotoAsync("https://www.facebook.com/groups/joins/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3500, ct);

            // Di chuột vào giữa trang để thao tác cuộn luôn tác động đúng vùng danh sách chính
            try
            {
                var vp = page.ViewportSize;
                int midX = vp != null ? vp.Width / 2 : 640;
                int midY = vp != null ? vp.Height / 2 : 360;
                await page.Mouse.MoveAsync(midX, midY);
            }
            catch { }

            var collectedGroups = new Dictionary<string, FacebookGroupItem>(StringComparer.OrdinalIgnoreCase);

            async Task<int> CollectVisibleGroupsAsync()
            {
                var batch = await page.EvaluateAsync<string[][]>(@"() => {
                    const map = new Map();
                    const root = document.querySelector('[role=""main""]') || document;
                    const anchors = root.querySelectorAll('a[href*=""/groups/""]');
                    const ignoredSlugs = new Set(['feed', 'discover', 'joins', 'create', 'notifications', 'search', 'categories']);
                    for (const a of anchors) {
                        const href = a.href || '';
                        const match = href.match(/https:\/\/www\.facebook\.com\/groups\/([^\/\?\#]+)/i);
                        if (!match) continue;
                        const slug = match[1].toLowerCase();
                        if (ignoredSlugs.has(slug)) continue;

                        const text = (a.innerText || '').trim().split('\n')[0].trim();
                        if (!text || text.length < 2) continue;
                        const lower = text.toLowerCase();
                        if (lower === 'xem nhóm' || lower === 'view group' || lower === 'tham gia' || lower === 'join') continue;

                        const normalizedUrl = `https://www.facebook.com/groups/${match[1]}/`;
                        if (!map.has(slug) || text.length > map.get(slug).name.length) {
                            map.set(slug, { id: match[1], name: text, url: normalizedUrl });
                        }
                    }
                    return Array.from(map.values()).map(x => [x.id, x.name, x.url]);
                }");

                int added = 0;
                if (batch != null)
                {
                    foreach (var g in batch)
                    {
                        if (g.Length < 3) continue;
                        string key = g[0];
                        if (!collectedGroups.TryGetValue(key, out var existing))
                        {
                            collectedGroups[key] = new FacebookGroupItem
                            {
                                GroupId = g[0],
                                GroupName = g[1],
                                GroupUrl = g[2]
                            };
                            added++;
                        }
                        else if (g[1].Length > existing.GroupName.Length)
                        {
                            existing.GroupName = g[1];
                        }
                    }
                }
                return added;
            }

            async Task<(long ScrollHeight, bool IsLoading)> ScrollGroupsListDownAsync(bool nudgeUpFirst)
            {
                if (nudgeUpFirst)
                {
                    // Nhích ngược lên nhẹ rồi cuộn xuống đáy để kích hoạt lại lazy-load của Facebook nếu bị kẹt
                    await page.EvaluateAsync(@"() => {
                        window.scrollBy(0, -400);
                        const main = document.querySelector('[role=""main""]');
                        if (main) {
                            for (const el of main.querySelectorAll('div')) {
                                if (el.scrollHeight > el.clientHeight + 200) {
                                    const ov = window.getComputedStyle(el).overflowY;
                                    if (ov === 'auto' || ov === 'scroll') el.scrollTop = Math.max(0, el.scrollTop - 400);
                                }
                            }
                        }
                    }");
                    await Task.Delay(500, ct);
                }

                await page.EvaluateAsync(@"() => {
                    window.scrollTo(0, document.body.scrollHeight);
                    const main = document.querySelector('[role=""main""]');
                    if (main) {
                        for (const el of main.querySelectorAll('div')) {
                            if (el.scrollHeight > el.clientHeight + 200) {
                                const ov = window.getComputedStyle(el).overflowY;
                                if (ov === 'auto' || ov === 'scroll') el.scrollTop = el.scrollHeight;
                            }
                        }
                    }
                }");
                await page.Mouse.WheelAsync(0, 2400);

                var state = await page.EvaluateAsync<long[]>(@"() => {
                    let maxH = Math.max(document.body.scrollHeight || 0, document.documentElement.scrollHeight || 0);
                    const main = document.querySelector('[role=""main""]');
                    if (main) {
                        for (const el of main.querySelectorAll('div')) {
                            if (el.scrollHeight > el.clientHeight + 200) {
                                const ov = window.getComputedStyle(el).overflowY;
                                if (ov === 'auto' || ov === 'scroll') maxH = Math.max(maxH, el.scrollHeight);
                            }
                        }
                    }
                    const loadingEl = (main || document).querySelector('[role=""progressbar""], [aria-label*=""Đang tải""], [aria-label*=""Loading""]');
                    const isLoading = loadingEl && loadingEl.getBoundingClientRect().height > 0 ? 1 : 0;
                    return [maxH, isLoading];
                }");

                return (state != null && state.Length > 0 ? state[0] : 0, state != null && state.Length > 1 && state[1] == 1);
            }

            await CollectVisibleGroupsAsync();
            log($"  → Đợt đầu tải được {collectedGroups.Count} nhóm, đang cuộn xuống tải toàn bộ...");

            const int maxScrollRounds = 100;
            const int maxNoGrowthRounds = 4;
            int noGrowthRounds = 0;
            long lastScrollHeight = 0;

            for (int round = 1; round <= maxScrollRounds; round++)
            {
                ct.ThrowIfCancellationRequested();

                bool nudge = noGrowthRounds >= 2;
                var (heightAfterScroll, isLoading) = await ScrollGroupsListDownAsync(nudge);

                // Chờ ít nhất 2 giây; nếu Facebook đang hiện spinner tải thêm thì đợi thêm tối đa 4 giây nữa
                await Task.Delay(2000, ct);
                if (isLoading)
                {
                    for (int w = 0; w < 8; w++)
                    {
                        ct.ThrowIfCancellationRequested();
                        await Task.Delay(500, ct);
                        bool stillLoading = await page.EvaluateAsync<bool>(@"() => {
                            const main = document.querySelector('[role=""main""]') || document;
                            const el = main.querySelector('[role=""progressbar""], [aria-label*=""Đang tải""], [aria-label*=""Loading""]');
                            return Boolean(el && el.getBoundingClientRect().height > 0);
                        }");
                        if (!stillLoading) break;
                    }
                }

                int newlyAdded = await CollectVisibleGroupsAsync();
                long currentHeight = await page.EvaluateAsync<long>(@"() => Math.max(document.body.scrollHeight || 0, document.documentElement.scrollHeight || 0)");
                heightAfterScroll = Math.Max(heightAfterScroll, currentHeight);

                if (newlyAdded > 0)
                {
                    noGrowthRounds = 0;
                    lastScrollHeight = heightAfterScroll;
                    log($"  → Đã tải được {collectedGroups.Count} nhóm (+{newlyAdded}), tiếp tục cuộn...");
                }
                else if (heightAfterScroll > lastScrollHeight + 50)
                {
                    // Chiều cao trang vẫn tăng (đang render khung chờ), chưa vội dừng
                    noGrowthRounds = 0;
                    lastScrollHeight = heightAfterScroll;
                }
                else
                {
                    noGrowthRounds++;
                    if (noGrowthRounds >= maxNoGrowthRounds)
                    {
                        log($"  → Đã chạm cuối danh sách (không còn nhóm mới sau {maxNoGrowthRounds} lần cuộn liên tiếp).");
                        break;
                    }
                }
            }

            return collectedGroups.Values.ToList();
        }

        private static async Task WaitIfPausedAsync(TaskExecutionController? controller, Stopwatch? sw, Action<string> log, CancellationToken ct)
        {
            if (controller == null || !controller.IsPaused) return;
            bool wasRunning = sw != null && sw.IsRunning;
            if (wasRunning) sw!.Stop();
            try
            {
                await controller.WaitIfPausedAsync(ct, log);
            }
            finally
            {
                if (wasRunning && !ct.IsCancellationRequested) sw!.Start();
            }
        }

        /// <summary>
        /// Chạy tuần tự đăng bài lên danh sách nhóm đã chọn với khoảng nghỉ ngẫu nhiên.
        /// Tận dụng phiên Chrome đang hoạt động cùng tư cách và xếp hàng từng bài theo trọng số thời gian chờ.
        /// </summary>
        public async Task PostToGroupsAsync(
            PostingIdentity identity,
            IReadOnlyList<FacebookGroupItem> targetGroups,
            string content,
            IReadOnlyList<string> orderedImagePaths,
            string browserChannel,
            int minDelaySeconds,
            int maxDelaySeconds,
            bool dryRun,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null,
            Func<AutoPostRunPayload>? payloadProvider = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Auto Poster", identity, browserChannel, out var lease, out string joinErr))
                throw new InvalidOperationException(joinErr);

            await using (lease!)
            {
                var initialPayload = new AutoPostRunPayload
                {
                    Revision = 1,
                    Content = content,
                    OrderedImagePaths = orderedImagePaths.ToList(),
                    MinDelaySeconds = minDelaySeconds,
                    MaxDelaySeconds = maxDelaySeconds,
                    DryRun = dryRun
                };

                var initialValidImages = orderedImagePaths.Where(File.Exists).ToList();
                if (initialValidImages.Count != orderedImagePaths.Count)
                {
                    log($"Cảnh báo: Bỏ qua {orderedImagePaths.Count - initialValidImages.Count} ảnh không còn tồn tại trên đĩa.");
                }

                if (lease.IsReusingRunningBrowser)
                {
                    log($"♻ Tận dụng Chrome đang hoạt động ({identity.DisplayName}) — Auto Poster đã vào hàng đợi chung.");
                    controller?.ReportProgress(0, targetGroups.Count, "Đã vào hàng đợi Chrome dùng chung...", isIndeterminate: true);
                }
                else
                {
                    controller?.ReportProgress(0, targetGroups.Count, "Đang mở trình duyệt Facebook...", isIndeterminate: true);
                }

                int lastAppliedRevision = initialPayload.Revision;
                bool lastTurnDryRun = dryRun;
                TimeSpan nextWait = TimeSpan.Zero;

                for (int i = 0; i < targetGroups.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(controller, null, log, ct);

                    int groupIndex = i;
                    var group = targetGroups[i];
                    int minSecForNext = Math.Max(5, minDelaySeconds);
                    int maxSecForNext = Math.Max(minSecForNext, maxDelaySeconds);

                    await lease.EnqueueAndWaitAsync(
                        $"Đăng nhóm {groupIndex + 1}/{targetGroups.Count}: {group.GroupName}",
                        nextWait,
                        async (page, workCt) =>
                        {
                            var turnPayload = payloadProvider?.Invoke() ?? initialPayload;
                            var turnImages = turnPayload.OrderedImagePaths.Where(File.Exists).ToList();
                            lastTurnDryRun = turnPayload.DryRun;
                            minSecForNext = Math.Max(5, turnPayload.MinDelaySeconds);
                            maxSecForNext = Math.Max(minSecForNext, turnPayload.MaxDelaySeconds);

                            if (turnPayload.Revision != lastAppliedRevision)
                            {
                                lastAppliedRevision = turnPayload.Revision;
                                int missingCount = turnPayload.OrderedImagePaths.Count - turnImages.Count;
                                if (missingCount > 0)
                                {
                                    log($"Cảnh báo: Bỏ qua {missingCount} ảnh không còn tồn tại trên đĩa trong bản cập nhật mới.");
                                }
                                log($"🔄 Áp dụng nội dung mới (bản #{turnPayload.Revision}) từ lượt [{groupIndex + 1}/{targetGroups.Count}]: " +
                                    $"{turnPayload.Content.Length} ký tự, {turnImages.Count} ảnh, nghỉ {turnPayload.MinDelaySeconds}–{turnPayload.MaxDelaySeconds}s, " +
                                    $"{(turnPayload.DryRun ? "Chạy thử (Dry Run)" : "Đăng thật")}.");
                            }

                            group.LastPostStatus = "Đang xử lý...";
                            controller?.ReportProgress(groupIndex, targetGroups.Count, $"[{groupIndex + 1}/{targetGroups.Count}] Đang đăng: {group.GroupName}");
                            log($"[{groupIndex + 1}/{targetGroups.Count}] Đang vào nhóm: {group.GroupName}");

                            try
                            {
                                await PostSingleGroupAsync(page, group, turnPayload.Content, turnImages, turnPayload.DryRun, log, workCt);
                                group.LastPostStatus = turnPayload.DryRun ? "Đã điền thử (Dry Run)" : "Đã đăng";
                                log($"[{groupIndex + 1}/{targetGroups.Count}] Thành công: {group.GroupName}");
                                controller?.ReportProgress(groupIndex + 1, targetGroups.Count, $"[{groupIndex + 1}/{targetGroups.Count}] Hoàn thành: {group.GroupName}");
                            }
                            catch (OperationCanceledException)
                            {
                                group.LastPostStatus = "Đã hủy";
                                throw;
                            }
                            catch (Exception ex)
                            {
                                group.LastPostStatus = "Lỗi";
                                log($"[{groupIndex + 1}/{targetGroups.Count}] LỖI tại nhóm '{group.GroupName}': {ex.Message}");
                                controller?.ReportProgress(groupIndex + 1, targetGroups.Count, $"[{groupIndex + 1}/{targetGroups.Count}] Lỗi tại: {group.GroupName}");
                            }
                        },
                        log,
                        waitMsg => controller?.ReportProgress(groupIndex, targetGroups.Count, waitMsg),
                        controller,
                        ct);

                    if (i < targetGroups.Count - 1)
                    {
                        int waitSeconds = Random.Shared.Next(minSecForNext, maxSecForNext + 1);
                        nextWait = TimeSpan.FromSeconds(waitSeconds);
                        log($"Đã xếp lượt nhóm {i + 2}/{targetGroups.Count} vào hàng đợi (trọng số chờ {waitSeconds}s)...");
                    }
                }

                if (lastTurnDryRun && !lease.HasOtherActiveFeatures)
                {
                    controller?.ReportProgress(targetGroups.Count, targetGroups.Count, "Dry Run hoàn tất — giữ trình duyệt 10s để kiểm tra...");
                    log("Chế độ chạy thử (Dry Run) đã hoàn tất. Giữ cửa sổ mở 10 giây để bạn kiểm tra...");
                    await Task.Delay(10000, ct);
                }
            }
        }

        /// <summary>
        /// Đăng tuần tự nhiều mẫu bài đăng (từng bài 1), bắt buộc CÙNG 1 tư cách thực hiện,
        /// mỗi bài đăng lên đúng danh sách nhóm đã chọn cho bài đó và xếp hàng tuần tự trên Chrome dùng chung.
        /// Nếu autoRepeat = true sẽ tự động lặp lại từ bài đầu tiên sau khoảng nghỉ giữa các vòng.
        /// </summary>
        public async Task PostTemplatesSequentiallyAsync(
            IReadOnlyList<AutoPostBatchEntry> initialEntries,
            string browserChannel,
            bool autoRepeat,
            int repeatIntervalMinutes,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null,
            Func<string, AutoPostRunPayload?>? updatedPayloadResolver = null,
            Func<IReadOnlyList<AutoPostBatchEntry>>? nextCycleEntriesResolver = null)
        {
            if (initialEntries == null || initialEntries.Count == 0)
                throw new InvalidOperationException("Không có bài đăng hợp lệ nào trong danh sách để chạy.");

            var sessionIdentity = initialEntries[0].Identity;
            var conflict = initialEntries.FirstOrDefault(e => !FacebookSessionCoordinator.AreSameIdentity(e.Identity, sessionIdentity));
            if (conflict != null)
            {
                throw new InvalidOperationException(
                    $"Không được phép chạy Auto Poster với nhiều tư cách khác nhau!\n" +
                    $"• '{initialEntries[0].TemplateName}': {sessionIdentity.DisplayName}\n" +
                    $"• '{conflict.TemplateName}': {conflict.Identity.DisplayName}\n" +
                    $"Hãy chỉ tích các mẫu bài đăng thuộc CÙNG 1 tư cách.");
            }

            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Auto Poster", sessionIdentity, browserChannel, out var lease, out string joinErr))
                throw new InvalidOperationException(joinErr);

            await using (lease!)
            {
                int initialTotalPosts = initialEntries.Sum(e => e.TargetGroups.Count);
                if (lease.IsReusingRunningBrowser)
                {
                    log($"♻ Tận dụng Chrome đang hoạt động ({sessionIdentity.DisplayName}) — Auto Poster đã vào hàng đợi chung.");
                    controller?.ReportProgress(0, Math.Max(1, initialTotalPosts), "Đã vào hàng đợi Chrome dùng chung...", isIndeterminate: true);
                }
                else
                {
                    controller?.ReportProgress(0, Math.Max(1, initialTotalPosts), "Đang mở trình duyệt Facebook...", isIndeterminate: true);
                }

                int cycle = 0;
                bool lastTurnDryRun = initialEntries[0].Payload.DryRun;
                var appliedRevisionByTemplate = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                var cycleEntries = initialEntries;
                TimeSpan nextWait = TimeSpan.Zero;

                while (!ct.IsCancellationRequested)
                {
                    cycle++;
                    if (cycle > 1 && nextCycleEntriesResolver != null)
                    {
                        var refreshed = nextCycleEntriesResolver();
                        if (refreshed != null && refreshed.Count > 0)
                        {
                            cycleEntries = refreshed;
                        }
                    }

                    int totalPostsInCycle = cycleEntries.Sum(e => e.TargetGroups.Count);
                    if (totalPostsInCycle == 0)
                    {
                        log("⚠ Không còn nhóm hợp lệ nào trong vòng hiện tại. Dừng chiến dịch.");
                        break;
                    }

                    string cyclePrefix = autoRepeat ? $"Vòng #{cycle} | " : string.Empty;
                    log($"=== {cyclePrefix}BẮT ĐẦU CHUỖI {cycleEntries.Count} BÀI ĐĂNG ({totalPostsInCycle} lượt nhóm • {sessionIdentity.DisplayName}) ===");

                    int completedInCycle = 0;

                    for (int entryIdx = 0; entryIdx < cycleEntries.Count; entryIdx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, null, log, ct);

                        var entry = cycleEntries[entryIdx];
                        if (entry.TargetGroups.Count == 0)
                        {
                            log($"[{cyclePrefix}Bài {entryIdx + 1}/{cycleEntries.Count}] Bỏ qua '{entry.TemplateName}' vì chưa chọn nhóm nào.");
                            continue;
                        }

                        log($"--- [{cyclePrefix}Bài {entryIdx + 1}/{cycleEntries.Count}] '{entry.TemplateName}' | Tư cách: {entry.Identity.DisplayName} | {entry.TargetGroups.Count} nhóm ---");

                        for (int gIdx = 0; gIdx < entry.TargetGroups.Count; gIdx++)
                        {
                            ct.ThrowIfCancellationRequested();
                            await WaitIfPausedAsync(controller, null, log, ct);

                            var group = entry.TargetGroups[gIdx];
                            int capturedCycle = cycle;
                            int capturedEntryIdx = entryIdx;
                            int capturedGIdx = gIdx;
                            int capturedCompleted = completedInCycle;
                            int minSecForNext = Math.Max(5, entry.Payload.MinDelaySeconds);
                            int maxSecForNext = Math.Max(minSecForNext, entry.Payload.MaxDelaySeconds);

                            string stepLabel = $"{cyclePrefix}Bài {capturedEntryIdx + 1}/{cycleEntries.Count} ({entry.TemplateName}) • Nhóm {capturedGIdx + 1}/{entry.TargetGroups.Count}";

                            await lease.EnqueueAndWaitAsync(
                                $"{stepLabel}: {group.GroupName}",
                                nextWait,
                                async (page, workCt) =>
                                {
                                    var turnPayload = updatedPayloadResolver?.Invoke(entry.TemplateId) ?? entry.Payload;
                                    var turnImages = turnPayload.OrderedImagePaths.Where(File.Exists).ToList();
                                    lastTurnDryRun = turnPayload.DryRun;
                                    minSecForNext = Math.Max(5, turnPayload.MinDelaySeconds);
                                    maxSecForNext = Math.Max(minSecForNext, turnPayload.MaxDelaySeconds);

                                    if (appliedRevisionByTemplate.TryGetValue(entry.TemplateId, out int prevRev))
                                    {
                                        if (turnPayload.Revision != prevRev)
                                        {
                                            appliedRevisionByTemplate[entry.TemplateId] = turnPayload.Revision;
                                            log($"🔄 Áp dụng nội dung mới (bản #{turnPayload.Revision}) cho bài '{entry.TemplateName}' từ nhóm [{capturedGIdx + 1}/{entry.TargetGroups.Count}]: " +
                                                $"{turnPayload.Content.Length} ký tự, {turnImages.Count} ảnh, nghỉ {turnPayload.MinDelaySeconds}–{turnPayload.MaxDelaySeconds}s, " +
                                                $"{(turnPayload.DryRun ? "Dry Run" : "Đăng thật")}.");
                                        }
                                    }
                                    else
                                    {
                                        appliedRevisionByTemplate[entry.TemplateId] = turnPayload.Revision;
                                        int missing = turnPayload.OrderedImagePaths.Count - turnImages.Count;
                                        if (missing > 0)
                                        {
                                            log($"Cảnh báo ({entry.TemplateName}): Bỏ qua {missing} ảnh không còn tồn tại trên đĩa.");
                                        }
                                    }

                                    group.LastPostStatus = autoRepeat ? $"[V{capturedCycle}] Đang xử lý..." : "Đang xử lý...";
                                    controller?.ReportProgress(capturedCompleted, totalPostsInCycle, $"[{stepLabel}] Đang đăng: {group.GroupName}");
                                    log($"[{stepLabel}] Đang vào nhóm: {group.GroupName}");

                                    try
                                    {
                                        await PostSingleGroupAsync(page, group, turnPayload.Content, turnImages, turnPayload.DryRun, log, workCt);
                                        group.LastPostStatus = turnPayload.DryRun
                                            ? (autoRepeat ? $"[V{capturedCycle}] Đã điền thử" : "Đã điền thử (Dry Run)")
                                            : (autoRepeat ? $"[V{capturedCycle}] Đã đăng" : "Đã đăng");
                                        log($"[{stepLabel}] Thành công: {group.GroupName}");
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        group.LastPostStatus = "Đã hủy";
                                        throw;
                                    }
                                    catch (Exception ex)
                                    {
                                        group.LastPostStatus = autoRepeat ? $"[V{capturedCycle}] Lỗi" : "Lỗi";
                                        log($"[{stepLabel}] LỖI tại nhóm '{group.GroupName}': {ex.Message}");
                                    }
                                },
                                log,
                                waitMsg => controller?.ReportProgress(capturedCompleted, totalPostsInCycle, $"{cyclePrefix}{waitMsg}"),
                                controller,
                                ct);

                            completedInCycle++;
                            controller?.ReportProgress(completedInCycle, totalPostsInCycle, $"[{stepLabel}] Xong: {group.GroupName}");

                            bool hasMorePostsInCycle = completedInCycle < totalPostsInCycle;
                            if (hasMorePostsInCycle)
                            {
                                int waitSeconds = Random.Shared.Next(minSecForNext, maxSecForNext + 1);
                                nextWait = TimeSpan.FromSeconds(waitSeconds);
                                log($"Đã xếp lượt {completedInCycle + 1}/{totalPostsInCycle} vào hàng đợi (trọng số chờ {waitSeconds}s)...");
                            }
                        }
                    }

                    log($"=== {cyclePrefix}HOÀN TẤT {cycleEntries.Count} BÀI ĐĂNG ({completedInCycle}/{totalPostsInCycle} lượt nhóm) ===");

                    if (!autoRepeat)
                    {
                        break;
                    }

                    int cycleWaitSec = repeatIntervalMinutes > 0
                        ? repeatIntervalMinutes * 60
                        : Math.Max(10, cycleEntries[0].Payload.MinDelaySeconds);
                    nextWait = TimeSpan.FromSeconds(cycleWaitSec);
                    log($"🔁 Tự động lặp lại: Đã xếp Vòng #{cycle + 1} vào hàng đợi sau {(repeatIntervalMinutes > 0 ? $"{repeatIntervalMinutes} phút" : $"{cycleWaitSec} giây")}...");
                }

                if (!autoRepeat && lastTurnDryRun && !lease.HasOtherActiveFeatures)
                {
                    controller?.ReportProgress(initialTotalPosts, initialTotalPosts, "Dry Run hoàn tất — giữ trình duyệt 10s để kiểm tra...");
                    log("Chế độ chạy thử (Dry Run) đã hoàn tất. Giữ cửa sổ mở 10 giây để bạn kiểm tra...");
                    await Task.Delay(10000, ct);
                }
            }
        }

        private async Task PostSingleGroupAsync(
            IPage page,
            FacebookGroupItem group,
            string content,
            IReadOnlyList<string> orderedImages,
            bool dryRun,
            Action<string> log,
            CancellationToken ct)
        {
            await page.GotoAsync(group.GroupUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            // 0. Nếu vừa vào nhóm đã hiện popup quy tắc / xác nhận (chưa bấm tạo bài viết) thì xử lý trước
            await DismissPreComposerModalsAsync(page, log, ct);

            // 1. Tìm nút mở khung tạo bài viết
            bool opened = await TryClickComposerTriggerAsync(page);
            if (!opened)
            {
                throw new Exception("Không tìm thấy khung tạo bài viết (có thể tài khoản/Fanpage chưa tham gia nhóm hoặc bị hạn chế đăng).");
            }

            // 2. Xử lý các bước xác thực/xác nhận của nhóm (Xác nhận, Tiếp, Đã hiểu, Đồng ý quy tắc...) cho đến khi hiện khung nhập bài
            var (dialog, initialTextbox) = await WaitForComposerHandlingVerificationAsync(page, log, ct);

            // 3. Tải hình ảnh theo ĐÚNG THỨ TỰ đã kéo thả
            if (orderedImages.Count > 0)
            {
                log($"Đang tải {orderedImages.Count} hình ảnh (#1 -> #{orderedImages.Count})...");

                var fileInput = await FindImageFileInputAsync(dialog, page);

                if (fileInput == null)
                {
                    var photoBtn = dialog
                        .Locator("[aria-label='Ảnh/video'], [aria-label='Photo/video'], [aria-label='Thêm ảnh/video'], [aria-label='Add photos/videos']")
                        .Or(dialog.Locator("[role='button'], button")
                            .Filter(new LocatorFilterOptions
                            {
                                HasTextRegex = new Regex("Ảnh/video|Photo/video|Thêm ảnh|Add photos", RegexOptions.IgnoreCase)
                            }))
                        .First;

                    if (await photoBtn.CountAsync() > 0 && await photoBtn.IsVisibleAsync())
                    {
                        await photoBtn.ClickAsync();
                        await Task.Delay(1200, ct);
                        fileInput = await FindImageFileInputAsync(dialog, page);
                    }
                }

                if (fileInput == null)
                    throw new Exception("Không tìm thấy input[type='file'] cả trong modal lẫn trên trang hiện tại.");

                await fileInput.SetInputFilesAsync(orderedImages.ToArray());

                var editorInDialog = await FindComposerTextboxInDialogAsync(dialog);
                if (editorInDialog != null)
                    await editorInDialog.ClickAsync();

                int waitUploadMs = Math.Min(25000, 2500 + orderedImages.Count * 1000);
                await Task.Delay(waitUploadMs, ct);
            }

            // 4. Nhập nội dung bài viết (giữ nguyên xuống dòng)
            log($"Nhập nội dung dài {content.Length} ký tự");
            if (!string.IsNullOrWhiteSpace(content))
            {
                // Tìm lại dialog & textbox sau khi upload ảnh (phòng trường hợp DOM render lại)
                dialog = await GetComposerDialogAsync(page) ?? dialog;
                ILocator? textbox = await FindComposerTextboxInDialogAsync(dialog) ?? initialTextbox;

                if (textbox == null || !await textbox.IsVisibleAsync())
                {
                    var textboxCandidates = new[]
                    {
                        dialog.Locator("[data-lexical-editor='true'][role='textbox']").Last,
                        dialog.Locator("[role='textbox'][contenteditable='true']").Last,
                        page.Locator("[role='main'] [data-lexical-editor='true'][role='textbox']").Last
                    };

                    textbox = null;
                    foreach (var candidate in textboxCandidates)
                    {
                        try
                        {
                            await candidate.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
                            textbox = candidate;
                            break;
                        }
                        catch
                        {
                            // Thử selector kế tiếp
                        }
                    }
                }

                if (textbox == null)
                {
                    log("Không tìm thấy ô nhập nội dung (có thể nhóm yêu cầu duyệt/chọn chủ đề hoặc chặn đăng bằng Fanpage)");
                    throw new Exception("Không tìm thấy ô nhập nội dung (có thể nhóm yêu cầu duyệt/chọn chủ đề hoặc chặn đăng bằng Fanpage).");
                }

                // Đảm bảo focus đúng vào ô nhập nội dung trước khi gõ (đặc biệt khi không có ảnh hoặc vừa bấm qua bước xác nhận)
                await textbox.ScrollIntoViewIfNeededAsync();
                await textbox.ClickAsync();
                await Task.Delay(300, ct);

                string[] lines = content.Replace("\r\n", "\n").Split('\n');
                for (int idx = 0; idx < lines.Length; idx++)
                {
                    string textContent = lines[idx];
                    if (!string.IsNullOrEmpty(textContent))
                    {
                        log($"Dòng {idx}: {textContent}");
                        await page.Keyboard.TypeAsync(textContent, new KeyboardTypeOptions { Delay = 20 });
                    }

                    if (idx < lines.Length - 1)
                    {
                        await page.Keyboard.DownAsync("Shift");
                        await page.Keyboard.PressAsync("Enter");
                        await page.Keyboard.UpAsync("Shift");
                    }
                }
                await Task.Delay(8000, ct);
            }

            // 5. Bấm nút Đăng (nếu không phải chế độ Dry Run)
            if (dryRun)
            {
                log("[Dry Run] Đã điền nội dung và ảnh, bỏ qua bước bấm nút Đăng.");
                return;
            }

            // Tìm đúng dialog chứa khung đăng (ưu tiên dialog có textbox)
            var activeDialog = await GetComposerDialogAsync(page) ?? dialog;

            // Một số nhóm có thêm bước trung gian ("Tiếp" / "Tiếp tục" / "Xác nhận") trước khi hiện nút "Đăng"
            ILocator? postButton = null;
            for (int step = 0; step < 3; step++)
            {
                ct.ThrowIfCancellationRequested();
                activeDialog = await GetComposerDialogAsync(page) ?? await GetTopVisibleDialogAsync(page) ?? dialog;

                var candidatePostBtn = BuildPostButtonLocator(activeDialog);
                try
                {
                    await candidatePostBtn.WaitForAsync(new LocatorWaitForOptions
                    {
                        State = WaitForSelectorState.Visible,
                        Timeout = step == 0 ? 8000 : 6000
                    });
                    postButton = candidatePostBtn;
                    break;
                }
                catch
                {
                    // Chưa thấy nút Đăng -> kiểm tra xem có nút chuyển bước ("Tiếp" / "Tiếp tục" / "Xác nhận") không
                    var stepClicked = await TryClickDialogButtonAsync(activeDialog, ComposerStepNextButtonRegex, ct);
                    if (stepClicked != null)
                    {
                        log($"Đã bấm nút chuyển bước '{stepClicked}' trước khi đăng bài...");
                        await Task.Delay(1500, ct);
                        continue;
                    }
                    break;
                }
            }

            if (postButton == null)
            {
                var dump = await DumpDialogButtonsAsync(activeDialog);
                throw new Exception("Không tìm thấy nút Đăng. Các nút trong dialog: " + string.Join(" | ", dump.Take(25)));
            }

            await postButton.ScrollIntoViewIfNeededAsync();
            await postButton.ClickAsync();
            log("Đã bấm nút Đăng, đang chờ phản hồi từ Facebook...");

            // 6. Xử lý các hộp thoại xác nhận / thông báo xuất hiện SAU khi bấm Đăng (nếu có)
            await HandlePostSubmitConfirmationDialogsAsync(page, log, ct);
        }

        private static ILocator BuildPostButtonLocator(ILocator activeDialog)
        {
            return activeDialog
                .Locator("[aria-label='Đăng']:not([aria-disabled='true']), [aria-label='Post']:not([aria-disabled='true']), [aria-label='Đăng bài']:not([aria-disabled='true']), [aria-label='Gửi']:not([aria-disabled='true'])")
                .Or(activeDialog.Locator("[role='button']:not([aria-disabled='true']), button:not([disabled])")
                    .Filter(new LocatorFilterOptions
                    {
                        HasTextRegex = new Regex("^(Đăng|Đăng bài|Đăng lên nhóm|Gửi|Gửi duyệt|Gửi bài|Post|Submit)$", RegexOptions.IgnoreCase)
                    }))
                .Last;
        }

        private static async Task<bool> TryClickComposerTriggerAsync(IPage page)
        {
            var composerTriggers = new[]
            {
                page.GetByRole(AriaRole.Button, new() { NameRegex = ComposerTriggerRegex }),
                page.Locator("[role='main'] [role='button'], [role='main'] span")
                    .Filter(new LocatorFilterOptions { HasTextRegex = ComposerTriggerRegex })
            };

            foreach (var trigger in composerTriggers)
            {
                try
                {
                    if (await trigger.CountAsync() > 0 && await trigger.First.IsVisibleAsync())
                    {
                        await trigger.First.ScrollIntoViewIfNeededAsync();
                        await trigger.First.ClickAsync();
                        return true;
                    }
                }
                catch
                {
                    // Thử trigger kế tiếp
                }
            }

            return false;
        }

        /// <summary>
        /// Nếu vừa vào trang nhóm đã có popup chào mừng/quy tắc/xác nhận che màn hình thì tự bấm qua trước khi mở khung đăng.
        /// </summary>
        private static async Task DismissPreComposerModalsAsync(IPage page, Action<string> log, CancellationToken ct)
        {
            for (int step = 0; step < 5; step++)
            {
                ct.ThrowIfCancellationRequested();
                var topDialog = await GetTopVisibleDialogAsync(page);
                if (topDialog == null) return;

                if (await FindComposerTextboxInDialogAsync(topDialog) != null)
                    return;

                string? clicked = await TryAdvanceVerificationDialogAsync(topDialog, allowSecondaryDismiss: true, log, ct);
                if (clicked == null) return;

                log($"Phát hiện hộp thoại xác nhận khi vào nhóm — đã bấm '{clicked}' (bước {step + 1}).");
                await Task.Delay(1200, ct);
            }
        }

        /// <summary>
        /// Lặp xử lý các bước xác thực/xác nhận của nhóm (tick đồng ý quy tắc, bấm Xác nhận / Tiếp / Tiếp tục / Đã hiểu / OK...)
        /// cho đến khi khung nhập nội dung bài viết thực sự sẵn sàng.
        /// </summary>
        private static async Task<(ILocator ComposerDialog, ILocator Textbox)> WaitForComposerHandlingVerificationAsync(
            IPage page,
            Action<string> log,
            CancellationToken ct)
        {
            // Chờ hộp thoại đầu tiên xuất hiện (tối đa 6 giây)
            ILocator? firstDialog = null;
            for (int wait = 0; wait < 12; wait++)
            {
                ct.ThrowIfCancellationRequested();
                firstDialog = await GetTopVisibleDialogAsync(page);
                if (firstDialog != null) break;
                await Task.Delay(500, ct);
            }

            // Chờ ngắn để React mount xong nội dung modal (hoặc overlay xác nhận đè lên trên)
            await Task.Delay(1200, ct);

            const int maxSteps = 12;
            int verificationSteps = 0;
            int reopenAttempts = 0;
            int idleRetries = 0;
            string? lastClickSignature = null;
            int sameSignatureCount = 0;

            for (int step = 0; step < maxSteps; step++)
            {
                ct.ThrowIfCancellationRequested();

                var topDialog = await GetTopVisibleDialogAsync(page);
                if (topDialog == null)
                {
                    // Một số nhóm sau khi bấm Xác nhận/Đã hiểu sẽ đóng hẳn modal và quay về trang nhóm -> cần bấm mở khung tạo bài viết lại
                    if (reopenAttempts < 2)
                    {
                        reopenAttempts++;
                        if (verificationSteps > 0)
                        {
                            log("Hộp thoại xác thực đã đóng — đang bấm mở lại khung tạo bài viết...");
                        }

                        if (await TryClickComposerTriggerAsync(page))
                        {
                            await Task.Delay(1800, ct);
                            idleRetries = 0;
                            continue;
                        }
                    }

                    if (idleRetries < 3)
                    {
                        idleRetries++;
                        await Task.Delay(1000, ct);
                        continue;
                    }

                    throw new Exception("Hộp thoại tạo bài viết không xuất hiện sau khi xử lý bước xác thực.");
                }

                // Kiểm tra xem dialog trên cùng đã là khung soạn bài viết chưa
                var textbox = await FindComposerTextboxInDialogAsync(topDialog);
                if (textbox != null)
                {
                    // Nếu ngay trong khung đăng bài có banner/tooltip "Đã hiểu" / "Got it" thì bấm đóng luôn
                    var inlineAck = await TryClickDialogButtonAsync(topDialog, InlineAckButtonRegex, ct);
                    if (inlineAck != null)
                    {
                        log($"Đã bấm nút thông báo '{inlineAck}' trên khung tạo bài viết.");
                        await Task.Delay(1000, ct);
                        continue;
                    }

                    // Kiểm tra lại textbox vẫn visible trên dialog hiện tại
                    var confirmedTextbox = await FindComposerTextboxInDialogAsync(topDialog);
                    if (confirmedTextbox != null)
                    {
                        return (topDialog, confirmedTextbox);
                    }
                }

                // Dialog trên cùng CHƯA có ô nhập bài -> ưu tiên kiểm tra xem có nút xác thực/xác nhận cần bấm không
                string dialogFingerprint = await GetDialogFingerprintAsync(topDialog);
                string? clickedLabel = await TryAdvanceVerificationDialogAsync(topDialog, allowSecondaryDismiss: true, log, ct);

                if (clickedLabel != null)
                {
                    string clickSig = $"{clickedLabel}||{dialogFingerprint}";
                    if (string.Equals(clickSig, lastClickSignature, StringComparison.Ordinal))
                    {
                        sameSignatureCount++;
                        if (sameSignatureCount >= 2)
                        {
                            var dump = await DumpDialogButtonsAsync(topDialog);
                            throw new Exception($"Đã bấm nút '{clickedLabel}' nhưng hộp thoại xác thực không chuyển bước (có thể nhóm yêu cầu thao tác thủ công). Các nút hiện có: {string.Join(" | ", dump.Take(20))}");
                        }
                    }
                    else
                    {
                        lastClickSignature = clickSig;
                        sameSignatureCount = 0;
                    }

                    verificationSteps++;
                    idleRetries = 0;
                    log($"Nhóm yêu cầu xác thực/xác nhận — đã bấm nút '{clickedLabel}' (bước {verificationSteps})...");
                    await Task.Delay(1500, ct);
                    continue;
                }

                // Nếu dialog trên cùng không có nút xác nhận nào (vd: thanh header/popup phụ của Facebook),
                // kiểm tra xem khung soạn bài viết thực sự đã mở sẵn chưa
                var existingComposer = await GetComposerDialogAsync(page);
                if (existingComposer != null)
                {
                    var existingInlineAck = await TryClickDialogButtonAsync(existingComposer, InlineAckButtonRegex, ct);
                    if (existingInlineAck != null)
                    {
                        log($"Đã bấm nút thông báo '{existingInlineAck}' trên khung tạo bài viết.");
                        await Task.Delay(1000, ct);
                        continue;
                    }

                    var existingTextbox = await FindComposerTextboxInDialogAsync(existingComposer);
                    if (existingTextbox != null)
                    {
                        return (existingComposer, existingTextbox);
                    }
                }

                // Chưa thấy nút xác nhận lẫn ô nhập bài -> có thể modal đang tải nội dung
                idleRetries++;
                if (idleRetries <= 4)
                {
                    await Task.Delay(1000, ct);
                    continue;
                }

                var buttonsDump = await DumpDialogButtonsAsync(topDialog);
                throw new Exception("Nhóm hiển thị hộp thoại xác thực không tự xử lý được trước khi mở khung đăng bài. Các nút đang hiển thị: " + string.Join(" | ", buttonsDump.Take(20)));
            }

            var finalDialog = await GetTopVisibleDialogAsync(page);
            if (finalDialog != null)
            {
                var tb = await FindComposerTextboxInDialogAsync(finalDialog);
                if (tb != null) return (finalDialog, tb);

                var dump = await DumpDialogButtonsAsync(finalDialog);
                throw new Exception("Đã vượt quá số bước xác thực tối đa nhưng vẫn chưa đến được khung đăng bài. Các nút đang hiển thị: " + string.Join(" | ", dump.Take(20)));
            }

            throw new Exception("Không mở được khung tạo bài viết sau khi xử lý xác thực nhóm.");
        }

        /// <summary>
        /// Xử lý các hộp thoại xác nhận/thông báo xuất hiện SAU khi bấm nút Đăng (ví dụ: Xác nhận, Vẫn đăng, Tiếp, Đã hiểu...).
        /// </summary>
        private static async Task HandlePostSubmitConfirmationDialogsAsync(IPage page, Action<string> log, CancellationToken ct)
        {
            // Chờ phản hồi ban đầu từ Facebook
            await Task.Delay(2500, ct);

            for (int step = 0; step < 4; step++)
            {
                ct.ThrowIfCancellationRequested();
                var topDialog = await GetTopVisibleDialogAsync(page);
                if (topDialog == null)
                {
                    return;
                }

                // Nếu dialog vẫn đang là khung soạn bài đang gửi (có ô textbox), chờ thêm một nhịp xem nó đóng hay hiện modal mới
                if (await FindComposerTextboxInDialogAsync(topDialog) != null)
                {
                    await Task.Delay(1500, ct);
                    continue;
                }

                // Tick checkbox đồng ý nếu modal sau khi đăng yêu cầu
                await CheckAndTickAgreementCheckboxesAsync(topDialog, forceTickAllUnchecked: false, log, ct);

                var clicked = await TryClickDialogButtonAsync(topDialog, PostSubmitConfirmButtonRegex, ct);
                if (clicked == null)
                {
                    // Nếu nút bị disable do chưa tích checkbox thì thử tích rồi bấm lại
                    if (await HasDisabledMatchingButtonAsync(topDialog, PostSubmitConfirmButtonRegex))
                    {
                        bool ticked = await CheckAndTickAgreementCheckboxesAsync(topDialog, forceTickAllUnchecked: true, log, ct);
                        if (ticked)
                        {
                            await Task.Delay(500, ct);
                            clicked = await TryClickDialogButtonAsync(topDialog, PostSubmitConfirmButtonRegex, ct);
                        }
                    }
                }

                if (clicked == null)
                {
                    return;
                }

                log($"Đã bấm nút xác nhận sau khi đăng: '{clicked}'...");
                await Task.Delay(1800, ct);
            }
        }

        /// <summary>
        /// Thử xử lý 1 bước trong hộp thoại xác thực/quy tắc: tích checkbox đồng ý nếu cần, sau đó bấm nút xác nhận/tiếp/đã hiểu.
        /// </summary>
        private static async Task<string?> TryAdvanceVerificationDialogAsync(
            ILocator dialog,
            bool allowSecondaryDismiss,
            Action<string> log,
            CancellationToken ct)
        {
            // 1. Nếu có checkbox quy tắc/đồng ý rõ ràng thì tích trước
            bool tickedByContext = await CheckAndTickAgreementCheckboxesAsync(dialog, forceTickAllUnchecked: false, log, ct);
            if (tickedByContext)
            {
                await Task.Delay(400, ct);
            }

            // 2. Thử tìm & bấm nút xác nhận chính (đang enabled)
            string? clicked = await TryClickDialogButtonAsync(dialog, PrimaryConfirmButtonRegex, ct);
            if (clicked != null)
            {
                return clicked;
            }

            // 3. Nếu nút xác nhận chính đang bị vô hiệu hóa -> thử tích toàn bộ checkbox chưa chọn trong dialog xác thực rồi bấm lại
            if (await HasDisabledMatchingButtonAsync(dialog, PrimaryConfirmButtonRegex))
            {
                bool tickedAny = await CheckAndTickAgreementCheckboxesAsync(dialog, forceTickAllUnchecked: true, log, ct);
                if (tickedAny)
                {
                    await Task.Delay(500, ct);
                    clicked = await TryClickDialogButtonAsync(dialog, PrimaryConfirmButtonRegex, ct);
                    if (clicked != null)
                    {
                        return clicked;
                    }
                }
            }

            // 4. Fallback: nút bỏ qua / để sau (khi không có nút xác nhận chính)
            if (allowSecondaryDismiss)
            {
                clicked = await TryClickDialogButtonAsync(dialog, SecondaryDismissButtonRegex, ct);
                if (clicked != null)
                {
                    return clicked;
                }
            }

            return null;
        }

        private static async Task<ILocator?> GetTopVisibleDialogAsync(IPage page)
        {
            // Lấy các dialog top-level đang hiển thị, bỏ qua dialog con lồng bên trong (vd: thanh header 'Tạo bài viết' của Facebook)
            int[]? visibleTopLevelIndices;
            try
            {
                visibleTopLevelIndices = await page.EvaluateAsync<int[]>(@"() => {
                    const all = Array.from(document.querySelectorAll('[role=""dialog""], [role=""alertdialog""]'));
                    const excludedAria = /^(Đoạn chat|Chat with|Messenger|Thông báo|Notifications|Menu|Tài khoản|Account)/i;
                    const isVisible = el => {
                        const r = el.getBoundingClientRect();
                        const s = window.getComputedStyle(el);
                        return r.width > 50 && r.height > 50 &&
                               s.visibility !== 'hidden' &&
                               s.display !== 'none' &&
                               parseFloat(s.opacity || '1') > 0;
                    };
                    const result = [];
                    for (let i = 0; i < all.length; i++) {
                        const d = all[i];
                        if (!isVisible(d)) continue;
                        const aria = (d.getAttribute('aria-label') || '').trim();
                        if (aria && excludedAria.test(aria)) continue;

                        let parent = d.parentElement;
                        let nestedInVisibleDialog = false;
                        while (parent) {
                            const role = parent.getAttribute && parent.getAttribute('role');
                            if ((role === 'dialog' || role === 'alertdialog') && isVisible(parent)) {
                                nestedInVisibleDialog = true;
                                break;
                            }
                            parent = parent.parentElement;
                        }
                        if (nestedInVisibleDialog) continue;

                        result.push(i);
                    }
                    return result;
                }");
            }
            catch
            {
                return null;
            }

            if (visibleTopLevelIndices == null || visibleTopLevelIndices.Length == 0)
                return null;

            var dialogs = page.Locator("[role='dialog'], [role='alertdialog']");
            return dialogs.Nth(visibleTopLevelIndices[^1]);
        }

        private static async Task<ILocator?> GetComposerDialogAsync(IPage page)
        {
            var dialogs = page.Locator("[role='dialog']");
            int count = await dialogs.CountAsync();
            for (int i = count - 1; i >= 0; i--)
            {
                var d = dialogs.Nth(i);
                try
                {
                    if (!await d.IsVisibleAsync()) continue;
                    string aria = (await d.GetAttributeAsync("aria-label")) ?? string.Empty;
                    if (!string.IsNullOrEmpty(aria) && ExcludedDialogAriaRegex.IsMatch(aria))
                        continue;

                    if (await FindComposerTextboxInDialogAsync(d) != null)
                        return d;
                }
                catch
                {
                    // Bỏ qua nếu DOM thay đổi
                }
            }

            return null;
        }

        private static async Task<ILocator?> FindComposerTextboxInDialogAsync(ILocator dialog)
        {
            var candidates = dialog.Locator("[data-lexical-editor='true'][role='textbox'], [role='textbox'][contenteditable='true']");
            int count = await candidates.CountAsync();
            for (int i = count - 1; i >= 0; i--)
            {
                var tb = candidates.Nth(i);
                try
                {
                    if (!await tb.IsVisibleAsync()) continue;
                    string aria = (await tb.GetAttributeAsync("aria-label")) ?? string.Empty;
                    if (!string.IsNullOrEmpty(aria) && ExcludedTextboxAriaRegex.IsMatch(aria))
                        continue;

                    var box = await tb.BoundingBoxAsync();
                    if (box != null && box.Width > 50 && box.Height > 15)
                    {
                        return tb;
                    }
                }
                catch
                {
                    // Bỏ qua nếu element vừa thay đổi
                }
            }

            return null;
        }

        private static async Task<DialogButtonCandidate[]> GetDialogButtonsAsync(ILocator dialog)
        {
            try
            {
                var buttons = await dialog.EvaluateAsync<DialogButtonCandidate[]>(@"el => {
                    const nodes = Array.from(el.querySelectorAll('[role=""button""], button'));
                    return nodes.map((b, idx) => {
                        const rect = b.getBoundingClientRect();
                        const style = window.getComputedStyle(b);
                        const visible = rect.width > 0 && rect.height > 0 &&
                                        style.visibility !== 'hidden' &&
                                        style.display !== 'none' &&
                                        parseFloat(style.opacity || '1') > 0;
                        const text = (b.innerText || '').trim().replace(/\s+/g, ' ');
                        const ariaLabel = (b.getAttribute('aria-label') || '').trim().replace(/\s+/g, ' ');
                        const disabled = b.getAttribute('aria-disabled') === 'true' ||
                                         b.hasAttribute('disabled') ||
                                         Boolean(b.disabled);
                        return { index: idx, text, ariaLabel, disabled, visible };
                    });
                }");
                return buttons ?? Array.Empty<DialogButtonCandidate>();
            }
            catch
            {
                return Array.Empty<DialogButtonCandidate>();
            }
        }

        private static bool MatchesButtonPattern(DialogButtonCandidate btn, Regex pattern)
        {
            if (!string.IsNullOrEmpty(btn.Text) && btn.Text.Length <= 80 && pattern.IsMatch(btn.Text))
                return true;
            if (!string.IsNullOrEmpty(btn.AriaLabel) && btn.AriaLabel.Length <= 80 && pattern.IsMatch(btn.AriaLabel))
                return true;
            return false;
        }

        private static async Task<bool> HasDisabledMatchingButtonAsync(ILocator dialog, Regex pattern)
        {
            var buttons = await GetDialogButtonsAsync(dialog);
            return buttons.Any(b => b.Visible && b.Disabled && MatchesButtonPattern(b, pattern));
        }

        private static async Task<string?> TryClickDialogButtonAsync(ILocator dialog, Regex pattern, CancellationToken ct)
        {
            var buttons = await GetDialogButtonsAsync(dialog);
            // Quét từ cuối lên đầu vì nút hành động chính trong modal Facebook thường nằm ở góc dưới bên phải (cuối DOM)
            for (int i = buttons.Length - 1; i >= 0; i--)
            {
                ct.ThrowIfCancellationRequested();
                var candidate = buttons[i];
                if (!candidate.Visible || candidate.Disabled) continue;
                if (!MatchesButtonPattern(candidate, pattern)) continue;

                var locator = dialog.Locator("[role='button'], button").Nth(candidate.Index);
                try
                {
                    await locator.ScrollIntoViewIfNeededAsync(new LocatorScrollIntoViewIfNeededOptions { Timeout = 3000 });
                    await locator.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                    return candidate.DisplayLabel;
                }
                catch
                {
                    // Thử fallback force click nếu có lớp phủ trang trí nhẹ
                    try
                    {
                        await locator.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 3000 });
                        return candidate.DisplayLabel;
                    }
                    catch
                    {
                        // Thử nút khớp kế tiếp nếu có
                    }
                }
            }

            return null;
        }

        private static async Task<bool> CheckAndTickAgreementCheckboxesAsync(
            ILocator dialog,
            bool forceTickAllUnchecked,
            Action<string> log,
            CancellationToken ct)
        {
            DialogCheckboxCandidate[] checkboxes;
            try
            {
                checkboxes = await dialog.EvaluateAsync<DialogCheckboxCandidate[]>(@"el => {
                    const nodes = Array.from(el.querySelectorAll('input[type=""checkbox""], [role=""checkbox""]'));
                    return nodes.map((cb, idx) => {
                        const isInput = cb.tagName === 'INPUT';
                        const checked = isInput ? Boolean(cb.checked) : cb.getAttribute('aria-checked') === 'true';
                        const rect = cb.getBoundingClientRect();
                        const parentRect = cb.parentElement ? cb.parentElement.getBoundingClientRect() : rect;
                        const visible = (rect.width > 0 && rect.height > 0) || (parentRect.width > 0 && parentRect.height > 0);
                        const container = cb.closest('label') || (cb.parentElement && cb.parentElement.parentElement) || cb.parentElement || cb;
                        const contextText = ((container.innerText || '') + ' ' + (cb.getAttribute('aria-label') || '')).trim().replace(/\s+/g, ' ').slice(0, 250);
                        return { index: idx, checked, visible, contextText };
                    });
                }") ?? Array.Empty<DialogCheckboxCandidate>();
            }
            catch
            {
                return false;
            }

            bool tickedAny = false;
            var allCheckboxLocators = dialog.Locator("input[type='checkbox'], [role='checkbox']");

            foreach (var cb in checkboxes)
            {
                ct.ThrowIfCancellationRequested();
                if (!cb.Visible || cb.Checked) continue;

                bool shouldTick = forceTickAllUnchecked || AgreementCheckboxContextRegex.IsMatch(cb.ContextText);
                if (!shouldTick) continue;

                var cbLocator = allCheckboxLocators.Nth(cb.Index);
                try
                {
                    await cbLocator.ScrollIntoViewIfNeededAsync(new LocatorScrollIntoViewIfNeededOptions { Timeout = 3000 });
                    await cbLocator.ClickAsync(new LocatorClickOptions { Force = true, Timeout = 3000 });
                    tickedAny = true;
                    log("Đã tích chọn ô xác nhận điều khoản/quy tắc nhóm.");
                    await Task.Delay(250, ct);
                }
                catch
                {
                    // Fallback click qua JS nếu input ẩn bên dưới label tùy biến
                    try
                    {
                        await cbLocator.EvaluateAsync("el => el.click()");
                        tickedAny = true;
                        log("Đã tích chọn ô xác nhận điều khoản/quy tắc nhóm.");
                        await Task.Delay(250, ct);
                    }
                    catch
                    {
                        // Bỏ qua nếu không thể tương tác
                    }
                }
            }

            return tickedAny;
        }

        private static async Task<string> GetDialogFingerprintAsync(ILocator dialog)
        {
            try
            {
                return await dialog.EvaluateAsync<string>(@"el => (el.innerText || '').trim().replace(/\s+/g, ' ').slice(0, 200)");
            }
            catch
            {
                return string.Empty;
            }
        }

        private static async Task<string[]> DumpDialogButtonsAsync(ILocator dialog)
        {
            try
            {
                return await dialog.EvaluateAsync<string[]>(@"el => {
                    const btns = el.querySelectorAll('[role=""button""], button');
                    return Array.from(btns).map(b => {
                        const t = (b.innerText || '').trim().replace(/\s+/g, ' ');
                        const a = b.getAttribute('aria-label') || '';
                        const d = b.getAttribute('aria-disabled') || '';
                        return `[text='${t}', aria='${a}', disabled='${d}']`;
                    }).filter(s => s !== ""[text='', aria='', disabled='']"");
                }") ?? Array.Empty<string>();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }


        private static async Task<ILocator?> FindImageFileInputAsync(ILocator dialog, IPage page)
        {
            var candidates = new[]
            {
                dialog.Locator("input[type='file'][accept*='image']"),
                dialog.Locator("input[type='file']"),
                page.Locator("input[type='file'][accept*='image']"),
                page.Locator("input[type='file']")
            };

            foreach (var locator in candidates)
            {
                int count = await locator.CountAsync();
                if (count > 0)
                    return locator.Nth(count - 1);
            }

            return null;
        }
        private sealed class ProfileSwitchCandidate
        {
            [JsonPropertyName("index")]
            public int Index { get; set; }

            [JsonPropertyName("text")]
            public string Text { get; set; } = string.Empty;

            [JsonPropertyName("ariaLabel")]
            public string AriaLabel { get; set; } = string.Empty;

            [JsonPropertyName("profileName")]
            public string ProfileName { get; set; } = string.Empty;

            [JsonPropertyName("isSelected")]
            public bool IsSelected { get; set; }
        }

        private sealed class AccountMenuInfo
        {
            [JsonPropertyName("currentName")]
            public string CurrentName { get; set; } = string.Empty;

            [JsonPropertyName("quickSwitches")]
            public ProfileSwitchCandidate[] QuickSwitches { get; set; } = Array.Empty<ProfileSwitchCandidate>();
        }

        private sealed class ScriptSessionInfo
        {
            [JsonPropertyName("userId")]
            public string UserId { get; set; } = string.Empty;

            [JsonPropertyName("accountId")]
            public string AccountId { get; set; } = string.Empty;

            [JsonPropertyName("name")]
            public string Name { get; set; } = string.Empty;
        }

        private sealed class ActiveFacebookSessionInfo
        {
            public string PersonalUserId { get; set; } = string.Empty;
            public string ActivePageId { get; set; } = string.Empty;
            public string ActiveAccountId { get; set; } = string.Empty;
            public string ActiveName { get; set; } = string.Empty;
            public bool IsActingAsPage { get; set; }
        }

        private static bool IsGenericPersonalPlaceholder(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            string n = name.Trim();
            return n.Equals("Tài khoản cá nhân", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("Tài khoản cá nhân (Mặc định)", StringComparison.OrdinalIgnoreCase) ||
                   n.Equals("Personal Account", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeProfileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            return Regex.Replace(name.Trim(), @"\s+", " ");
        }

        private static bool ProfileNamesMatch(string? a, string? b)
        {
            string na = NormalizeProfileName(a);
            string nb = NormalizeProfileName(b);
            return !string.IsNullOrEmpty(na) && !string.IsNullOrEmpty(nb) &&
                   string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Đọc trạng thái tư cách thực tế của phiên Facebook bằng cookie chuẩn (c_user vs i_user)
        /// kết hợp CurrentUserInitialData (USER_ID vs ACCOUNT_ID).
        /// Khi đang ở tài khoản cá nhân: cookie i_user không tồn tại và ACCOUNT_ID == USER_ID.
        /// Khi đang ở chế độ Fanpage: cookie i_user != c_user hoặc ACCOUNT_ID != USER_ID.
        /// </summary>
        private static async Task<ActiveFacebookSessionInfo> GetFacebookSessionIdentityAsync(IPage page)
        {
            var info = new ActiveFacebookSessionInfo();

            try
            {
                var cookies = await page.Context.CookiesAsync(new[] { "https://www.facebook.com" });
                info.PersonalUserId = cookies.FirstOrDefault(c =>
                    string.Equals(c.Name, "c_user", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? string.Empty;
                info.ActivePageId = cookies.FirstOrDefault(c =>
                    string.Equals(c.Name, "i_user", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? string.Empty;
            }
            catch
            {
                // Bỏ qua nếu không đọc được cookie
            }

            try
            {
                var scriptInfo = await page.EvaluateAsync<ScriptSessionInfo>(@"() => {
                    try {
                        const scripts = document.querySelectorAll('script');
                        let userId = '', accountId = '', name = '';
                        for (const s of scripts) {
                            const t = s.textContent || '';
                            if (!t.includes('CurrentUserInitialData') && !t.includes('""ACCOUNT_ID""')) continue;
                            if (!userId) {
                                const m = t.match(/""USER_ID""\s*:\s*""(\d+)""/);
                                if (m) userId = m[1];
                            }
                            if (!accountId) {
                                const m = t.match(/""ACCOUNT_ID""\s*:\s*""(\d+)""/);
                                if (m) accountId = m[1];
                            }
                            if (!name) {
                                const m = t.match(/""NAME""\s*:\s*""((?:\\.|[^""\\])*)""/);
                                if (m && m[1]) {
                                    try { name = JSON.parse('""' + m[1] + '""'); } catch { name = m[1]; }
                                }
                            }
                            if (userId && accountId && name) break;
                        }
                        return { userId, accountId, name };
                    } catch {
                        return { userId: '', accountId: '', name: '' };
                    }
                }");

                if (scriptInfo != null)
                {
                    if (string.IsNullOrWhiteSpace(info.PersonalUserId) && !string.IsNullOrWhiteSpace(scriptInfo.UserId))
                        info.PersonalUserId = scriptInfo.UserId.Trim();

                    if (!string.IsNullOrWhiteSpace(scriptInfo.AccountId))
                        info.ActiveAccountId = scriptInfo.AccountId.Trim();

                    if (!string.IsNullOrWhiteSpace(scriptInfo.Name))
                        info.ActiveName = NormalizeProfileName(scriptInfo.Name);
                }
            }
            catch
            {
                // Bỏ qua lỗi đọc script
            }

            bool cookieIndicatesPage = !string.IsNullOrWhiteSpace(info.ActivePageId) &&
                                       !string.Equals(info.ActivePageId, info.PersonalUserId, StringComparison.OrdinalIgnoreCase);

            bool scriptIndicatesPage = !string.IsNullOrWhiteSpace(info.PersonalUserId) &&
                                       !string.IsNullOrWhiteSpace(info.ActiveAccountId) &&
                                       !string.Equals(info.ActiveAccountId, info.PersonalUserId, StringComparison.OrdinalIgnoreCase);

            info.IsActingAsPage = cookieIndicatesPage || scriptIndicatesPage;
            if (string.IsNullOrWhiteSpace(info.ActiveAccountId))
            {
                info.ActiveAccountId = info.IsActingAsPage ? info.ActivePageId : info.PersonalUserId;
            }

            return info;
        }

        /// <summary>
        /// Lấy tên thật của tài khoản cá nhân gốc thông qua UID (cookie c_user) khi workspace chỉ đang lưu tên mặc định "Tài khoản cá nhân".
        /// </summary>
        private async Task<string?> ResolvePersonalAccountNameAsync(IPage page, string personalUserId, Action<string> log, CancellationToken ct)
        {
            if (!IsGenericPersonalPlaceholder(_cachedPersonalAccountName))
                return _cachedPersonalAccountName;

            if (string.IsNullOrWhiteSpace(personalUserId))
                return null;

            try
            {
                string profileUrl = $"https://www.facebook.com/profile.php?id={personalUserId}";
                await page.GotoAsync(profileUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
                await Task.Delay(2000, ct);

                string? resolvedName = await page.EvaluateAsync<string?>(@"() => {
                    const h1s = Array.from(document.querySelectorAll('h1'));
                    for (const h of h1s) {
                        const rect = h.getBoundingClientRect();
                        if (rect.width <= 0 || rect.height <= 0) continue;
                        const txt = (h.innerText || '').trim().split('\n')[0].trim();
                        if (!txt || txt.length < 2) continue;
                        if (/^(Facebook|Thông báo|Notifications|Menu|Trang chủ|Home)$/i.test(txt)) continue;
                        return txt;
                    }
                    const title = (document.title || '')
                        .replace(/^\(\d+\)\s*/, '')
                        .replace(/\s*[|\-–]\s*Facebook.*$/i, '')
                        .trim();
                    if (title && !/^Facebook$/i.test(title)) return title;
                    return null;
                }");

                resolvedName = NormalizeProfileName(resolvedName);
                if (!IsGenericPersonalPlaceholder(resolvedName))
                {
                    _cachedPersonalAccountName = resolvedName;
                    log($"Đã xác định tên thật của tài khoản cá nhân gốc (ID {personalUserId}): '{resolvedName}'.");
                    return resolvedName;
                }
            }
            catch (Exception ex)
            {
                log($"Cảnh báo: Không tra cứu được tên tài khoản cá nhân từ ID {personalUserId}: {ex.Message}");
            }

            return null;
        }

        private static async Task<ILocator?> OpenAccountMenuDialogAsync(IPage page, CancellationToken ct)
        {
            var profileMenuBtn = page.Locator("[aria-label='Trang cá nhân của bạn'], [aria-label='Your profile'], [aria-label='Tài khoản'], [aria-label='Account']").First;
            if (await profileMenuBtn.CountAsync() == 0)
                return null;

            await profileMenuBtn.ClickAsync();
            await Task.Delay(1800, ct);

            var accountDialog = page.Locator("[role='dialog'][aria-label='Trang cá nhân của bạn'], [role='dialog'][aria-label='Your profile'], [role='dialog'][aria-label='Tài khoản'], [role='dialog'][aria-label='Account']").First;
            try
            {
                await accountDialog.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
                return accountDialog;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<AccountMenuInfo> ReadAccountMenuInfoAsync(ILocator accountDialog)
        {
            return await accountDialog.EvaluateAsync<AccountMenuInfo>(@"dlg => {
                const meLink = dlg.querySelector('a[href=""/me/""], a[href*=""facebook.com/me""]');
                const currentName = meLink ? (meLink.innerText || '').trim().split('\n')[0].trim() : '';

                const btns = Array.from(dlg.querySelectorAll('[role=""button""], button'));
                const quickSwitches = [];
                btns.forEach((b, idx) => {
                    const rect = b.getBoundingClientRect();
                    if (rect.width <= 0 || rect.height <= 0) return;
                    const aria = (b.getAttribute('aria-label') || '').trim();
                    const text = (b.innerText || '').trim().replace(/\s+/g, ' ');
                    const m = aria.match(/^(?:Chuyển sang|Switch to)\s+(.+)$/i);
                    if (m) {
                        quickSwitches.push({
                            index: idx,
                            text,
                            ariaLabel: aria,
                            profileName: m[1].trim(),
                            isSelected: false
                        });
                    }
                });

                return { currentName, quickSwitches };
            }") ?? new AccountMenuInfo();
        }

        private static async Task<(bool Opened, ProfileSwitchCandidate[] Profiles)> OpenAndReadAllProfilesAsync(ILocator accountDialog, CancellationToken ct)
        {
            var seeAllBtn = accountDialog.Locator("[role='button'], button")
                .Filter(new LocatorFilterOptions { HasTextRegex = new Regex("Xem tất cả trang cá nhân|See all profiles", RegexOptions.IgnoreCase) })
                .First;

            if (await seeAllBtn.CountAsync() == 0 || !await seeAllBtn.IsVisibleAsync())
                return (false, Array.Empty<ProfileSwitchCandidate>());

            await seeAllBtn.ClickAsync();
            await Task.Delay(1800, ct);

            var profiles = await accountDialog.EvaluateAsync<ProfileSwitchCandidate[]>(@"dlg => {
                const btns = Array.from(dlg.querySelectorAll('[role=""button""], button'));
                const list = [];
                btns.forEach((b, idx) => {
                    const rect = b.getBoundingClientRect();
                    if (rect.width <= 0 || rect.height <= 0) return;
                    const aria = (b.getAttribute('aria-label') || '').trim();
                    const text = (b.innerText || '').trim().replace(/\s+/g, ' ');
                    if (!text) return;
                    if (/^(Quay lại|Back|Xem tất cả|See all|Tạo trang cá nhân|Create new profile)/i.test(text) ||
                        /^(Quay lại|Back|Chuyển sang|Switch to|Xem tất cả|See all|Liên kết)/i.test(aria)) return;
                    const isSelected = /đang chọn|selected/i.test(aria);
                    const cleanName = (aria ? aria.split(',')[0].trim() : '') || text;
                    list.push({ index: idx, text, ariaLabel: aria, profileName: cleanName, isSelected });
                });
                return list;
            }") ?? Array.Empty<ProfileSwitchCandidate>();

            return (true, profiles);
        }

        private static async Task<ActiveFacebookSessionInfo> WaitForIdentitySwitchCompletedAsync(
            IPage page,
            ActiveFacebookSessionInfo previous,
            bool expectPersonal,
            CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            ActiveFacebookSessionInfo latest = previous;

            // Chờ tối thiểu 2 giây để Facebook bắt đầu điều hướng/cập nhật cookie
            await Task.Delay(2000, ct);

            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                latest = await GetFacebookSessionIdentityAsync(page);

                bool switched = expectPersonal
                    ? !latest.IsActingAsPage
                    : !string.Equals(latest.ActiveAccountId, previous.ActiveAccountId, StringComparison.OrdinalIgnoreCase)
                      || !string.Equals(latest.ActivePageId, previous.ActivePageId, StringComparison.OrdinalIgnoreCase);

                if (switched)
                {
                    await Task.Delay(1500, ct);
                    return await GetFacebookSessionIdentityAsync(page);
                }

                await Task.Delay(500, ct);
            }

            return await GetFacebookSessionIdentityAsync(page);
        }

        private static HashSet<string> LoadKnownFanpageNamesFromWorkspace()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var ws = new StorageService().LoadWorkspace();
                foreach (var id in ws.Identities.Where(x => x.Type == IdentityType.FanPage))
                {
                    string n = NormalizeProfileName(id.Name);
                    if (!string.IsNullOrEmpty(n)) names.Add(n);
                }
            }
            catch
            {
                // Bỏ qua nếu không đọc được workspace
            }
            return names;
        }

        private static void TryPersistDetectedPersonalName(string? realName)
        {
            string clean = NormalizeProfileName(realName);
            if (IsGenericPersonalPlaceholder(clean)) return;

            try
            {
                var storage = new StorageService();
                var ws = storage.LoadWorkspace();
                var personal = ws.Identities.FirstOrDefault(x => x.Type == IdentityType.PersonalAccount);
                bool changed = false;

                if (personal != null && IsGenericPersonalPlaceholder(personal.Name))
                {
                    personal.Name = clean;
                    changed = true;
                }

                if (IsGenericPersonalPlaceholder(ws.FacebookAccountName))
                {
                    ws.FacebookAccountName = clean;
                    changed = true;
                }

                if (changed)
                {
                    storage.SaveWorkspace(ws);
                }
            }
            catch
            {
                // Không làm gián đoạn tác vụ chính nếu không ghi được file
            }
        }

        private async Task TrySwitchIdentityAsync(IPage page, PostingIdentity target, Action<string> log, CancellationToken ct)
        {
            log($"Đang kiểm tra và chuyển sang tư cách: {target.DisplayName}...");
            try
            {
                var session = await GetFacebookSessionIdentityAsync(page);
                string currentName = session.ActiveName;
                log($"Tư cách thực tế trên trình duyệt: '{(string.IsNullOrEmpty(currentName) ? "(chưa rõ tên)" : currentName)}' ({(session.IsActingAsPage ? $"Chế độ Fanpage, i_user={session.ActivePageId}" : $"Chế độ Cá nhân, c_user={session.PersonalUserId}")}).");

                // =========================================================
                // 1. NGƯỜI DÙNG CHỌN TÀI KHOẢN CÁ NHÂN
                // =========================================================
                if (target.Type == IdentityType.PersonalAccount)
                {
                    // Nếu cookie & session xác nhận ĐANG Ở TÀI KHOẢN CÁ NHÂN -> KHÔNG mở menu, KHÔNG bấm chuyển gì cả!
                    if (!session.IsActingAsPage)
                    {
                        if (!IsGenericPersonalPlaceholder(currentName))
                        {
                            _cachedPersonalAccountName = currentName;
                            TryPersistDetectedPersonalName(currentName);
                        }
                        log($"✓ Đang ở đúng tài khoản cá nhân{(string.IsNullOrEmpty(currentName) ? "" : $": '{currentName}'")} — giữ nguyên.");
                        return;
                    }

                    // Đang ở chế độ Fanpage -> cần chuyển chính xác về tài khoản cá nhân gốc (TUYỆT ĐỐI không bấm nhầm Fanpage khác)
                    string? personalRealName = !IsGenericPersonalPlaceholder(target.Name)
                        ? NormalizeProfileName(target.Name)
                        : await ResolvePersonalAccountNameAsync(page, session.PersonalUserId, log, ct);

                    var knownFanpages = LoadKnownFanpageNamesFromWorkspace();
                    if (!string.IsNullOrEmpty(currentName))
                        knownFanpages.Add(currentName);

                    var triedWrongNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();

                        var accountDialog = await OpenAccountMenuDialogAsync(page, ct);
                        if (accountDialog == null)
                        {
                            log("Không mở được menu tài khoản góc phải để chuyển về tài khoản cá nhân.");
                            break;
                        }

                        var menuInfo = await ReadAccountMenuInfoAsync(accountDialog);
                        if (!string.IsNullOrEmpty(menuInfo.CurrentName))
                            knownFanpages.Add(NormalizeProfileName(menuInfo.CurrentName));

                        var quickSwitches = menuInfo.QuickSwitches ?? Array.Empty<ProfileSwitchCandidate>();
                        ProfileSwitchCandidate? chosen = null;
                        bool openedAllProfiles = false;

                        // Ưu tiên 1: Khớp ĐÚNG tên thật của tài khoản cá nhân trong danh sách chuyển nhanh (Menu cấp 1)
                        if (!string.IsNullOrWhiteSpace(personalRealName))
                        {
                            chosen = quickSwitches.FirstOrDefault(q =>
                                !triedWrongNames.Contains(NormalizeProfileName(q.ProfileName)) &&
                                (ProfileNamesMatch(q.ProfileName, personalRealName) || ProfileNamesMatch(q.Text, personalRealName)));
                        }

                        // Ưu tiên 2: Mở "Xem tất cả trang cá nhân" (Menu cấp 2) để tìm đúng tên tài khoản cá nhân hoặc hồ sơ không phải Fanpage
                        if (chosen == null)
                        {
                            var allResult = await OpenAndReadAllProfilesAsync(accountDialog, ct);
                            openedAllProfiles = allResult.Opened;
                            var allProfiles = allResult.Profiles;

                            if (!string.IsNullOrWhiteSpace(personalRealName))
                            {
                                chosen = allProfiles.FirstOrDefault(p =>
                                    !p.IsSelected &&
                                    !triedWrongNames.Contains(NormalizeProfileName(p.ProfileName)) &&
                                    (ProfileNamesMatch(p.ProfileName, personalRealName) ||
                                     NormalizeProfileName(p.Text).StartsWith(personalRealName, StringComparison.OrdinalIgnoreCase)));
                            }

                            // Dự phòng nếu chưa tra được tên thật: loại trừ toàn bộ Fanpage đã biết & các hồ sơ đã thử nhầm
                            if (chosen == null)
                            {
                                chosen = allProfiles.FirstOrDefault(p =>
                                    !p.IsSelected &&
                                    !knownFanpages.Contains(NormalizeProfileName(p.ProfileName)) &&
                                    !triedWrongNames.Contains(NormalizeProfileName(p.ProfileName)));
                            }
                        }

                        // Dự phòng cuối ở menu cấp 1 (CHỈ khi chưa mở Menu cấp 2): chọn quickSwitch không nằm trong danh sách Fanpage đã biết
                        if (chosen == null && !openedAllProfiles)
                        {
                            chosen = quickSwitches.FirstOrDefault(q =>
                                !knownFanpages.Contains(NormalizeProfileName(q.ProfileName)) &&
                                !triedWrongNames.Contains(NormalizeProfileName(q.ProfileName)));
                        }

                        if (chosen == null)
                        {
                            await page.Keyboard.PressAsync("Escape");
                            await Task.Delay(400, ct);
                            break;
                        }

                        string chosenName = NormalizeProfileName(chosen.ProfileName);
                        log($"Đang chuyển từ Fanpage '{session.ActiveName}' về tài khoản cá nhân '{chosenName}' (lần {attempt})...");
                        await accountDialog.Locator("[role='button'], button").Nth(chosen.Index).ClickAsync();

                        var afterSession = await WaitForIdentitySwitchCompletedAsync(page, session, expectPersonal: true, ct);
                        if (!afterSession.IsActingAsPage)
                        {
                            string confirmedName = !string.IsNullOrEmpty(afterSession.ActiveName) ? afterSession.ActiveName : chosenName;
                            _cachedPersonalAccountName = confirmedName;
                            TryPersistDetectedPersonalName(confirmedName);
                            log($"✓ Đã xác nhận chuyển về tài khoản cá nhân thành công: '{confirmedName}'.");
                            return;
                        }

                        // Vẫn ở Fanpage -> ghi nhớ để không bấm nhầm Fanpage này nữa và thử lại
                        triedWrongNames.Add(chosenName);
                        if (!string.IsNullOrEmpty(afterSession.ActiveName))
                        {
                            triedWrongNames.Add(afterSession.ActiveName);
                            knownFanpages.Add(afterSession.ActiveName);
                        }
                        session = afterSession;
                        log($"Cảnh báo: Sau khi chọn '{chosenName}', trình duyệt vẫn ở chế độ Fanpage '{afterSession.ActiveName}' (i_user={afterSession.ActivePageId}) — đang tìm lại đúng tài khoản cá nhân...");
                    }

                    throw new InvalidOperationException(
                        $"Không thể tự chuyển từ Fanpage '{session.ActiveName}' về tài khoản cá nhân. Vui lòng tự chuyển về tài khoản cá nhân trên Facebook rồi chạy lại.");
                }

                // =========================================================
                // 2. NGƯỜI DÙNG CHỌN FANPAGE
                // =========================================================
                if (session.IsActingAsPage && ProfileNamesMatch(currentName, target.Name))
                {
                    log($"✓ Đang ở đúng tư cách Fanpage: '{currentName}' — giữ nguyên.");
                    return;
                }

                var fanpageDialog = await OpenAccountMenuDialogAsync(page, ct);
                if (fanpageDialog == null)
                {
                    log("Không mở được menu tài khoản góc phải — giữ nguyên tư cách hiện tại.");
                    return;
                }

                var fpMenuInfo = await ReadAccountMenuInfoAsync(fanpageDialog);
                if (session.IsActingAsPage && ProfileNamesMatch(fpMenuInfo.CurrentName, target.Name))
                {
                    await page.Keyboard.PressAsync("Escape");
                    await Task.Delay(400, ct);
                    log($"✓ Đang ở đúng tư cách Fanpage: '{fpMenuInfo.CurrentName}'.");
                    return;
                }

                // Tìm trực tiếp trong danh sách chuyển nhanh ở Menu cấp 1
                var directMatch = (fpMenuInfo.QuickSwitches ?? Array.Empty<ProfileSwitchCandidate>())
                    .FirstOrDefault(q => ProfileNamesMatch(q.ProfileName, target.Name) || ProfileNamesMatch(q.Text, target.Name));

                if (directMatch != null)
                {
                    await fanpageDialog.Locator("[role='button'], button").Nth(directMatch.Index).ClickAsync();
                    log($"Đã chọn chuyển sang Fanpage '{directMatch.ProfileName}', đang chờ tải lại trang...");
                    var afterFp = await WaitForIdentitySwitchCompletedAsync(page, session, expectPersonal: false, ct);
                    log($"✓ Đang hoạt động với tư cách: '{(string.IsNullOrEmpty(afterFp.ActiveName) ? directMatch.ProfileName : afterFp.ActiveName)}'.");
                    return;
                }

                // Mở danh sách "Xem tất cả trang cá nhân" (Menu cấp 2) để tìm Fanpage
                var (_, allFpProfiles) = await OpenAndReadAllProfilesAsync(fanpageDialog, ct);
                var chosenFp = allFpProfiles.FirstOrDefault(p =>
                    !p.IsSelected &&
                    (ProfileNamesMatch(p.ProfileName, target.Name) ||
                     NormalizeProfileName(p.Text).StartsWith(NormalizeProfileName(target.Name), StringComparison.OrdinalIgnoreCase)));

                if (chosenFp != null)
                {
                    await fanpageDialog.Locator("[role='button'], button").Nth(chosenFp.Index).ClickAsync();
                    log($"Đã chọn chuyển sang Fanpage '{chosenFp.ProfileName}', đang chờ tải lại trang...");
                    var afterFp = await WaitForIdentitySwitchCompletedAsync(page, session, expectPersonal: false, ct);
                    log($"✓ Đang hoạt động với tư cách: '{(string.IsNullOrEmpty(afterFp.ActiveName) ? chosenFp.ProfileName : afterFp.ActiveName)}'.");
                    return;
                }

                // Không tìm thấy -> đóng menu sạch sẽ
                await page.Keyboard.PressAsync("Escape");
                await Task.Delay(500, ct);
                log($"Cảnh báo: Không tìm thấy Fanpage '{target.Name}' trong menu chuyển trang cá nhân (đang ở '{currentName}').");
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log($"Cảnh báo khi chuyển tư cách: {ex.Message}");
            }
        }

        // ==========================================
        // TÍNH NĂNG ĐI DẠO NHÓM (LIKE / FOLLOW / COMMENT)
        // ==========================================

        /// <summary>
        /// Đi dạo lần lượt từng nhóm đã chọn, thực hiện các hành động Like / Follow / Comment theo cấu hình từng nhóm.
        /// Tận dụng Chrome đang hoạt động cùng tư cách và xếp hàng từng nhóm (1 đơn vị = đi dạo xong 1 nhóm).
        /// </summary>
        public async Task StrollGroupsAsync(
            PostingIdentity identity,
            IReadOnlyList<StrollGroupItem> targetGroups,
            StrollRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Đi dạo", identity, options.BrowserChannel, out var lease, out string joinErr))
                throw new InvalidOperationException(joinErr);

            await using (lease!)
            {
                if (lease.IsReusingRunningBrowser)
                {
                    log($"♻ Tận dụng Chrome đang hoạt động ({identity.DisplayName}) — Đi dạo đã vào hàng đợi chung.");
                    controller?.ReportProgress(0, targetGroups.Count, "Đã vào hàng đợi Chrome dùng chung...", isIndeterminate: true);
                }
                else
                {
                    controller?.ReportProgress(0, targetGroups.Count, "Đang mở trình duyệt Facebook...", isIndeterminate: true);
                }

                TimeSpan nextWait = TimeSpan.Zero;

                for (int i = 0; i < targetGroups.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(controller, null, log, ct);
                    int groupIdx = i;
                    var group = targetGroups[i];

                    var activeActions = new List<string>();
                    if (group.DoLike) activeActions.Add("Like");
                    if (group.DoFollow) activeActions.Add("Follow");
                    if (group.DoComment) activeActions.Add("Comment");
                    string actionSummary = activeActions.Count > 0 ? string.Join(" + ", activeActions) : "Chỉ lướt xem";

                    await lease.EnqueueAndWaitAsync(
                        $"Đi dạo nhóm {groupIdx + 1}/{targetGroups.Count}: {group.GroupName}",
                        nextWait,
                        async (page, workCt) =>
                        {
                            group.StatusText = "Đang vào nhóm...";
                            controller?.ReportProgress(groupIdx, targetGroups.Count, $"[Nhóm {groupIdx + 1}/{targetGroups.Count}] Đang vào: {group.GroupName}");
                            log($"[{groupIdx + 1}/{targetGroups.Count}] Bắt đầu đi dạo nhóm '{group.GroupName}' ({actionSummary})");

                            try
                            {
                                await StrollSingleGroupAsync(page, group, options, groupIdx + 1, targetGroups.Count, log, workCt, controller);
                                controller?.ReportProgress(groupIdx + 1, targetGroups.Count, $"[Nhóm {groupIdx + 1}/{targetGroups.Count}] Xong: {group.GroupName}");
                            }
                            catch (OperationCanceledException)
                            {
                                group.StatusText = "Đã hủy";
                                throw;
                            }
                            catch (Exception ex)
                            {
                                group.StatusText = "Lỗi";
                                log($"[{groupIdx + 1}/{targetGroups.Count}] LỖI khi đi dạo nhóm '{group.GroupName}': {ex.Message}");
                                controller?.ReportProgress(groupIdx + 1, targetGroups.Count, $"[Nhóm {groupIdx + 1}/{targetGroups.Count}] Lỗi: {group.GroupName}");
                            }
                        },
                        log,
                        waitMsg => controller?.ReportProgress(groupIdx, targetGroups.Count, waitMsg),
                        controller,
                        ct);

                    if (i < targetGroups.Count - 1)
                    {
                        int minSec = Math.Max(3, options.MinGroupDelaySeconds);
                        int maxSec = Math.Max(minSec, options.MaxGroupDelaySeconds);
                        int waitSeconds = Random.Shared.Next(minSec, maxSec + 1);
                        nextWait = TimeSpan.FromSeconds(waitSeconds);
                        log($"Đã xếp nhóm đi dạo {i + 2}/{targetGroups.Count} vào hàng đợi (trọng số chờ {waitSeconds}s)...");
                    }
                }
            }
        }

        private async Task StrollSingleGroupAsync(
            IPage page,
            StrollGroupItem group,
            StrollRunOptions options,
            int groupIndex,
            int totalGroups,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            await page.GotoAsync(group.GroupUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            // Xử lý popup chào mừng / quy tắc nhóm nếu có khi mới vào
            await DismissPreComposerModalsAsync(page, log, ct);

            int minDurationSec = Math.Max(30, options.MinMinutesPerGroup * 60);
            int maxDurationSec = Math.Max(minDurationSec, options.MaxMinutesPerGroup * 60);
            int targetSeconds = Random.Shared.Next(minDurationSec, maxDurationSec + 1);
            int maxPosts = Math.Max(1, options.MaxPostsPerGroup);

            log($"  → Mục tiêu nhóm này: tối đa {maxPosts} bài đầu tiên HOẶC {FormatDuration(targetSeconds)} (hết điều kiện nào trước sẽ chuyển nhóm).");

            var sw = Stopwatch.StartNew();
            int processedPosts = 0;
            int likeCount = 0;
            int followCount = 0;
            int commentLikeCount = 0;
            int commentFollowCount = 0;
            int commentCount = 0;
            int emptyScrolls = 0;
            int postCounter = 0;
            int lastCommentIndex = -1;

            int commentEveryMin = Math.Max(1, options.CommentEveryMinPosts);
            int commentEveryMax = Math.Max(commentEveryMin, options.CommentEveryMaxPosts);
            int nextCommentAtPost = Random.Shared.Next(commentEveryMin, commentEveryMax + 1);

            var validComments = options.Comments
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .ToList();

            if (group.DoComment && validComments.Count == 0 && !options.DryRun)
            {
                log("  → Cảnh báo: Đã bật Comment nhưng danh sách câu bình luận đang trống, sẽ bỏ qua hành động Comment.");
            }

            while (processedPosts < maxPosts && sw.Elapsed.TotalSeconds < targetSeconds)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, sw, log, ct);

                var postLocator = await TryFindNextUnstrolledPostAsync(page, ++postCounter);
                if (postLocator == null)
                {
                    emptyScrolls++;
                    if (emptyScrolls > 8)
                    {
                        log("  → Không thấy thêm bài viết mới sau nhiều lần cuộn — kết thúc đi dạo nhóm này.");
                        break;
                    }

                    int wheelDelta = Random.Shared.Next(700, 1150);
                    await page.Mouse.WheelAsync(0, wheelDelta);
                    await DelayWithLimitAsync(Random.Shared.Next(1500, 2600), sw, targetSeconds, ct, controller, log);
                    continue;
                }

                emptyScrolls = 0;
                processedPosts++;

                // Cuộn bài viết vào giữa màn hình để Facebook render đầy đủ nút tương tác
                try
                {
                    await postLocator.EvaluateAsync("el => el.scrollIntoView({ behavior: 'smooth', block: 'center' })");
                }
                catch
                {
                    // Bỏ qua nếu bài bị gỡ
                }

                await DelayWithLimitAsync(Random.Shared.Next(1200, 2200), sw, targetSeconds, ct, controller, log);
                if (sw.Elapsed.TotalSeconds >= targetSeconds) break;

                group.StatusText = $"Đang đi dạo: {processedPosts}/{maxPosts} bài ({FormatDuration((int)sw.Elapsed.TotalSeconds)}/{FormatDuration(targetSeconds)})";
                controller?.ReportProgress(groupIndex - 1, totalGroups,
                    $"[Nhóm {groupIndex}/{totalGroups} • Bài {processedPosts}/{maxPosts} • {FormatDuration((int)sw.Elapsed.TotalSeconds)}/{FormatDuration(targetSeconds)}] {group.GroupName}");

                if (options.DryRun)
                {
                    log($"  [Bài #{processedPosts}/{maxPosts}] [Dry Run] Đã lướt xem bài (Like={group.DoLike}, Follow={group.DoFollow}, Comment={group.DoComment}).");
                }
                else
                {
                    // 1. Hành động LIKE
                    if (group.DoLike && sw.Elapsed.TotalSeconds < targetSeconds)
                    {
                        await WaitIfPausedAsync(controller, sw, log, ct);
                        if (await TryLikePostAsync(postLocator, ct))
                        {
                            likeCount++;
                            log($"  [Bài #{processedPosts}/{maxPosts}] ✓ Đã Like.");
                            await DelayWithLimitAsync(Random.Shared.Next(900, 1800), sw, targetSeconds, ct, controller, log);
                        }
                        else
                        {
                            log($"  [Bài #{processedPosts}/{maxPosts}] - Bỏ qua Like (đã Like trước đó hoặc không có nút).");
                        }
                    }

                    // 2. Hành động FOLLOW tác giả bài viết
                    if (group.DoFollow && sw.Elapsed.TotalSeconds < targetSeconds)
                    {
                        await WaitIfPausedAsync(controller, sw, log, ct);
                        if (await TryFollowFromPostAsync(postLocator, ct))
                        {
                            followCount++;
                            log($"  [Bài #{processedPosts}/{maxPosts}] ✓ Đã Follow tác giả/trang.");
                            await DelayWithLimitAsync(Random.Shared.Next(900, 1800), sw, targetSeconds, ct, controller, log);
                        }
                    }

                    // 2b. Hành động LIKE & FOLLOW dạo các bình luận đang hiển thị dưới bài viết (KHÔNG mở toàn bộ bình luận)
                    if (options.InteractVisibleComments && (group.DoLike || group.DoFollow) && sw.Elapsed.TotalSeconds < targetSeconds)
                    {
                        await WaitIfPausedAsync(controller, sw, log, ct);
                        var (cmtLikes, cmtFollows) = await TryInteractVisibleCommentsInPostAsync(
                            postLocator,
                            group.DoLike,
                            group.DoFollow,
                            sw,
                            targetSeconds,
                            ct,
                            controller,
                            log);

                        if (cmtLikes > 0)
                        {
                            commentLikeCount += cmtLikes;
                            likeCount += cmtLikes;
                            log($"  [Bài #{processedPosts}/{maxPosts}] ✓ Đã Like {cmtLikes} bình luận đang hiển thị.");
                        }

                        if (cmtFollows > 0)
                        {
                            commentFollowCount += cmtFollows;
                            followCount += cmtFollows;
                            log($"  [Bài #{processedPosts}/{maxPosts}] ✓ Đã Follow {cmtFollows} người bình luận đang hiển thị.");
                        }
                    }

                    // 3. Hành động COMMENT (random theo tần suất vd 2–4 bài comment 1 lần)
                    if (group.DoComment && validComments.Count > 0 && sw.Elapsed.TotalSeconds < targetSeconds)
                    {
                        if (processedPosts >= nextCommentAtPost)
                        {
                            await WaitIfPausedAsync(controller, sw, log, ct);
                            int chosenIdx = PickRandomCommentIndex(validComments.Count, lastCommentIndex);
                            lastCommentIndex = chosenIdx;
                            string commentText = validComments[chosenIdx];

                            if (await TryCommentOnPostAsync(page, postLocator, commentText, log, ct))
                            {
                                commentCount++;
                                int gap = Random.Shared.Next(commentEveryMin, commentEveryMax + 1);
                                nextCommentAtPost = processedPosts + gap;
                                log($"  [Bài #{processedPosts}/{maxPosts}] ✓ Đã Comment: \"{commentText}\" (lần tới dự kiến ở bài #{nextCommentAtPost}).");
                                await DelayWithLimitAsync(Random.Shared.Next(1200, 2200), sw, targetSeconds, ct, controller, log);
                            }
                            else
                            {
                                // Bài này không bình luận được -> thử lại ở bài kế tiếp
                                nextCommentAtPost = processedPosts + 1;
                                log($"  [Bài #{processedPosts}/{maxPosts}] - Không gửi được Comment (bài có thể đã tắt bình luận, sẽ thử ở bài kế tiếp).");
                            }
                        }
                        else
                        {
                            log($"  [Bài #{processedPosts}/{maxPosts}] - Bỏ qua Comment (random {commentEveryMin}–{commentEveryMax} bài/lần, dự kiến ở bài #{nextCommentAtPost}).");
                        }
                    }

                    // Đóng các popup phụ nếu phát sinh sau khi tương tác
                    await DismissPreComposerModalsAsync(page, log, ct);
                }

                group.StatusText = $"Đang đi dạo: {processedPosts}/{maxPosts} bài | L:{likeCount} F:{followCount} C:{commentCount}";

                if (processedPosts >= maxPosts || sw.Elapsed.TotalSeconds >= targetSeconds)
                    break;

                // Cuộn xuống nhẹ và nghỉ tự nhiên giữa các bài viết
                await page.Mouse.WheelAsync(0, Random.Shared.Next(380, 720));
                int minPostDelayMs = Math.Max(1, options.MinPostDelaySeconds) * 1000;
                int maxPostDelayMs = Math.Max(minPostDelayMs, options.MaxPostDelaySeconds * 1000);
                int postWaitMs = Random.Shared.Next(minPostDelayMs, maxPostDelayMs + 1);
                await DelayWithLimitAsync(postWaitMs, sw, targetSeconds, ct, controller, log);
            }

            sw.Stop();
            string reason = processedPosts >= maxPosts
                ? $"đạt {processedPosts}/{maxPosts} bài đầu tiên"
                : sw.Elapsed.TotalSeconds >= targetSeconds
                    ? $"hết thời gian {FormatDuration(targetSeconds)}"
                    : "hết bài hiển thị";

            string modePrefix = options.DryRun ? "[Dry Run] " : string.Empty;
            group.StatusText = $"{modePrefix}Xong ({processedPosts} bài | L:{likeCount} F:{followCount} C:{commentCount})";
            string cmtSummary = (commentLikeCount > 0 || commentFollowCount > 0)
                ? $" (gồm Like BL: {commentLikeCount}, Follow BL: {commentFollowCount})"
                : string.Empty;
            log($"  ✓ Rời nhóm '{group.GroupName}' ({reason}, tổng {FormatDuration((int)sw.Elapsed.TotalSeconds)} | {processedPosts} bài | Like: {likeCount}, Follow: {followCount}, Comment: {commentCount}{cmtSummary}).");
        }

        private static async Task<ILocator?> TryFindNextUnstrolledPostAsync(IPage page, int sequenceId)
        {
            string tag = $"p_{sequenceId}";
            bool found = await page.EvaluateAsync<bool>(@"(tag) => {
                const hasPostActions = (el) => {
                    const btns = el.querySelectorAll('[role=""button""], button');
                    for (const b of btns) {
                        const closestArt = b.closest('[role=""article""]');
                        if (closestArt && closestArt !== el) continue;
                        const aria = (b.getAttribute('aria-label') || '').trim();
                        const txt = (b.innerText || '').trim().replace(/\s+/g, ' ');
                        if (/^(Bày tỏ cảm xúc Thích|Thích|Gỡ Thích|Gỡ bày tỏ cảm xúc|Like|React Like|Remove Like|Unlike|Bình luận(\s+về(\s|$)|$)|Viết bình luận|Comment(\s+on(\s|$)|$)|Leave a comment|Hành động đối với bài viết|Actions for this post)/i.test(aria) ||
                            /^(Thích|Like|Bình luận|Comment|Theo dõi|Follow)$/i.test(txt)) {
                            return true;
                        }
                    }
                    return false;
                };

                const isValidPostElement = (el) => {
                    if (!el || el.getAttribute('data-fbap-strolled') === '1') return false;
                    if (el.closest('[role=""dialog""], [role=""alertdialog""]')) return false;
                    const rect = el.getBoundingClientRect();
                    const style = window.getComputedStyle(el);
                    if (rect.width < 250 || rect.height < 120) return false;
                    if (style.display === 'none' || style.visibility === 'hidden') return false;
                    return hasPostActions(el);
                };

                // Ưu tiên 1: Các phần tử con trực tiếp trong [role='feed'] (cấu trúc Facebook nhóm hiện tại)
                const feed = document.querySelector('[role=""feed""]');
                if (feed) {
                    const children = Array.from(feed.children);
                    for (const child of children) {
                        if (isValidPostElement(child)) {
                            child.setAttribute('data-fbap-strolled', '1');
                            child.setAttribute('data-fbap-post-id', tag);
                            return true;
                        }
                    }
                }

                // Fallback: Các [role='article'] cấp ngoài cùng (giao diện cũ hoặc nhóm không có [role='feed'])
                const container = feed || document.querySelector('[role=""main""]') || document.body;
                const articles = Array.from(container.querySelectorAll('[role=""article""]'));
                for (const el of articles) {
                    if (el.parentElement && el.parentElement.closest('[role=""article""]')) continue;
                    if (isValidPostElement(el)) {
                        el.setAttribute('data-fbap-strolled', '1');
                        el.setAttribute('data-fbap-post-id', tag);
                        return true;
                    }
                }

                // Fallback 2 (tường cá nhân / Profile Timeline): tìm từ nút Thích/Like đi ngược lên khung bài viết gần nhất
                const allBtns = Array.from(container.querySelectorAll('[role=""button""], button'));
                for (const btn of allBtns) {
                    if (btn.closest('[role=""dialog""], [role=""alertdialog""], [data-fbap-strolled=""1""]')) continue;
                    const rect = btn.getBoundingClientRect();
                    const style = window.getComputedStyle(btn);
                    if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;
                    const aria = (btn.getAttribute('aria-label') || '').trim();
                    const txt = (btn.innerText || '').trim().replace(/\s+/g, ' ');
                    const isLike = /^(Bày tỏ cảm xúc Thích|Thích|Gỡ Thích|Gỡ bày tỏ cảm xúc|Like|React Like|Remove Like|Unlike)(\s|$)/i.test(aria) ||
                                   /^(Thích|Like)$/i.test(txt);
                    if (!isLike) continue;

                    let card = btn.parentElement;
                    let candidate = null;
                    for (let d = 0; d < 12 && card && card !== container && card !== document.body; d++) {
                        const cr = card.getBoundingClientRect();
                        if (cr.width >= 250 && cr.height >= 120 && cr.height <= 3200) {
                            // Tránh chọn container lớn chứa nhiều bài viết khác nhau
                            const likeCountInside = card.querySelectorAll('[aria-label^=""Bày tỏ cảm xúc Thích""], [aria-label=""Thích""], [aria-label=""Like""], [aria-label^=""React Like""]').length;
                            if (likeCountInside <= 2) {
                                candidate = card;
                            } else {
                                break;
                            }
                        }
                        card = card.parentElement;
                    }
                    if (candidate && candidate.getAttribute('data-fbap-strolled') !== '1' && !candidate.closest('[data-fbap-strolled=""1""]')) {
                        candidate.setAttribute('data-fbap-strolled', '1');
                        candidate.setAttribute('data-fbap-post-id', tag);
                        return true;
                    }
                }
                return false;
            }", tag);

            if (!found) return null;
            return page.Locator($"[data-fbap-post-id='{tag}']").First;
        }

        private static async Task<bool> TryLikePostAsync(ILocator post, CancellationToken ct)
        {
            string marker = $"like_{Guid.NewGuid():N}";
            bool marked;
            try
            {
                marked = await post.EvaluateAsync<bool>(@"(postEl, marker) => {
                    const buttons = Array.from(postEl.querySelectorAll('[role=""button""], button'));
                    for (const btn of buttons) {
                        // Bỏ qua nút thuộc bình luận lồng bên trong bài viết
                        const closestArt = btn.closest('[role=""article""]');
                        if (closestArt && closestArt !== postEl) continue;
                        if (btn.getAttribute('aria-disabled') === 'true' || btn.disabled) continue;
                        if (btn.getAttribute('aria-pressed') === 'true') continue;

                        const rect = btn.getBoundingClientRect();
                        const style = window.getComputedStyle(btn);
                        if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                        const aria = (btn.getAttribute('aria-label') || '').trim();
                        const text = (btn.innerText || '').trim().replace(/\s+/g, ' ');

                        // Bỏ qua bài đã Like trước đó (Gỡ Thích / Gỡ bày tỏ cảm xúc / Bỏ thích / Remove Like / Unlike)
                        if (/^(Gỡ|Bỏ|Remove|Unlike)(\s|$)/i.test(aria) || /^(Đã thích|Liked)$/i.test(text)) continue;

                        // Khớp cả giao diện mới ('Bày tỏ cảm xúc Thích về bài viết của...') lẫn cũ ('Thích' / 'Like')
                        const isLikeByAria =
                            /^Bày tỏ cảm xúc Thích(\s|$)/i.test(aria) ||
                            /^Thích(\s+bài viết(\s|$)|$)/i.test(aria) ||
                            /^React Like(\s|$)/i.test(aria) ||
                            /^Like(\s+.+post(\s|$)|$)/i.test(aria);

                        const isLikeByText =
                            /^(Thích|Like)$/i.test(text) &&
                            !/bình luận|comment/i.test(aria);

                        if (isLikeByAria || isLikeByText) {
                            btn.setAttribute('data-fbap-act', marker);
                            return true;
                        }
                    }
                    return false;
                }", marker);
            }
            catch
            {
                return false;
            }

            if (!marked) return false;

            var btnLocator = post.Locator($"[data-fbap-act='{marker}']").First;
            try
            {
                ct.ThrowIfCancellationRequested();
                await btnLocator.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                await Task.Delay(250, ct);
                await btnLocator.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { await btnLocator.EvaluateAsync("el => el.removeAttribute('data-fbap-act')", null, new LocatorEvaluateOptions { Timeout = 300 }); } catch { }
            }
        }

        private static async Task<bool> TryFollowFromPostAsync(ILocator post, CancellationToken ct)
        {
            string marker = $"follow_{Guid.NewGuid():N}";
            bool marked;
            try
            {
                marked = await post.EvaluateAsync<bool>(@"(postEl, marker) => {
                    const buttons = Array.from(postEl.querySelectorAll('[role=""button""], button'));
                    for (const btn of buttons) {
                        const closestArt = btn.closest('[role=""article""]');
                        if (closestArt && closestArt !== postEl) continue;
                        if (btn.getAttribute('aria-disabled') === 'true' || btn.disabled) continue;

                        const rect = btn.getBoundingClientRect();
                        const style = window.getComputedStyle(btn);
                        if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                        const aria = (btn.getAttribute('aria-label') || '').trim();
                        const text = (btn.innerText || '').trim().replace(/\s+/g, ' ');
                        if (/^(Theo dõi|Follow)$/i.test(text) || /^(Theo dõi|Follow)$/i.test(aria)) {
                            btn.setAttribute('data-fbap-act', marker);
                            return true;
                        }
                    }
                    return false;
                }", marker);
            }
            catch
            {
                return false;
            }

            if (!marked) return false;

            var btnLocator = post.Locator($"[data-fbap-act='{marker}']").First;
            try
            {
                ct.ThrowIfCancellationRequested();
                await btnLocator.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                await Task.Delay(250, ct);
                await btnLocator.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { await btnLocator.EvaluateAsync("el => el.removeAttribute('data-fbap-act')", null, new LocatorEvaluateOptions { Timeout = 300 }); } catch { }
            }
        }

        /// <summary>
        /// Like và/hoặc Follow dạo các bình luận đang hiển thị sẵn dưới bài viết (không bấm 'Xem thêm bình luận').
        /// </summary>
        private static async Task<(int Likes, int Follows)> TryInteractVisibleCommentsInPostAsync(
            ILocator post,
            bool doLike,
            bool doFollow,
            Stopwatch sw,
            int targetSeconds,
            CancellationToken ct,
            TaskExecutionController? controller = null,
            Action<string>? log = null)
        {
            int likedComments = 0;
            int followedCommenters = 0;
            const int maxVisibleCommentsPerPost = 6;

            string batchId = $"cmti_{Guid.NewGuid():N}";
            string[] targetMarkers;
            try
            {
                targetMarkers = await post.EvaluateAsync<string[]>(@"(postEl, args) => {
                    const { batchId, doLike, doFollow, maxCount } = args;
                    const commentArticles = Array.from(postEl.querySelectorAll('[role=""article""]')).filter(art => {
                        if (art === postEl) return false;
                        const rect = art.getBoundingClientRect();
                        const style = window.getComputedStyle(art);
                        if (rect.width < 80 || rect.height < 24 || style.display === 'none' || style.visibility === 'hidden') return false;

                        const aria = (art.getAttribute('aria-label') || '').trim();
                        const isCommentAria = /^(Bình luận|Phản hồi|Comment|Reply)(\s|$)/i.test(aria);
                        const parentArt = art.parentElement ? art.parentElement.closest('[role=""article""]') : null;
                        const isNestedArt = Boolean(parentArt && postEl.contains(parentArt));
                        return isCommentAria || isNestedArt;
                    });

                    const activeBlueColors = new Set([
                        'rgb(8, 102, 255)', 'rgb(24, 119, 242)', 'rgb(32, 120, 244)', 'rgb(5, 113, 237)'
                    ]);

                    const results = [];
                    let processedComments = 0;

                    for (const cmt of commentArticles) {
                        if (processedComments >= maxCount) break;
                        const buttons = Array.from(cmt.querySelectorAll('[role=""button""], button'));
                        let likedThis = false;
                        let followedThis = false;

                        for (const btn of buttons) {
                            // Đảm bảo nút thuộc chính bình luận hiện tại, không lấy nút của phản hồi lồng sâu hơn
                            if (btn.closest('[role=""article""]') !== cmt) continue;
                            if (btn.getAttribute('aria-disabled') === 'true' || btn.disabled) continue;

                            const rect = btn.getBoundingClientRect();
                            const style = window.getComputedStyle(btn);
                            if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                            const aria = (btn.getAttribute('aria-label') || '').trim();
                            const text = (btn.innerText || '').trim().replace(/\s+/g, ' ');

                            if (doLike && !likedThis) {
                                const alreadyLiked =
                                    btn.getAttribute('aria-pressed') === 'true' ||
                                    /^(Gỡ|Bỏ|Remove|Unlike)(\s|$)/i.test(aria) ||
                                    /^(Đã thích|Liked|Yêu thích|Haha|Thương thương|Wow|Buồn|Phẫn nộ|Love|Care|Sad|Angry)$/i.test(text) ||
                                    activeBlueColors.has((style.color || '').trim());

                                if (!alreadyLiked) {
                                    const isLikeBtn =
                                        /^(Thích|Bày tỏ cảm xúc Thích|Like|React Like)(\s|$)/i.test(aria) ||
                                        /^(Thích|Like)$/i.test(text);

                                    if (isLikeBtn && !/bài viết|post/i.test(aria)) {
                                        const tag = `${batchId}_L_${results.length}`;
                                        btn.setAttribute('data-fbap-cmtact', tag);
                                        results.push('L:' + tag);
                                        likedThis = true;
                                        continue;
                                    }
                                }
                            }

                            if (doFollow && !followedThis) {
                                const isFollowBtn =
                                    (/^(Theo dõi|Follow)$/i.test(text) || /^(Theo dõi|Follow)(\s|$)/i.test(aria)) &&
                                    !/^(Đang theo dõi|Bỏ theo dõi|Following|Unfollow)/i.test(text) &&
                                    !/^(Đang theo dõi|Bỏ theo dõi|Following|Unfollow)/i.test(aria);

                                if (isFollowBtn) {
                                    const tag = `${batchId}_F_${results.length}`;
                                    btn.setAttribute('data-fbap-cmtact', tag);
                                    results.push('F:' + tag);
                                    followedThis = true;
                                }
                            }
                        }

                        if (likedThis || followedThis) {
                            processedComments++;
                        }
                    }

                    return results;
                }", new { batchId, doLike, doFollow, maxCount = maxVisibleCommentsPerPost }) ?? Array.Empty<string>();
            }
            catch
            {
                return (0, 0);
            }

            foreach (var entry in targetMarkers)
            {
                if (sw.Elapsed.TotalSeconds >= targetSeconds) break;
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, sw, log ?? (_ => { }), ct);

                bool isLike = entry.StartsWith("L:", StringComparison.Ordinal);
                string tag = entry.Length > 2 ? entry[2..] : string.Empty;
                if (string.IsNullOrEmpty(tag)) continue;

                var btn = post.Locator($"[data-fbap-cmtact='{tag}']").First;
                try
                {
                    if (await btn.CountAsync() == 0 || !await btn.IsVisibleAsync()) continue;
                    await btn.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                    await Task.Delay(220, ct);
                    await btn.ClickAsync(new LocatorClickOptions { Timeout = 4000 });

                    if (isLike) likedComments++;
                    else followedCommenters++;

                    await DelayWithLimitAsync(Random.Shared.Next(450, 950), sw, targetSeconds, ct, controller, log);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Bỏ qua nếu nút bình luận vừa ẩn/thay đổi
                }
                finally
                {
                    try { await btn.EvaluateAsync("el => el.removeAttribute('data-fbap-cmtact')", null, new LocatorEvaluateOptions { Timeout = 250 }); } catch { }
                }
            }

            return (likedComments, followedCommenters);
        }

        private static async Task<bool> TryCommentOnPostAsync(
            IPage page,
            ILocator post,
            string commentText,
            Action<string> log,
            CancellationToken ct)
        {
            bool openedModal = false;
            ILocator? commentBox = await FindCommentTextboxInScopeAsync(post);

            if (commentBox == null)
            {
                // Bấm nút Bình luận / Comment của chính bài viết để mở ô nhập (inline hoặc modal bài viết)
                string marker = $"cmtbtn_{Guid.NewGuid():N}";
                bool marked = false;
                try
                {
                    marked = await post.EvaluateAsync<bool>(@"(postEl, marker) => {
                        const buttons = Array.from(postEl.querySelectorAll('[role=""button""], button'));
                        for (const btn of buttons) {
                            const closestArt = btn.closest('[role=""article""]');
                            if (closestArt && closestArt !== postEl) continue;
                            if (btn.getAttribute('aria-disabled') === 'true' || btn.disabled) continue;

                            const rect = btn.getBoundingClientRect();
                            const style = window.getComputedStyle(btn);
                            if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                            const aria = (btn.getAttribute('aria-label') || '').trim();
                            const text = (btn.innerText || '').trim().replace(/\s+/g, ' ');
                            // Khớp cả giao diện mới ('Bình luận về bài viết của...') lẫn cũ ('Viết bình luận' / 'Bình luận' / 'Comment')
                            // Loại trừ các nút phụ như 'Bình luận bằng nhãn dán', 'Bình luận bằng file GIF'
                            const isCommentByAria =
                                /^(Viết bình luận|Bình luận($|\s+về(\s|$))|Leave a comment|Comment($|\s+on(\s|$)))/i.test(aria);
                            const isCommentByText =
                                /^(Bình luận|Comment)$/i.test(text);

                            if (isCommentByAria || isCommentByText) {
                                btn.setAttribute('data-fbap-act', marker);
                                return true;
                            }
                        }
                        return false;
                    }", marker);
                }
                catch
                {
                    return false;
                }

                if (!marked) return false;

                var cmtBtn = post.Locator($"[data-fbap-act='{marker}']").First;
                try
                {
                    await cmtBtn.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                    await Task.Delay(250, ct);
                    await cmtBtn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                }
                catch
                {
                    return false;
                }
                finally
                {
                    try { await cmtBtn.EvaluateAsync("el => el.removeAttribute('data-fbap-act')", null, new LocatorEvaluateOptions { Timeout = 300 }); } catch { }
                }

                await Task.Delay(1500, ct);

                // Kiểm tra xem Facebook có mở modal xem bài viết không
                var topDialog = await GetTopVisibleDialogAsync(page);
                if (topDialog != null)
                {
                    // Nếu nhóm hiện hộp thoại quy tắc/xác nhận trước khi bình luận thì xử lý luôn
                    var dialogCommentBox = await FindCommentTextboxInScopeAsync(topDialog);
                    if (dialogCommentBox == null)
                    {
                        string? ack = await TryAdvanceVerificationDialogAsync(topDialog, allowSecondaryDismiss: true, log, ct);
                        if (ack != null)
                        {
                            await Task.Delay(1200, ct);
                            topDialog = await GetTopVisibleDialogAsync(page);
                            if (topDialog != null)
                                dialogCommentBox = await FindCommentTextboxInScopeAsync(topDialog);
                        }
                    }

                    if (dialogCommentBox != null)
                    {
                        commentBox = dialogCommentBox;
                        openedModal = true;
                    }
                }

                if (commentBox == null)
                {
                    commentBox = await FindCommentTextboxInScopeAsync(post);
                }
            }

            if (commentBox == null)
            {
                if (openedModal) await CloseOpenPostDialogAsync(page, ct);
                return false;
            }

            try
            {
                await commentBox.ScrollIntoViewIfNeededAsync(new LocatorScrollIntoViewIfNeededOptions { Timeout = 3000 });
                await commentBox.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                await Task.Delay(300, ct);

                await page.Keyboard.TypeAsync(commentText, new KeyboardTypeOptions { Delay = 30 });
                await Task.Delay(500, ct);
                await page.Keyboard.PressAsync("Enter");
                await Task.Delay(1500, ct);

                // Fallback: nếu gõ Enter chưa gửi (ô vẫn còn nguyên text), thử bấm nút Gửi bình luận nếu có
                try
                {
                    string remaining = (await commentBox.InnerTextAsync()).Trim();
                    if (!string.IsNullOrEmpty(remaining) && remaining.Contains(commentText, StringComparison.OrdinalIgnoreCase))
                    {
                        var scope = openedModal ? (await GetTopVisibleDialogAsync(page) ?? post) : post;
                        var sendBtn = scope.Locator("[aria-label='Bình luận']:not([aria-disabled='true']), [aria-label='Comment']:not([aria-disabled='true']), [aria-label='Gửi']:not([aria-disabled='true'])").Last;
                        if (await sendBtn.CountAsync() > 0 && await sendBtn.IsVisibleAsync())
                        {
                            await sendBtn.ClickAsync(new LocatorClickOptions { Timeout = 3000 });
                            await Task.Delay(1200, ct);
                        }
                    }
                }
                catch
                {
                    // Bỏ qua nếu textbox đã đóng/reset sau khi gửi thành công
                }

                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (openedModal)
                {
                    await CloseOpenPostDialogAsync(page, ct);
                }
            }
        }

        private static async Task<ILocator?> FindCommentTextboxInScopeAsync(ILocator scope)
        {
            string marker = $"cmtbx_{Guid.NewGuid():N}";
            bool marked;
            try
            {
                marked = await scope.EvaluateAsync<bool>(@"(root, marker) => {
                    const boxes = Array.from(root.querySelectorAll('[role=""textbox""][contenteditable=""true""], [data-lexical-editor=""true""][role=""textbox""]'));
                    for (const tb of boxes) {
                        const rect = tb.getBoundingClientRect();
                        const style = window.getComputedStyle(tb);
                        if (rect.width < 60 || rect.height < 14) continue;
                        if (style.display === 'none' || style.visibility === 'hidden') continue;

                        const aria = (tb.getAttribute('aria-label') || '').trim();
                        if (/bình luận|comment|câu trả lời|answer|trả lời|reply/i.test(aria)) {
                            tb.setAttribute('data-fbap-cmtbx', marker);
                            return true;
                        }
                    }
                    return false;
                }", marker);
            }
            catch
            {
                return null;
            }

            if (!marked) return null;
            return scope.Locator($"[data-fbap-cmtbx='{marker}']").First;
        }

        private static async Task CloseOpenPostDialogAsync(IPage page, CancellationToken ct)
        {
            try
            {
                var topDialog = await GetTopVisibleDialogAsync(page);
                if (topDialog == null) return;

                var closeBtn = topDialog.Locator("[aria-label='Đóng'], [aria-label='Close']").First;
                if (await closeBtn.CountAsync() > 0 && await closeBtn.IsVisibleAsync())
                {
                    await closeBtn.ClickAsync(new LocatorClickOptions { Timeout = 3000 });
                }
                else
                {
                    await page.Keyboard.PressAsync("Escape");
                }
                await Task.Delay(800, ct);
            }
            catch
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
            }
        }

        private static int PickRandomCommentIndex(int count, int lastIndex)
        {
            if (count <= 1) return 0;
            int idx = Random.Shared.Next(count);
            if (idx == lastIndex)
                idx = (idx + 1) % count;
            return idx;
        }

        private static async Task DelayWithLimitAsync(
            int delayMs,
            Stopwatch sw,
            int targetSeconds,
            CancellationToken ct,
            TaskExecutionController? controller = null,
            Action<string>? log = null)
        {
            int remaining = delayMs;
            while (remaining > 0 && sw.Elapsed.TotalSeconds < targetSeconds)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, sw, log ?? (_ => { }), ct);
                int step = Math.Min(300, remaining);
                await Task.Delay(step, ct);
                remaining -= step;
            }
        }

        private static string FormatDuration(int totalSeconds)
        {
            int mins = Math.Max(0, totalSeconds) / 60;
            int secs = Math.Max(0, totalSeconds) % 60;
            return $"{mins:D2}:{secs:D2}";
        }

        // ==========================================
        // TÍNH NĂNG UNFOLLOW TOÀN BỘ DANH SÁCH ĐANG THEO DÕI
        // ==========================================

        private sealed class FollowingTargetInfo
        {
            [JsonPropertyName("tag")]
            public string Tag { get; set; } = string.Empty;

            [JsonPropertyName("name")]
            public string Name { get; set; } = string.Empty;

            [JsonPropertyName("mode")]
            public string Mode { get; set; } = string.Empty; // "more_menu" hoặc "direct_btn"
        }

        /// <summary>
        /// Mở trang danh sách đang theo dõi (/me/following) của tư cách đã chọn và lần lượt bỏ theo dõi toàn bộ
        /// (bỏ qua các tên trong danh sách ngoại lệ nếu có).
        /// </summary>
        public async Task UnfollowAllFollowingAsync(
            PostingIdentity identity,
            UnfollowRunOptions options,
            Action<UnfollowProgress> onProgress,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryAcquireExclusive("Unfollow hàng loạt", out var exclusiveGuard, out string busyErr))
                throw new InvalidOperationException(busyErr);
            using var _ = exclusiveGuard;

            controller?.ReportProgress(0, options.MaxUnfollowCount, "Đang mở trình duyệt Facebook...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchPersistentBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            log("Đang mở Facebook và kiểm tra phiên đăng nhập...");
            await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (page.Url.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Chưa đăng nhập Facebook. Hãy bấm 'Đăng nhập FB' trước.");
            }

            controller?.ReportProgress(0, options.MaxUnfollowCount, $"Đang kiểm tra tư cách: {identity.DisplayName}...", isIndeterminate: true);
            await TrySwitchIdentityAsync(page, identity, log, ct);
            await UnfollowFollowingOnPageAsync(page, options, onProgress, log, ct, null, controller);
        }

        private async Task UnfollowFollowingOnPageAsync(
            IPage page,
            UnfollowRunOptions options,
            Action<UnfollowProgress> onProgress,
            Action<string> log,
            CancellationToken ct,
            string? followingPageUrl = null,
            TaskExecutionController? controller = null)
        {
            string targetUrl = string.IsNullOrWhiteSpace(followingPageUrl)
                ? "https://www.facebook.com/me/following"
                : followingPageUrl;

            log($"Đang truy cập danh sách đang theo dõi ({targetUrl})...");
            await page.GotoAsync(targetUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3500, ct);
            await EnsureFollowingTabSelectedAsync(page, log, ct);

            var excludes = options.ExcludeNames
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .ToList();

            int unfollowedCount = 0;
            int skippedCount = 0;
            int failedCount = 0;
            int seqId = 0;
            int emptyScrolls = 0;
            int passUnfollowed = 0;
            int reloadRetries = 0;
            int maxCount = options.MaxUnfollowCount; // 0 = không giới hạn

            void Report(string lastName, string status)
            {
                onProgress(new UnfollowProgress
                {
                    UnfollowedCount = unfollowedCount,
                    SkippedCount = skippedCount,
                    FailedCount = failedCount,
                    LastProcessedName = lastName,
                    StatusMessage = status
                });
                controller?.ReportProgress(
                    unfollowedCount,
                    maxCount > 0 ? maxCount : 0,
                    status,
                    isIndeterminate: maxCount <= 0);
            }

            Report(string.Empty, "Đang quét danh sách đang theo dõi...");

            while (maxCount <= 0 || unfollowedCount < maxCount)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, null, log, ct);

                var target = await TryFindNextFollowingTargetAsync(page, ++seqId);
                if (target == null)
                {
                    emptyScrolls++;
                    if (emptyScrolls >= 6)
                    {
                        // Nếu trong lượt vừa rồi có bỏ theo dõi ít nhất 1 người, tải lại trang 1 lần để kiểm tra còn mục nào chưa tải không
                        if (!options.DryRun && passUnfollowed > 0 && reloadRetries < 2)
                        {
                            reloadRetries++;
                            passUnfollowed = 0;
                            emptyScrolls = 0;
                            log($"Đã hết mục hiển thị hiện tại — tải lại trang danh sách để kiểm tra phần còn lại (lần {reloadRetries})...");
                            await page.GotoAsync(targetUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                            await Task.Delay(3500, ct);
                            await EnsureFollowingTabSelectedAsync(page, log, ct);
                            continue;
                        }

                        log("Không còn tài khoản/trang nào trong danh sách đang theo dõi.");
                        break;
                    }

                    await page.Mouse.WheelAsync(0, Random.Shared.Next(900, 1400));
                    await Task.Delay(1800, ct);
                    continue;
                }

                emptyScrolls = 0;
                reloadRetries = 0;

                // Kiểm tra danh sách ngoại lệ (Whitelist)
                if (excludes.Any(ex => target.Name.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                {
                    skippedCount++;
                    log($"  → Bỏ qua (ngoại lệ): {target.Name}");
                    Report(target.Name, $"Đang chạy (Đã bỏ: {unfollowedCount} | Bỏ qua: {skippedCount})");
                    continue;
                }

                if (options.DryRun)
                {
                    unfollowedCount++;
                    log($"  [Dry Run #{unfollowedCount}] Tìm thấy: {target.Name} (không bấm Bỏ theo dõi thật)");
                    Report(target.Name, $"[Dry Run] Đã quét {unfollowedCount} mục");
                    await Task.Delay(250, ct);
                    continue;
                }

                bool ok = await TryUnfollowTargetAsync(page, target, log, ct);
                if (ok)
                {
                    unfollowedCount++;
                    passUnfollowed++;
                    log($"  [#{unfollowedCount}] ✓ Đã bỏ theo dõi: {target.Name}");
                    Report(target.Name, $"Đang chạy (Đã bỏ: {unfollowedCount})");
                }
                else
                {
                    failedCount++;
                    log($"  - Không bỏ theo dõi được (hoặc không có nút Bỏ theo dõi): {target.Name}");
                    Report(string.Empty, $"Đang chạy (Đã bỏ: {unfollowedCount} | Lỗi: {failedCount})");
                }

                if (maxCount > 0 && unfollowedCount >= maxCount)
                {
                    log($"Đã đạt giới hạn {maxCount} tài khoản đã cấu hình — kết thúc.");
                    break;
                }

                int minDelayMs = Math.Max(1, options.MinDelaySeconds) * 1000;
                int maxDelayMs = Math.Max(minDelayMs, options.MaxDelaySeconds * 1000);
                int waitMs = Random.Shared.Next(minDelayMs, maxDelayMs + 1);
                for (int waited = 0; waited < waitMs; waited += 500)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(controller, null, log, ct);
                    await Task.Delay(Math.Min(500, waitMs - waited), ct);
                }
            }

            string doneMsg = options.DryRun
                ? $"[Dry Run] Hoàn tất quét {unfollowedCount} tài khoản đang theo dõi."
                : $"Hoàn tất: Đã bỏ theo dõi {unfollowedCount} | Bỏ qua: {skippedCount} | Không xử lý được: {failedCount}.";
            Report(string.Empty, doneMsg);
            log($"=== {doneMsg} ===");
        }

        private static async Task EnsureFollowingTabSelectedAsync(IPage page, Action<string> log, CancellationToken ct)
        {
            try
            {
                var followingTab = page.Locator("[role='main'] [role='tab'][aria-selected='false'], [role='main'] a[href*='/following']")
                    .Filter(new LocatorFilterOptions
                    {
                        HasTextRegex = new Regex("^(Đang theo dõi|Following)$", RegexOptions.IgnoreCase)
                    })
                    .First;

                if (await followingTab.CountAsync() > 0 && await followingTab.IsVisibleAsync())
                {
                    string? selected = await followingTab.GetAttributeAsync("aria-selected");
                    if (!string.Equals(selected, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        await followingTab.ClickAsync();
                        log("Đã chuyển sang tab 'Đang theo dõi' (Following).");
                        await Task.Delay(2500, ct);
                    }
                }
            }
            catch
            {
                // Trang đã ở sẵn tab Đang theo dõi
            }
        }

        private static async Task<FollowingTargetInfo?> TryFindNextFollowingTargetAsync(IPage page, int seqId)
        {
            string tag = $"uf_{seqId}";
            try
            {
                return await page.EvaluateAsync<FollowingTargetInfo?>(@"(tag) => {
                    const main = document.querySelector('[role=""main""]') || document.body;
                    const buttons = Array.from(main.querySelectorAll('[role=""button""], button'));

                    // Ưu tiên 1: Nút dấu '...' với aria-label 'Lựa chọn khác cho <Tên>' / 'More options for <Name>'
                    for (const b of buttons) {
                        if (b.getAttribute('data-fbap-uf-seen') === '1') continue;
                        if (b.getAttribute('aria-disabled') === 'true' || b.disabled) continue;
                        if (b.closest('[role=""dialog""], [role=""menu""]')) continue;

                        const rect = b.getBoundingClientRect();
                        const style = window.getComputedStyle(b);
                        if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                        const aria = (b.getAttribute('aria-label') || '').trim();
                        const m = aria.match(/^(?:Lựa chọn khác cho|More options for|Actions for)\s+(.+)$/i);
                        if (!m) continue;

                        const name = m[1].trim();
                        // Loại trừ nút tiêu đề mục như 'Lựa chọn khác cho người theo dõi'
                        if (/^(người theo dõi|đang theo dõi|bạn bè|followers|following|friends)$/i.test(name)) continue;
                        if (rect.width > 44) continue;

                        b.setAttribute('data-fbap-uf-seen', '1');
                        b.setAttribute('data-fbap-uf-id', tag);
                        return { tag, name, mode: 'more_menu' };
                    }

                    // Ưu tiên 2: Nút trực tiếp 'Đang theo dõi' / 'Following' trên từng dòng
                    for (const b of buttons) {
                        if (b.getAttribute('data-fbap-uf-seen') === '1') continue;
                        if (b.getAttribute('aria-disabled') === 'true' || b.disabled) continue;
                        if (b.closest('[role=""dialog""], [role=""menu""], [role=""tablist""]')) continue;

                        const rect = b.getBoundingClientRect();
                        const style = window.getComputedStyle(b);
                        if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;

                        const aria = (b.getAttribute('aria-label') || '').trim();
                        const text = (b.innerText || '').trim().replace(/\s+/g, ' ');
                        if (!/^(Đang theo dõi|Following)$/i.test(text) && !/^(Đang theo dõi|Following)$/i.test(aria)) continue;

                        // Tìm tên tài khoản trong cùng dòng
                        let name = '';
                        let container = b.parentElement;
                        for (let depth = 0; depth < 5 && container; depth++) {
                            const links = Array.from(container.querySelectorAll('a[href]'));
                            const nameLink = links.find(a => (a.innerText || '').trim().length > 1);
                            if (nameLink) {
                                name = (nameLink.innerText || '').trim().split('\n')[0].trim();
                                break;
                            }
                            container = container.parentElement;
                        }
                        if (!name) name = 'Tài khoản #' + tag;

                        b.setAttribute('data-fbap-uf-seen', '1');
                        b.setAttribute('data-fbap-uf-id', tag);
                        return { tag, name, mode: 'direct_btn' };
                    }

                    return null;
                }", tag);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<bool> TryUnfollowTargetAsync(
            IPage page,
            FollowingTargetInfo target,
            Action<string> log,
            CancellationToken ct)
        {
            var btn = page.Locator($"[data-fbap-uf-id='{target.Tag}']").First;
            if (await btn.CountAsync() == 0) return false;

            try
            {
                await btn.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                await Task.Delay(250, ct);
                await btn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                await Task.Delay(1000, ct);

                // Tìm mục 'Bỏ theo dõi' / 'Unfollow' trong menu hoặc dialog vừa mở
                string menuMarker = $"ufmenu_{Guid.NewGuid():N}";
                bool foundMenuItem = await page.EvaluateAsync<bool>(@"(marker) => {
                    const popups = Array.from(document.querySelectorAll('[role=""menu""], [role=""dialog""], [role=""alertdialog""]'));
                    for (let i = popups.length - 1; i >= 0; i--) {
                        const p = popups[i];
                        const pr = p.getBoundingClientRect();
                        if (pr.width <= 0 || pr.height <= 0) continue;

                        const items = Array.from(p.querySelectorAll('[role=""menuitem""], [role=""button""], button'));
                        for (const it of items) {
                            const r = it.getBoundingClientRect();
                            if (r.width <= 0 || r.height <= 0) continue;
                            if (it.getAttribute('aria-disabled') === 'true' || it.disabled) continue;
                            const t = (it.innerText || '').trim().replace(/\s+/g, ' ');
                            const a = (it.getAttribute('aria-label') || '').trim();
                            if (/^(Bỏ theo dõi|Bỏ thích và bỏ theo dõi|Unfollow|Unlike and unfollow)(\s|$)/i.test(t) ||
                                /^(Bỏ theo dõi|Bỏ thích và bỏ theo dõi|Unfollow|Unlike and unfollow)(\s|$)/i.test(a)) {
                                it.setAttribute('data-fbap-uf-click', marker);
                                return true;
                            }
                        }
                    }
                    return false;
                }", menuMarker);

                if (foundMenuItem)
                {
                    var menuItem = page.Locator($"[data-fbap-uf-click='{menuMarker}']").First;
                    await menuItem.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                    await Task.Delay(900, ct);

                    // Nếu Facebook hỏi xác nhận thêm (Xác nhận / Bỏ theo dõi / Confirm / Unfollow) thì bấm luôn
                    var confirmDlg = await GetTopVisibleDialogAsync(page);
                    if (confirmDlg != null)
                    {
                        var confirmRegex = new Regex(@"^(Xác nhận|Bỏ theo dõi|Có|Đồng ý|Confirm|Unfollow|Yes)$", RegexOptions.IgnoreCase);
                        string? confirmed = await TryClickDialogButtonAsync(confirmDlg, confirmRegex, ct);
                        if (confirmed != null)
                        {
                            await Task.Delay(800, ct);
                        }
                    }

                    return true;
                }

                // Nếu là nút 'Đang theo dõi' trực tiếp và tự đổi thành 'Theo dõi' mà không mở menu -> thành công
                if (target.Mode == "direct_btn")
                {
                    try
                    {
                        string afterText = (await btn.InnerTextAsync()).Trim();
                        string afterAria = (await btn.GetAttributeAsync("aria-label")) ?? string.Empty;
                        if (Regex.IsMatch(afterText, "^(Theo dõi|Follow)$", RegexOptions.IgnoreCase) ||
                            Regex.IsMatch(afterAria, "^(Theo dõi|Follow)$", RegexOptions.IgnoreCase))
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // Nút đã bị gỡ khỏi danh sách Đang theo dõi -> thành công
                        return true;
                    }
                }

                // Đóng menu nếu không có mục Bỏ theo dõi
                await page.Keyboard.PressAsync("Escape");
                await Task.Delay(400, ct);
                return false;
            }
            catch (Exception ex)
            {
                log($"  Cảnh báo khi bỏ theo dõi '{target.Name}': {ex.Message}");
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                return false;
            }
            finally
            {
                try { await page.EvaluateAsync("(tag) => document.querySelector(`[data-fbap-uf-id=\"${tag}\"]`)?.removeAttribute('data-fbap-uf-id')", target.Tag); } catch { }
            }
        }

        // ==========================================
        // TÍNH NĂNG RỜI NHÓM HÀNG LOẠT
        // ==========================================

        /// <summary>
        /// Lần lượt truy cập các nhóm đã lọc/chọn và thực hiện thao tác rời khỏi nhóm (Đã tham gia -> Rời nhóm -> Xác nhận).
        /// </summary>
        public async Task LeaveGroupsAsync(
            PostingIdentity identity,
            IReadOnlyList<LeaveGroupItem> targetGroups,
            LeaveGroupRunOptions options,
            Action<LeaveGroupItem, bool> onGroupCompleted,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryAcquireExclusive("Rời nhóm hàng loạt", out var exclusiveGuard, out string busyErr))
                throw new InvalidOperationException(busyErr);
            using var _ = exclusiveGuard;

            controller?.ReportProgress(0, targetGroups.Count, "Đang mở trình duyệt Facebook...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchPersistentBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            log("Đang mở Facebook và kiểm tra phiên đăng nhập...");
            await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (page.Url.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Chưa đăng nhập Facebook. Hãy bấm 'Đăng nhập FB' trước.");
            }

            controller?.ReportProgress(0, targetGroups.Count, $"Đang kiểm tra tư cách: {identity.DisplayName}...", isIndeterminate: true);
            await TrySwitchIdentityAsync(page, identity, log, ct);

            for (int i = 0; i < targetGroups.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, null, log, ct);
                var group = targetGroups[i];
                group.StatusText = "Đang vào nhóm...";
                controller?.ReportProgress(i, targetGroups.Count, $"[{i + 1}/{targetGroups.Count}] Đang rời: {group.GroupName}");
                log($"[{i + 1}/{targetGroups.Count}] Đang xử lý rời nhóm: {group.GroupName}");

                try
                {
                    bool actuallyLeft = await LeaveSingleGroupAsync(page, group, options.DryRun, log, ct);
                    onGroupCompleted(group, actuallyLeft);
                    controller?.ReportProgress(i + 1, targetGroups.Count, $"[{i + 1}/{targetGroups.Count}] Xong: {group.GroupName}");
                }
                catch (OperationCanceledException)
                {
                    group.StatusText = "Đã hủy";
                    throw;
                }
                catch (Exception ex)
                {
                    group.StatusText = "Lỗi";
                    log($"[{i + 1}/{targetGroups.Count}] LỖI khi rời nhóm '{group.GroupName}': {ex.Message}");
                    onGroupCompleted(group, false);
                    controller?.ReportProgress(i + 1, targetGroups.Count, $"[{i + 1}/{targetGroups.Count}] Lỗi: {group.GroupName}");
                }

                if (i < targetGroups.Count - 1)
                {
                    int minSec = Math.Max(2, options.MinDelaySeconds);
                    int maxSec = Math.Max(minSec, options.MaxDelaySeconds);
                    int waitSec = Random.Shared.Next(minSec, maxSec + 1);
                    log($"Đang nghỉ {waitSec} giây trước khi sang nhóm tiếp theo...");

                    for (int s = waitSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, null, log, ct);
                        controller?.ReportProgress(i + 1, targetGroups.Count, $"Đang nghỉ {s}s trước nhóm {i + 2}/{targetGroups.Count}...");
                        await Task.Delay(1000, ct);
                    }
                }
            }
        }

        private async Task<bool> LeaveSingleGroupAsync(
            IPage page,
            LeaveGroupItem group,
            bool dryRun,
            Action<string> log,
            CancellationToken ct)
        {
            await page.GotoAsync(group.GroupUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            // Xử lý popup chào mừng/thông báo nếu che phần đầu nhóm
            await DismissPreComposerModalsAsync(page, log, ct);

            // 1. Tìm nút 'Đã tham gia' / 'Joined' ở phần header nhóm
            string joinedMarker = $"joined_{Guid.NewGuid():N}";
            string headerState = await page.EvaluateAsync<string>(@"(marker) => {
                const main = document.querySelector('[role=""main""]') || document.body;
                const btns = Array.from(main.querySelectorAll('[role=""button""], button'));

                // Ưu tiên nút 'Đã tham gia' / 'Joined' hiển thị rõ ở phần đầu nhóm
                for (const b of btns) {
                    if (b.closest('[role=""dialog""], [role=""menu""]')) continue;
                    if (b.getAttribute('aria-disabled') === 'true' || b.disabled) continue;
                    const r = b.getBoundingClientRect();
                    const s = window.getComputedStyle(b);
                    if (r.width <= 0 || r.height <= 0 || r.y > 800 || s.display === 'none' || s.visibility === 'hidden') continue;

                    const t = (b.innerText || '').trim().replace(/\s+/g, ' ');
                    const a = (b.getAttribute('aria-label') || '').trim();
                    if (/^(Đã tham gia|Joined)$/i.test(t) || /^(Đã tham gia|Joined)$/i.test(a)) {
                        b.setAttribute('data-fbap-leave-btn', marker);
                        return 'joined';
                    }
                }

                // Kiểm tra xem đã không còn trong nhóm (hiện nút Tham gia nhóm / Join group) chưa
                for (const b of btns) {
                    if (b.closest('[role=""dialog""], [role=""menu""]')) continue;
                    const r = b.getBoundingClientRect();
                    const s = window.getComputedStyle(b);
                    if (r.width <= 0 || r.height <= 0 || r.y > 800 || s.display === 'none' || s.visibility === 'hidden') continue;

                    const t = (b.innerText || '').trim().replace(/\s+/g, ' ');
                    const a = (b.getAttribute('aria-label') || '').trim();
                    if (/^(Tham gia nhóm|Tham gia|Join group|Join)$/i.test(t) || /^(Tham gia nhóm|Join group)$/i.test(a)) {
                        return 'not_member';
                    }
                    if (/^(Hủy yêu cầu|Cancel request)$/i.test(t) || /^(Hủy yêu cầu|Cancel request)$/i.test(a)) {
                        b.setAttribute('data-fbap-leave-btn', marker);
                        return 'pending_request';
                    }
                }

                // Fallback: nút 'Xem thêm' / 'More' ở header nhóm
                for (const b of btns) {
                    if (b.closest('[role=""dialog""], [role=""menu""]')) continue;
                    const r = b.getBoundingClientRect();
                    const s = window.getComputedStyle(b);
                    if (r.width <= 0 || r.height <= 0 || r.y > 700 || s.display === 'none' || s.visibility === 'hidden') continue;
                    const a = (b.getAttribute('aria-label') || '').trim();
                    if (/^(Xem thêm|More)$/i.test(a)) {
                        b.setAttribute('data-fbap-leave-btn', marker);
                        return 'more';
                    }
                }

                return 'not_found';
            }", joinedMarker);

            if (headerState == "not_member")
            {
                group.StatusText = "Đã rời từ trước";
                log($"  → Nhóm '{group.GroupName}' không còn là thành viên (đã rời từ trước).");
                return true;
            }

            if (headerState == "not_found")
            {
                throw new Exception("Không tìm thấy nút 'Đã tham gia' (có thể nhóm đã bị khóa/xóa hoặc cần kiểm tra lại URL).");
            }

            if (dryRun)
            {
                group.StatusText = "[Dry Run] Sẵn sàng rời";
                log($"  [Dry Run] Tìm thấy nút trạng thái ({headerState}) tại '{group.GroupName}' — bỏ qua bấm Rời nhóm thật.");
                try { await page.EvaluateAsync("(m) => document.querySelector(`[data-fbap-leave-btn=\"${m}\"]`)?.removeAttribute('data-fbap-leave-btn')", joinedMarker); } catch { }
                return false;
            }

            var triggerBtn = page.Locator($"[data-fbap-leave-btn='{joinedMarker}']").First;
            try
            {
                await triggerBtn.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                await Task.Delay(250, ct);
                await triggerBtn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
            }
            finally
            {
                try { await page.EvaluateAsync("(m) => document.querySelector(`[data-fbap-leave-btn=\"${m}\"]`)?.removeAttribute('data-fbap-leave-btn')", joinedMarker); } catch { }
            }

            await Task.Delay(1300, ct);

            // Nếu là hủy yêu cầu tham gia đang chờ duyệt -> chỉ cần bấm xác nhận nếu có
            if (headerState == "pending_request")
            {
                var confirmPending = await GetTopVisibleDialogAsync(page);
                if (confirmPending != null)
                {
                    var confirmRegex = new Regex(@"^(Hủy yêu cầu|Xác nhận|Đồng ý|Cancel request|Confirm|Yes)(\s|$)", RegexOptions.IgnoreCase);
                    await TryClickDialogButtonAsync(confirmPending, confirmRegex, ct);
                    await Task.Delay(1200, ct);
                }
                group.StatusText = "Đã hủy yêu cầu tham gia";
                log($"  ✓ Đã hủy yêu cầu tham gia nhóm '{group.GroupName}'.");
                return true;
            }

            // 2. Chọn mục 'Rời nhóm' / 'Rời khỏi nhóm' / 'Leave group' trong menu dropdown vừa mở
            string leaveItemMarker = $"leaveitem_{Guid.NewGuid():N}";
            bool foundLeaveMenuItem = await page.EvaluateAsync<bool>(@"(marker) => {
                const popups = Array.from(document.querySelectorAll('[role=""menu""], [role=""dialog""], [role=""alertdialog""]'));
                for (let i = popups.length - 1; i >= 0; i--) {
                    const p = popups[i];
                    const pr = p.getBoundingClientRect();
                    if (pr.width <= 0 || pr.height <= 0) continue;

                    const items = Array.from(p.querySelectorAll('[role=""menuitem""], [role=""button""], button'));
                    for (const it of items) {
                        const r = it.getBoundingClientRect();
                        if (r.width <= 0 || r.height <= 0) continue;
                        if (it.getAttribute('aria-disabled') === 'true' || it.disabled) continue;

                        const t = (it.innerText || '').trim().replace(/\s+/g, ' ');
                        const a = (it.getAttribute('aria-label') || '').trim();
                        if (/^(Rời nhóm|Rời khỏi nhóm|Leave group)(\s|$)/i.test(t) ||
                            /^(Rời nhóm|Rời khỏi nhóm|Leave group)(\s|$)/i.test(a)) {
                            it.setAttribute('data-fbap-leave-item', marker);
                            return true;
                        }
                    }
                }
                return false;
            }", leaveItemMarker);

            if (!foundLeaveMenuItem)
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                throw new Exception("Đã mở menu nhưng không tìm thấy mục 'Rời nhóm'.");
            }

            var leaveMenuItem = page.Locator($"[data-fbap-leave-item='{leaveItemMarker}']").First;
            await leaveMenuItem.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
            await Task.Delay(1500, ct);

            // 3. Xác nhận trên hộp thoại hỏi 'Rời khỏi nhóm?' (hỗ trợ tối đa 2 bước xác nhận nếu có)
            var leaveConfirmRegex = new Regex(@"^(Rời nhóm|Rời khỏi nhóm|Rời nhóm và xóa|Xác nhận|Đồng ý|Leave group|Leave|Confirm|Yes)(\s|$)", RegexOptions.IgnoreCase);
            for (int step = 0; step < 2; step++)
            {
                var confirmDialog = await GetTopVisibleDialogAsync(page);
                if (confirmDialog == null) break;

                string? clicked = await TryClickDialogButtonAsync(confirmDialog, leaveConfirmRegex, ct);
                if (clicked == null) break;

                log($"  → Đã bấm xác nhận '{clicked}'...");
                await Task.Delay(1800, ct);
            }

            group.StatusText = "Đã rời nhóm";
            log($"  ✓ Đã rời nhóm thành công: {group.GroupName}");
            return true;
        }

        // ==========================================
        // TÍNH NĂNG GHÉ THĂM BẠN BÈ TƯƠNG TÁC / THEO DÕI & LIKE BÀI VIẾT
        // ==========================================

        private sealed class ScrapedProfileEntry
        {
            [JsonPropertyName("key")]
            public string Key { get; set; } = string.Empty;

            [JsonPropertyName("name")]
            public string Name { get; set; } = string.Empty;

            [JsonPropertyName("url")]
            public string Url { get; set; } = string.Empty;
        }

        /// <summary>
        /// Quét danh sách bạn bè tương tác gần đây, bạn bè, đang theo dõi và người theo dõi trên Facebook.
        /// Tận dụng Chrome đang hoạt động cùng tư cách và xếp hàng tuần tự trong hàng đợi chung.
        /// </summary>
        public async Task<List<VisitTargetItem>> ScanRecentContactsAsync(
            PostingIdentity identity,
            VisitFriendsScanOptions options,
            Action<string> log,
            CancellationToken ct)
        {
            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Quét danh sách", identity, options.BrowserChannel, out var lease, out string joinErr))
                throw new InvalidOperationException(joinErr);

            await using (lease!)
            {
                if (lease.IsReusingRunningBrowser)
                    log($"♻ Tận dụng Chrome đang hoạt động ({identity.DisplayName}) — Quét danh sách đã vào hàng đợi chung.");

                List<VisitTargetItem> scanned = new();
                await lease.EnqueueAndWaitAsync(
                    $"Quét danh sách bạn bè ({identity.DisplayName})",
                    TimeSpan.Zero,
                    async (page, workCt) =>
                    {
                        scanned = await ScanRecentContactsOnPageAsync(page, options, log, workCt);
                    },
                    log,
                    null,
                    null,
                    ct);

                return scanned;
            }
        }

        private async Task<List<VisitTargetItem>> ScanRecentContactsOnPageAsync(
            IPage page,
            VisitFriendsScanOptions options,
            Action<string> log,
            CancellationToken ct)
        {
            var session = await GetFacebookSessionIdentityAsync(page);
            int maxPerSource = Math.Clamp(options.MaxProfilesPerSource, 1, 100);
            var merged = new Dictionary<string, (VisitTargetItem Item, List<string> Sources)>(StringComparer.OrdinalIgnoreCase);

            void MergeEntries(IEnumerable<ScrapedProfileEntry> entries, string sourceLabel)
            {
                int added = 0;
                foreach (var e in entries)
                {
                    if (added >= maxPerSource) break;
                    if (string.IsNullOrWhiteSpace(e.Key) || string.IsNullOrWhiteSpace(e.Url) || string.IsNullOrWhiteSpace(e.Name))
                        continue;

                    // Loại trừ chính mình
                    if (!string.IsNullOrWhiteSpace(session.PersonalUserId) &&
                        (e.Key.Equals(session.PersonalUserId, StringComparison.OrdinalIgnoreCase) ||
                         e.Url.Contains($"id={session.PersonalUserId}", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (!string.IsNullOrWhiteSpace(session.ActiveAccountId) &&
                        (e.Key.Equals(session.ActiveAccountId, StringComparison.OrdinalIgnoreCase) ||
                         e.Url.Contains($"id={session.ActiveAccountId}", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (!string.IsNullOrWhiteSpace(session.ActiveName) && ProfileNamesMatch(e.Name, session.ActiveName))
                        continue;

                    if (merged.TryGetValue(e.Key, out var existing))
                    {
                        if (!existing.Sources.Contains(sourceLabel, StringComparer.OrdinalIgnoreCase))
                        {
                            existing.Sources.Add(sourceLabel);
                            existing.Item.SourceLabel = string.Join(", ", existing.Sources);
                        }
                        if (e.Name.Length > existing.Item.DisplayName.Length && !e.Name.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            existing.Item.DisplayName = e.Name;
                        }
                    }
                    else
                    {
                        var item = new VisitTargetItem
                        {
                            ProfileId = e.Key,
                            DisplayName = e.Name,
                            ProfileUrl = e.Url,
                            SourceLabel = sourceLabel,
                            IsSelected = true,
                            StatusText = "Sẵn sàng"
                        };
                        merged[e.Key] = (item, new List<string> { sourceLabel });
                        added++;
                    }
                }
            }

            if (options.IncludeRecentInteractions)
            {
                ct.ThrowIfCancellationRequested();
                log("Đang quét người tương tác gần đây từ Thông báo (facebook.com/notifications)...");
                var notifEntries = await ScrapeProfilesFromNotificationsAsync(page, maxPerSource, ct);
                MergeEntries(notifEntries, "Tương tác");
                log($"  → Quét được {notifEntries.Count} người từ Thông báo tương tác.");
            }

            if (options.IncludeFriends)
            {
                ct.ThrowIfCancellationRequested();
                log("Đang quét danh sách Bạn bè tương tác gần đây (facebook.com/me/friends)...");
                var friendEntries = await ScrapeProfilesFromListPageAsync(page, "https://www.facebook.com/me/friends", null, maxPerSource, ct);
                MergeEntries(friendEntries, "Bạn bè");
                log($"  → Quét được {friendEntries.Count} người từ danh sách Bạn bè.");
            }

            if (options.IncludeFollowing)
            {
                ct.ThrowIfCancellationRequested();
                log("Đang quét danh sách Đang theo dõi (facebook.com/me/following)...");
                var followingEntries = await ScrapeProfilesFromListPageAsync(page, "https://www.facebook.com/me/following", "^(Đang theo dõi|Following)$", maxPerSource, ct);
                MergeEntries(followingEntries, "Đang theo dõi");
                log($"  → Quét được {followingEntries.Count} người từ Đang theo dõi.");
            }

            if (options.IncludeFollowers)
            {
                ct.ThrowIfCancellationRequested();
                log("Đang quét danh sách Người theo dõi (facebook.com/me/followers)...");
                var followerEntries = await ScrapeProfilesFromListPageAsync(page, "https://www.facebook.com/me/followers", "^(Người theo dõi|Followers)$", maxPerSource, ct);
                MergeEntries(followerEntries, "Người theo dõi");
                log($"  → Quét được {followerEntries.Count} người từ Người theo dõi.");
            }

            // Ưu tiên người xuất hiện ở nhiều nguồn hoặc có tương tác gần đây lên đầu
            var result = merged.Values
                .OrderByDescending(x => x.Sources.Contains("Tương tác"))
                .ThenByDescending(x => x.Sources.Count)
                .Select(x => x.Item)
                .ToList();

            log($"=== Hoàn tất quét: tìm thấy {result.Count} hồ sơ duy nhất để ghé thăm & Like ===");
            return result;
        }

        private static async Task<List<ScrapedProfileEntry>> ScrapeProfilesFromNotificationsAsync(
            IPage page,
            int maxCount,
            CancellationToken ct)
        {
            var results = new List<ScrapedProfileEntry>();
            try
            {
                await page.GotoAsync("https://www.facebook.com/notifications", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await Task.Delay(3000, ct);

                int scrollRounds = Math.Min(6, Math.Max(2, maxCount / 8));
                for (int i = 0; i < scrollRounds; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await page.Mouse.WheelAsync(0, 1200);
                    await Task.Delay(1100, ct);
                }

                var raw = await page.EvaluateAsync<ScrapedProfileEntry[]>(@"() => {
                    const reserved = new Set([
                        'groups','pages','events','watch','marketplace','messages','notifications','friends',
                        'settings','help','ads','ad_center','latest','photo','photo.php','videos','reel','reels',
                        'stories','gaming','memories','search','hashtag','business','login','privacy','policies',
                        'me','home','bookmarks','live','video','story.php','permalink.php','sharer','share','l.php',
                        'fundraisers','profile','saved','feeds','professional_dashboard','composer','ajax','api'
                    ]);
                    const badName = /^(xem tất cả|see all|chưa đọc|unread|tất cả|all|đánh dấu|mark as|thông báo|notifications|mới|trước đó|earlier|new|facebook)$/i;
                    const map = new Map();
                    const main = document.querySelector('[role=""main""]') || document.body;
                    const links = Array.from(main.querySelectorAll('a[href]'));

                    for (const a of links) {
                        const rawHref = a.href || '';
                        if (!rawHref.includes('facebook.com/')) continue;
                        let u;
                        try { u = new URL(rawHref); } catch { continue; }
                        if (!u.hostname.includes('facebook.com')) continue;

                        const pathParts = u.pathname.split('/').filter(Boolean);
                        let key = '';
                        let profileUrl = '';

                        if (pathParts.length === 1 && pathParts[0].toLowerCase() === 'profile.php') {
                            const id = u.searchParams.get('id');
                            if (id && /^\d+$/.test(id)) {
                                key = id;
                                profileUrl = 'https://www.facebook.com/profile.php?id=' + id;
                            }
                        } else if (pathParts.length >= 1) {
                            const first = pathParts[0];
                            const firstLower = first.toLowerCase();
                            if (!reserved.has(firstLower) && first.length >= 2) {
                                // Chấp nhận link profile trực tiếp hoặc link bài viết dạng /username/posts/...
                                if (pathParts.length === 1 || /^(posts|videos|photos|reels)$/i.test(pathParts[1])) {
                                    key = firstLower;
                                    profileUrl = 'https://www.facebook.com/' + first;
                                }
                            }
                        }

                        if (!key || !profileUrl) continue;

                        // Lấy tên từ thẻ <strong> đầu tiên trong thông báo hoặc text của link
                        let name = '';
                        const strong = a.querySelector('strong, b');
                        if (strong && strong.innerText) {
                            name = strong.innerText.trim().split('\n')[0].trim();
                        }
                        if (!name) {
                            const firstLine = (a.innerText || '').trim().split('\n')[0].trim();
                            if (firstLine.length >= 2 && firstLine.length <= 60) {
                                name = firstLine;
                            }
                        }
                        if (!name || name.length < 2 || name.length > 80 || badName.test(name)) continue;
                        if (/\d+\s*(giờ|phút|ngày|tuần|tháng|năm|hr|min|day|wk)/i.test(name)) continue;

                        if (!map.has(key)) {
                            map.set(key, { key, name, url: profileUrl });
                        }
                    }
                    return Array.from(map.values());
                }");

                if (raw != null)
                {
                    results.AddRange(raw.Take(maxCount));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Trả về danh sách đã quét được (nếu có)
            }

            return results;
        }

        private static async Task<List<ScrapedProfileEntry>> ScrapeProfilesFromListPageAsync(
            IPage page,
            string listUrl,
            string? tabNameRegex,
            int maxCount,
            CancellationToken ct)
        {
            var results = new List<ScrapedProfileEntry>();
            try
            {
                await page.GotoAsync(listUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await Task.Delay(3200, ct);

                if (!string.IsNullOrWhiteSpace(tabNameRegex))
                {
                    try
                    {
                        var tab = page.Locator("[role='main'] [role='tab']")
                            .Filter(new LocatorFilterOptions { HasTextRegex = new Regex(tabNameRegex, RegexOptions.IgnoreCase) })
                            .First;
                        if (await tab.CountAsync() > 0 && await tab.IsVisibleAsync())
                        {
                            string? selected = await tab.GetAttributeAsync("aria-selected");
                            if (!string.Equals(selected, "true", StringComparison.OrdinalIgnoreCase))
                            {
                                await tab.ClickAsync();
                                await Task.Delay(2500, ct);
                            }
                        }
                    }
                    catch
                    {
                        // Bỏ qua nếu tab đã đang mở sẵn
                    }
                }

                int scrollRounds = Math.Min(8, Math.Max(2, maxCount / 8));
                for (int i = 0; i < scrollRounds; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await page.Mouse.WheelAsync(0, 1400);
                    await Task.Delay(1200, ct);
                }

                var raw = await page.EvaluateAsync<ScrapedProfileEntry[]>(@"() => {
                    const reserved = new Set([
                        'groups','pages','events','watch','marketplace','messages','notifications','friends',
                        'settings','help','ads','ad_center','latest','photo','photo.php','videos','reel','reels',
                        'stories','gaming','memories','search','hashtag','business','login','privacy','policies',
                        'me','home','bookmarks','live','video','story.php','permalink.php','sharer','share','l.php',
                        'fundraisers','profile','saved','feeds','professional_dashboard','composer','ajax','api',
                        'about','followers','following','friends_all','friends_recent','friends_mutual','sk'
                    ]);
                    const badName = /^(bạn chung|mutual friend|xem tất cả|see all|chỉnh sửa|edit|thêm bạn bè|add friend|nhắn tin|message|theo dõi|đang theo dõi|follow|following|người theo dõi|followers|bạn bè|friends|lời mời|requests|gợi ý|suggestions|sinh nhật|birthdays|tất cả bạn bè|all friends|đã thêm gần đây|recently added)$/i;
                    const map = new Map();
                    const main = document.querySelector('[role=""main""]') || document.body;
                    const links = Array.from(main.querySelectorAll('a[href]'));

                    for (const a of links) {
                        if (a.closest('[role=""tablist""], [role=""navigation""]')) continue;
                        const rect = a.getBoundingClientRect();
                        if (rect.width <= 0 || rect.height <= 0) continue;

                        const rawHref = a.href || '';
                        if (!rawHref.includes('facebook.com/')) continue;
                        let u;
                        try { u = new URL(rawHref); } catch { continue; }
                        if (!u.hostname.includes('facebook.com')) continue;

                        const pathParts = u.pathname.split('/').filter(Boolean);
                        let key = '';
                        let profileUrl = '';

                        if (pathParts.length === 1 && pathParts[0].toLowerCase() === 'profile.php') {
                            const id = u.searchParams.get('id');
                            const sk = u.searchParams.get('sk') || '';
                            if (sk) continue; // Bỏ qua các tab con như ?id=...&sk=friends
                            if (id && /^\d+$/.test(id)) {
                                key = id;
                                profileUrl = 'https://www.facebook.com/profile.php?id=' + id;
                            }
                        } else if (pathParts.length === 1) {
                            const first = pathParts[0];
                            const firstLower = first.toLowerCase();
                            if (!reserved.has(firstLower) && first.length >= 2) {
                                key = firstLower;
                                profileUrl = 'https://www.facebook.com/' + first;
                            }
                        }

                        if (!key || !profileUrl) continue;

                        const text = (a.innerText || '').trim().split('\n')[0].trim();
                        if (!text || text.length < 2 || text.length > 80) continue;
                        if (badName.test(text)) continue;
                        if (/^\d+\s*(bạn chung|mutual|người theo dõi|followers)/i.test(text)) continue;

                        if (!map.has(key)) {
                            map.set(key, { key, name: text, url: profileUrl });
                        }
                    }
                    return Array.from(map.values());
                }");

                if (raw != null)
                {
                    results.AddRange(raw.Take(maxCount));
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Bỏ qua lỗi từng nguồn riêng lẻ
            }

            return results;
        }

        /// <summary>
        /// Ghé thăm tuần tự tường cá nhân của danh sách bạn bè / người theo dõi đã chọn và Like bài viết mới nhất của họ.
        /// Tận dụng Chrome đang hoạt động cùng tư cách và xếp hàng từng người (1 đơn vị = thao tác xong tại 1 người bạn).
        /// </summary>
        public async Task<(int VisitedCount, int TotalLikes)> VisitProfilesAndLikeAsync(
            PostingIdentity identity,
            IReadOnlyList<VisitTargetItem> targets,
            VisitFriendsRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            if (!FacebookSessionCoordinator.Shared.TryJoinSharedSession("Ghé thăm & Like", identity, options.BrowserChannel, out var lease, out string joinErr))
                throw new InvalidOperationException(joinErr);

            await using (lease!)
            {
                if (lease.IsReusingRunningBrowser)
                {
                    log($"♻ Tận dụng Chrome đang hoạt động ({identity.DisplayName}) — Ghé thăm & Like đã vào hàng đợi chung.");
                    controller?.ReportProgress(0, targets.Count, "Đã vào hàng đợi Chrome dùng chung...", isIndeterminate: true);
                }
                else
                {
                    controller?.ReportProgress(0, targets.Count, "Đang mở trình duyệt Facebook...", isIndeterminate: true);
                }

                int visitedCount = 0;
                int totalLikes = 0;
                TimeSpan nextWait = TimeSpan.Zero;

                for (int i = 0; i < targets.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(controller, null, log, ct);
                    int targetIdx = i;
                    var target = targets[i];

                    await lease.EnqueueAndWaitAsync(
                        $"Ghé thăm {targetIdx + 1}/{targets.Count}: {target.DisplayName}",
                        nextWait,
                        async (page, workCt) =>
                        {
                            target.StatusText = "Đang ghé thăm...";
                            controller?.ReportProgress(targetIdx, targets.Count, $"[{targetIdx + 1}/{targets.Count}] Đang ghé tường: {target.DisplayName}");
                            log($"[{targetIdx + 1}/{targets.Count}] Đang ghé tường: {target.DisplayName} ({target.ProfileUrl})");

                            try
                            {
                                int likedForProfile = await VisitSingleProfileAndLikeAsync(page, target, options, targetIdx + 1, targets.Count, log, workCt, controller);
                                visitedCount++;
                                totalLikes += likedForProfile;
                                controller?.ReportProgress(targetIdx + 1, targets.Count, $"[{targetIdx + 1}/{targets.Count}] Xong: {target.DisplayName} (Like: {likedForProfile})");
                            }
                            catch (OperationCanceledException)
                            {
                                target.StatusText = "Đã hủy";
                                throw;
                            }
                            catch (Exception ex)
                            {
                                target.StatusText = "Lỗi";
                                log($"[{targetIdx + 1}/{targets.Count}] LỖI khi ghé '{target.DisplayName}': {ex.Message}");
                                controller?.ReportProgress(targetIdx + 1, targets.Count, $"[{targetIdx + 1}/{targets.Count}] Lỗi: {target.DisplayName}");
                            }
                        },
                        log,
                        waitMsg => controller?.ReportProgress(targetIdx, targets.Count, waitMsg),
                        controller,
                        ct);

                    if (i < targets.Count - 1)
                    {
                        int minSec = Math.Max(2, options.MinProfileDelaySeconds);
                        int maxSec = Math.Max(minSec, options.MaxProfileDelaySeconds);
                        int waitSec = Random.Shared.Next(minSec, maxSec + 1);
                        nextWait = TimeSpan.FromSeconds(waitSec);
                        log($"Đã xếp người bạn {i + 2}/{targets.Count} vào hàng đợi (trọng số chờ {waitSec}s)...");
                    }
                }

                return (visitedCount, totalLikes);
            }
        }

        private async Task<int> VisitSingleProfileAndLikeAsync(
            IPage page,
            VisitTargetItem target,
            VisitFriendsRunOptions options,
            int profileIndex,
            int totalProfiles,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            await page.GotoAsync(target.ProfileUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            await DismissPreComposerModalsAsync(page, log, ct);

            // Cuộn nhẹ xuống dưới phần ảnh bìa/tiểu sử để Facebook tải các bài viết trên tường
            await page.Mouse.WheelAsync(0, 650);
            await Task.Delay(1500, ct);

            int likesGoal = Math.Max(1, options.LikesPerProfile);
            int maxPostsToInspect = Math.Max(likesGoal * 2 + 2, 6);
            int inspected = 0;
            int likedCount = 0;
            int emptyScrolls = 0;
            int postCounter = 0;

            while (likedCount < likesGoal && inspected < maxPostsToInspect)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, null, log, ct);

                var postLocator = await TryFindNextUnstrolledPostAsync(page, ++postCounter);
                if (postLocator == null)
                {
                    emptyScrolls++;
                    if (emptyScrolls > 6)
                    {
                        log("  → Không thấy thêm bài viết công khai nào trên tường này.");
                        break;
                    }

                    await page.Mouse.WheelAsync(0, Random.Shared.Next(650, 1050));
                    await Task.Delay(Random.Shared.Next(1300, 2100), ct);
                    continue;
                }

                emptyScrolls = 0;
                inspected++;

                try
                {
                    await postLocator.EvaluateAsync("el => el.scrollIntoView({ behavior: 'smooth', block: 'center' })");
                }
                catch
                {
                    // Bỏ qua nếu DOM thay đổi
                }

                await Task.Delay(Random.Shared.Next(1000, 1800), ct);
                await WaitIfPausedAsync(controller, null, log, ct);

                if (options.DryRun)
                {
                    likedCount++;
                    target.StatusText = $"[Dry Run] Tìm thấy {likedCount}/{likesGoal} bài";
                    controller?.ReportProgress(profileIndex - 1, totalProfiles, $"[{profileIndex}/{totalProfiles}] {target.DisplayName} — Dry Run ({likedCount}/{likesGoal} bài)");
                    log($"  [Bài #{inspected}] [Dry Run] Tìm thấy bài viết (KHÔNG bấm Like thật).");
                }
                else
                {
                    if (await TryLikePostAsync(postLocator, ct))
                    {
                        likedCount++;
                        target.StatusText = $"Đang Like ({likedCount}/{likesGoal})";
                        controller?.ReportProgress(profileIndex - 1, totalProfiles, $"[{profileIndex}/{totalProfiles}] {target.DisplayName} — Đã Like {likedCount}/{likesGoal}");
                        log($"  [Bài #{inspected}] ✓ Đã Like ({likedCount}/{likesGoal}).");

                        if (likedCount < likesGoal)
                        {
                            int minLikeMs = Math.Max(1, options.MinLikeDelaySeconds) * 1000;
                            int maxLikeMs = Math.Max(minLikeMs, options.MaxLikeDelaySeconds * 1000);
                            int waitMs = Random.Shared.Next(minLikeMs, maxLikeMs + 1);
                            for (int w = 0; w < waitMs; w += 500)
                            {
                                ct.ThrowIfCancellationRequested();
                                await WaitIfPausedAsync(controller, null, log, ct);
                                await Task.Delay(Math.Min(500, waitMs - w), ct);
                            }
                        }
                    }
                    else
                    {
                        log($"  [Bài #{inspected}] - Bỏ qua (đã Like trước đó hoặc không có nút Like).");
                    }
                }

                if (likedCount < likesGoal && inspected < maxPostsToInspect)
                {
                    await page.Mouse.WheelAsync(0, Random.Shared.Next(400, 750));
                    await Task.Delay(Random.Shared.Next(900, 1500), ct);
                }
            }

            string prefix = options.DryRun ? "[Dry Run] " : string.Empty;
            target.StatusText = likedCount > 0
                ? $"{prefix}Xong (Like: {likedCount}/{likesGoal})"
                : $"{prefix}Xong (không có bài mới để Like)";
            log($"  ✓ Hoàn tất ghé '{target.DisplayName}': đã Like {likedCount}/{likesGoal} bài (kiểm tra {inspected} bài).");
            return likedCount;
        }

        private static async Task<string?> TryReadCurrentProfileNameAsync(IPage page)
        {
            try
            {
                return await page.EvaluateAsync<string?>(@"() => {
                    const link = document.querySelector('a[href=""/me/""], a[href*=""facebook.com/me""], a[aria-label=""Trang cá nhân""], a[aria-label=""Profile""]');
                    if (link && link.innerText) return link.innerText.trim().split('\n')[0].trim();
                    return null;
                }");
            }
            catch
            {
                return null;
            }
        }

        internal Task<IBrowserContext> LaunchSharedPersistentBrowserAsync(
            IPlaywright playwright,
            string browserChannel,
            Action<string> log)
            => LaunchPersistentBrowserAsync(playwright, browserChannel, headless: false, log);

        internal async Task PrepareSharedFacebookSessionAsync(
            IPage page,
            PostingIdentity targetIdentity,
            Action<string> log,
            CancellationToken ct)
        {
            log($"Đang mở Facebook và thiết lập phiên dùng chung cho tư cách: {targetIdentity.DisplayName}...");
            await page.GotoAsync("https://www.facebook.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (page.Url.Contains("login", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Chưa đăng nhập Facebook. Hãy bấm 'Đăng nhập' trước.");
            }

            await TrySwitchIdentityAsync(page, targetIdentity, log, ct);
        }

        private async Task<IBrowserContext> LaunchPersistentBrowserAsync(
            IPlaywright playwright,
            string browserChannel,
            bool headless,
            Action<string> log)
        {
            var options = new BrowserTypeLaunchPersistentContextOptions
            {
                Headless = headless,
                ViewportSize = ViewportSize.NoViewport,
                Args = new[] { "--start-maximized", "--disable-notifications" }
            };

            if (!string.IsNullOrWhiteSpace(browserChannel) &&
                !browserChannel.Equals("chromium", StringComparison.OrdinalIgnoreCase))
            {
                options.Channel = browserChannel;
            }

            try
            {
                return await playwright.Chromium.LaunchPersistentContextAsync(_profileDir, options);
            }
            catch (Exception ex) when (!string.IsNullOrEmpty(options.Channel))
            {
                string failedChannel = options.Channel;

                // Nếu chọn Chrome nhưng máy chưa cài Chrome -> thử tự động chuyển sang Microsoft Edge (có sẵn trên Windows 10/11)
                if (!failedChannel.Equals("msedge", StringComparison.OrdinalIgnoreCase))
                {
                    log($"Không mở được trình duyệt '{failedChannel}' ({ex.Message}). Đang thử chuyển sang Microsoft Edge...");
                    options.Channel = "msedge";
                    try
                    {
                        return await playwright.Chromium.LaunchPersistentContextAsync(_profileDir, options);
                    }
                    catch
                    {
                        // Tiếp tục fallback sang Chromium tích hợp
                    }
                }

                log($"Không mở được trình duyệt '{failedChannel}'. Tự chuyển sang nhân Chromium tích hợp...");
                options.Channel = null;
                return await playwright.Chromium.LaunchPersistentContextAsync(_profileDir, options);
            }
        }
    }
}
