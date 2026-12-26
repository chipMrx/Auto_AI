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
    public class YouTubePlaywrightService
    {
        private readonly string _profileDir;

        public YouTubePlaywrightService()
        {
            _profileDir = AppPaths.YouTubeProfileDirectory;
            Directory.CreateDirectory(_profileDir);
        }

        public string ProfileDirectory => _profileDir;

        public bool HasSavedYouTubeProfile()
        {
            string cookies1 = Path.Combine(_profileDir, "Default", "Network", "Cookies");
            string cookies2 = Path.Combine(_profileDir, "Default", "Cookies");
            return (File.Exists(cookies1) && new FileInfo(cookies1).Length > 0)
                   || (File.Exists(cookies2) && new FileInfo(cookies2).Length > 0);
        }

        public void LogoutYouTube(Action<string>? log = null)
        {
            try
            {
                if (Directory.Exists(_profileDir))
                {
                    Directory.Delete(_profileDir, recursive: true);
                }
                Directory.CreateDirectory(_profileDir);
                log?.Invoke("Đã đăng xuất YouTube và xóa phiên lưu cục bộ (yt_profile).");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Không thể xóa phiên YouTube vì thư mục yt_profile đang được trình duyệt sử dụng. Hãy đóng trình duyệt YouTube rồi thử lại. ({ex.Message})", ex);
            }
        }

        /// <summary>
        /// Mở trình duyệt Chrome/Edge thật (KHÔNG gắn cờ automation để tránh Google chặn đăng nhập)
        /// dùng chung thư mục yt_profile để người dùng đăng nhập Google / YouTube 1 lần duy nhất.
        /// </summary>
        public async Task<bool> OpenForManualLoginAsync(string browserChannel, Action<string> log, CancellationToken ct)
        {
            Directory.CreateDirectory(_profileDir);
            string? nativeExe = FindNativeBrowserExecutable(browserChannel);

            if (!string.IsNullOrEmpty(nativeExe))
            {
                log($"Đang mở trình duyệt sạch ({Path.GetFileName(nativeExe)}) để đăng nhập YouTube (tránh Google chặn trình duyệt tự động)...");
                log("Hãy đăng nhập tài khoản Google/YouTube (và xác nhận 2FA nếu có), sau đó ĐÓNG cửa sổ trình duyệt này khi xong.");

                var psi = new ProcessStartInfo
                {
                    FileName = nativeExe,
                    Arguments = $"--user-data-dir=\"{_profileDir}\" --no-first-run --no-default-browser-check --start-maximized \"https://accounts.google.com/ServiceLogin?service=youtube&continue=https://www.youtube.com/\"",
                    UseShellExecute = false
                };

                using var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException($"Không khởi chạy được {nativeExe}.");

                using var reg = ct.Register(() =>
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                });

                try
                {
                    await proc.WaitForExitAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                    throw;
                }

                await Task.Delay(500, CancellationToken.None);
                bool hasProfile = HasSavedYouTubeProfile();
                log(hasProfile
                    ? "Đã lưu phiên đăng nhập YouTube cục bộ trong thư mục yt_profile."
                    : "Chưa thấy dữ liệu cookie đăng nhập trong yt_profile.");
                return hasProfile;
            }

            // Fallback dùng Playwright với cờ ẩn automation nếu không tìm thấy Chrome/Edge hệ thống
            using var playwright = await Playwright.CreateAsync();
            var context = await LaunchYouTubeBrowserAsync(playwright, browserChannel, headless: false, log);
            bool userClosed = false;
            bool detectedLoggedIn = false;

            async Task RefreshCookiesAsync()
            {
                try
                {
                    var cookies = await context.CookiesAsync(new[] { "https://www.youtube.com", "https://accounts.google.com" });
                    detectedLoggedIn = cookies.Any(c =>
                        (c.Name.Equals("SAPISID", StringComparison.OrdinalIgnoreCase) ||
                         c.Name.Equals("__Secure-3PAPISID", StringComparison.OrdinalIgnoreCase)) &&
                        !string.IsNullOrWhiteSpace(c.Value));
                }
                catch { }
            }

            try
            {
                var tcs = new TaskCompletionSource<bool>();
                context.Close += (_, _) => { userClosed = true; tcs.TrySetResult(true); };
                using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

                var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();
                page.FrameNavigated += async (_, frame) =>
                {
                    if (frame == page.MainFrame) await RefreshCookiesAsync();
                };

                log("Đang mở YouTube để đăng nhập... Hãy đăng nhập rồi ĐÓNG trình duyệt khi xong.");
                await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await RefreshCookiesAsync();
                await tcs.Task;
            }
            catch (PlaywrightException) when (userClosed) { }
            finally
            {
                if (!userClosed)
                {
                    await RefreshCookiesAsync();
                    try { await context.DisposeAsync(); } catch { }
                }
            }

            return detectedLoggedIn || HasSavedYouTubeProfile();
        }

        private static string? FindNativeBrowserExecutable(string preferredChannel)
        {
            var chromePaths = new[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe")
            };
            var edgePaths = new[]
            {
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
            };

            var order = string.Equals(preferredChannel, "msedge", StringComparison.OrdinalIgnoreCase)
                ? edgePaths.Concat(chromePaths)
                : chromePaths.Concat(edgePaths);

            return order.FirstOrDefault(File.Exists);
        }

        private async Task<IBrowserContext> LaunchYouTubeBrowserAsync(
            IPlaywright playwright,
            string browserChannel,
            bool headless,
            Action<string> log)
        {
            var options = new BrowserTypeLaunchPersistentContextOptions
            {
                Headless = headless,
                ViewportSize = ViewportSize.NoViewport,
                IgnoreDefaultArgs = new[] { "--enable-automation" },
                Args = new[]
                {
                    "--start-maximized",
                    "--disable-notifications",
                    "--disable-blink-features=AutomationControlled",
                    "--no-first-run"
                }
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
                string failed = options.Channel;
                if (!failed.Equals("msedge", StringComparison.OrdinalIgnoreCase))
                {
                    log($"Không mở được '{failed}' ({ex.Message}). Thử chuyển sang Microsoft Edge...");
                    options.Channel = "msedge";
                    try { return await playwright.Chromium.LaunchPersistentContextAsync(_profileDir, options); } catch { }
                }

                log($"Không mở được '{failed}'. Chuyển sang nhân Chromium tích hợp...");
                options.Channel = null;
                return await playwright.Chromium.LaunchPersistentContextAsync(_profileDir, options);
            }
        }

        private static async Task<bool> IsLoggedInYouTubeAsync(IPage page)
        {
            try
            {
                var cookies = await page.Context.CookiesAsync(new[] { "https://www.youtube.com" });
                bool hasAuthCookie = cookies.Any(c =>
                    (c.Name.Equals("SAPISID", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Equals("__Secure-3PAPISID", StringComparison.OrdinalIgnoreCase) ||
                     c.Name.Equals("SID", StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrWhiteSpace(c.Value));

                if (!hasAuthCookie) return false;

                var avatar = page.Locator("#avatar-btn, button[aria-label*='Tài khoản'], button[aria-label*='Account']").First;
                if (await avatar.CountAsync() > 0) return true;

                var signInBtn = page.Locator("a[href*='accounts.google.com/ServiceLogin']").First;
                if (await signInBtn.CountAsync() > 0 && await signInBtn.IsVisibleAsync())
                    return false;

                return hasAuthCookie;
            }
            catch
            {
                return false;
            }
        }

        private static async Task WaitIfPausedAsync(TaskExecutionController? controller, Action<string> log, CancellationToken ct)
        {
            if (controller == null || !controller.IsPaused) return;
            await controller.WaitIfPausedAsync(ct, log);
        }

        private static string CreateStableChannelId(string name, string handle)
        {
            string seed = !string.IsNullOrWhiteSpace(handle)
                ? handle.Trim().ToLowerInvariant()
                : NormalizeText(name).ToLowerInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
            return "yt_" + Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
        }

        private static string NormalizeText(string? s)
            => string.IsNullOrWhiteSpace(s) ? string.Empty : Regex.Replace(s.Trim(), @"\s+", " ");

        // ==========================================
        // ĐỒNG BỘ KÊNH & CHUYỂN KÊNH YOUTUBE
        // ==========================================

        private sealed class ScrapedYtChannel
        {
            [JsonPropertyName("name")]
            public string Name { get; set; } = string.Empty;

            [JsonPropertyName("handle")]
            public string Handle { get; set; } = string.Empty;

            [JsonPropertyName("isSelected")]
            public bool IsSelected { get; set; }

            [JsonPropertyName("index")]
            public int Index { get; set; }
        }

        private static async Task<(string Name, string Handle)> ReadActiveChannelFromMenuAsync(IPage page, CancellationToken ct)
        {
            try
            {
                var avatarBtn = page.Locator("#avatar-btn").First;
                if (await avatarBtn.CountAsync() == 0 || !await avatarBtn.IsVisibleAsync())
                    return (string.Empty, string.Empty);

                await avatarBtn.ClickAsync();
                await Task.Delay(1500, ct);

                var info = await page.EvaluateAsync<string[]>(@"() => {
                    const nameEl = document.querySelector('ytd-active-account-header-renderer #account-name, #account-name');
                    const handleEl = document.querySelector('ytd-active-account-header-renderer #channel-handle, #channel-handle');
                    const name = nameEl ? (nameEl.innerText || '').trim() : '';
                    const handle = handleEl ? (handleEl.innerText || '').trim() : '';
                    return [name, handle];
                }");

                await page.Keyboard.PressAsync("Escape");
                await Task.Delay(400, ct);
                return (info != null && info.Length > 0 ? NormalizeText(info[0]) : string.Empty,
                        info != null && info.Length > 1 ? NormalizeText(info[1]) : string.Empty);
            }
            catch
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
                return (string.Empty, string.Empty);
            }
        }

        private static async Task<List<ScrapedYtChannel>> OpenSwitchAccountListAsync(IPage page, CancellationToken ct)
        {
            var avatarBtn = page.Locator("#avatar-btn").First;
            if (await avatarBtn.CountAsync() == 0 || !await avatarBtn.IsVisibleAsync())
                return new List<ScrapedYtChannel>();

            await avatarBtn.ClickAsync();
            await Task.Delay(1500, ct);

            var switchItem = page.Locator("ytd-compact-link-renderer, tp-yt-paper-item")
                .Filter(new LocatorFilterOptions
                {
                    HasTextRegex = new Regex("Chuyển đổi tài khoản|Switch account", RegexOptions.IgnoreCase)
                })
                .First;

            if (await switchItem.CountAsync() == 0 || !await switchItem.IsVisibleAsync())
            {
                await page.Keyboard.PressAsync("Escape");
                return new List<ScrapedYtChannel>();
            }

            await switchItem.ClickAsync();
            await Task.Delay(1800, ct);

            var items = await page.EvaluateAsync<ScrapedYtChannel[]>(@"() => {
                const list = [];
                const renderers = Array.from(document.querySelectorAll('ytd-account-item-renderer'));
                renderers.forEach((el, idx) => {
                    const rect = el.getBoundingClientRect();
                    if (rect.width <= 0 || rect.height <= 0) return;
                    const nameEl = el.querySelector('#channel-title, yt-formatted-string#channel-title');
                    const metaEls = Array.from(el.querySelectorAll('yt-formatted-string'));
                    const name = nameEl ? (nameEl.innerText || '').trim() : (metaEls[0]?.innerText || '').trim();
                    let handle = '';
                    for (const m of metaEls) {
                        const t = (m.innerText || '').trim();
                        if (t.startsWith('@')) { handle = t; break; }
                    }
                    const isSelected = Boolean(el.querySelector('yt-icon[icon=""check""], [aria-label*=""đã chọn""], [aria-label*=""selected""]')) ||
                                       el.hasAttribute('selected');
                    if (name) {
                        list.push({ name, handle, isSelected, index: idx });
                    }
                });
                return list;
            }");

            return items?.ToList() ?? new List<ScrapedYtChannel>();
        }

        public async Task TrySwitchChannelAsync(IPage page, YouTubeChannelIdentity target, Action<string> log, CancellationToken ct)
        {
            if (target == null) return;
            log($"Đang kiểm tra kênh YouTube hiện tại cho: {target.DisplayName}...");

            try
            {
                var (curName, curHandle) = await ReadActiveChannelFromMenuAsync(page, ct);
                bool isPlaceholder = target.Name.Equals("Kênh YouTube chính", StringComparison.OrdinalIgnoreCase);

                if (isPlaceholder ||
                    (!string.IsNullOrWhiteSpace(target.Handle) && target.Handle.Equals(curHandle, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(curName) && curName.Equals(target.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    log($"✓ Đang ở đúng kênh YouTube: '{(string.IsNullOrEmpty(curName) ? target.Name : curName)}'.");
                    return;
                }

                var accounts = await OpenSwitchAccountListAsync(page, ct);
                var chosen = accounts.FirstOrDefault(a =>
                    (!string.IsNullOrWhiteSpace(target.Handle) && a.Handle.Equals(target.Handle, StringComparison.OrdinalIgnoreCase)) ||
                    a.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase));

                if (chosen != null)
                {
                    if (chosen.IsSelected)
                    {
                        await page.Keyboard.PressAsync("Escape");
                        log($"✓ Đang ở đúng kênh YouTube: '{chosen.Name}'.");
                        return;
                    }

                    log($"Đang chuyển sang kênh YouTube '{chosen.Name}'...");
                    await page.Locator("ytd-account-item-renderer").Nth(chosen.Index).ClickAsync();
                    await Task.Delay(4500, ct);
                    log($"✓ Đã chuyển sang kênh YouTube: '{chosen.Name}'.");
                    return;
                }

                await page.Keyboard.PressAsync("Escape");
                await Task.Delay(400, ct);
                log($"Cảnh báo: Không tìm thấy kênh '{target.Name}' trong danh sách Chuyển đổi tài khoản (giữ nguyên '{curName}').");
            }
            catch (Exception ex)
            {
                log($"Cảnh báo khi chuyển kênh YouTube: {ex.Message}");
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
            }
        }

        /// <summary>
        /// Đồng bộ danh sách kênh đã đăng ký CHỈ cho 1 kênh YouTube cụ thể (dùng trên màn hình chi tiết).
        /// </summary>
        public async Task<(List<YouTubeSubscriptionItem> Subscriptions, string? ResolvedName, string? ResolvedHandle)> SyncSubscriptionsForChannelAsync(
            YouTubeChannelIdentity targetChannel,
            string browserChannel,
            Action<string> log,
            CancellationToken ct)
        {
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, browserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            log($"Đang mở YouTube để đồng bộ kênh đã đăng ký cho: {targetChannel.DisplayName}...");
            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2800, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Bạn chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' ở mục YouTube trước.");

            await TrySwitchChannelAsync(page, targetChannel, log, ct);
            var (resolvedName, resolvedHandle) = await ReadActiveChannelFromMenuAsync(page, ct);
            var subs = await ScrapeSubscriptionsOnPageAsync(page, log, ct);
            log($"✓ Đã đồng bộ {subs.Count} kênh đã đăng ký cho '{targetChannel.DisplayName}'.");
            return (subs, resolvedName, resolvedHandle);
        }

        /// <summary>
        /// Đồng bộ TẤT CẢ các kênh YouTube (Kênh chính + Brand Accounts) và danh sách đăng ký riêng của từng kênh (dùng trên Dashboard).
        /// </summary>
        public async Task<YouTubeSyncResult> SyncChannelsAndSubscriptionsAsync(
            string browserChannel,
            Action<string> log,
            CancellationToken ct,
            IReadOnlyList<YouTubeChannelIdentity>? existingChannels = null)
        {
            var result = new YouTubeSyncResult();

            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, browserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            log("Đang mở YouTube kiểm tra đăng nhập và danh sách kênh...");
            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Bạn chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            var (activeName, activeHandle) = await ReadActiveChannelFromMenuAsync(page, ct);
            var switchedAccounts = await OpenSwitchAccountListAsync(page, ct);
            try { await page.Keyboard.PressAsync("Escape"); } catch { }
            await Task.Delay(400, ct);

            if (switchedAccounts.Count > 0)
            {
                for (int i = 0; i < switchedAccounts.Count; i++)
                {
                    var acc = switchedAccounts[i];
                    var matched = existingChannels?.FirstOrDefault(x =>
                        (!string.IsNullOrWhiteSpace(acc.Handle) && x.Handle.Equals(acc.Handle, StringComparison.OrdinalIgnoreCase)) ||
                        x.Name.Equals(acc.Name, StringComparison.OrdinalIgnoreCase));

                    string id = i == 0
                        ? (matched?.Id ?? "yt_primary")
                        : (matched?.Id ?? CreateStableChannelId(acc.Name, acc.Handle));

                    if (result.Channels.Any(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    result.Channels.Add(new YouTubeChannelIdentity
                    {
                        Id = id,
                        Name = acc.Name,
                        Handle = acc.Handle,
                        ChannelUrl = string.IsNullOrWhiteSpace(acc.Handle)
                            ? "https://www.youtube.com/"
                            : $"https://www.youtube.com/{acc.Handle}",
                        IsPrimary = i == 0
                    });
                }
            }
            else
            {
                result.Channels.Add(new YouTubeChannelIdentity
                {
                    Id = "yt_primary",
                    Name = string.IsNullOrWhiteSpace(activeName) ? "Kênh YouTube chính" : activeName,
                    Handle = activeHandle,
                    ChannelUrl = string.IsNullOrWhiteSpace(activeHandle)
                        ? "https://www.youtube.com/"
                        : $"https://www.youtube.com/{activeHandle}",
                    IsPrimary = true
                });
            }

            log($"Tìm thấy {result.Channels.Count} kênh YouTube. Đang đồng bộ danh sách đăng ký cho từng kênh...");
            for (int i = 0; i < result.Channels.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var ch = result.Channels[i];
                log($"=== [{i + 1}/{result.Channels.Count}] Đồng bộ kênh đăng ký cho: {ch.DisplayName} ===");

                try
                {
                    await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(1800, ct);
                    await TrySwitchChannelAsync(page, ch, log, ct);
                    var subs = await ScrapeSubscriptionsOnPageAsync(page, log, ct);
                    result.SubscriptionsByChannel[ch.Id] = subs;
                    log($"  ✓ Đã lưu {subs.Count} kênh đăng ký cho '{ch.DisplayName}'.");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    log($"  Cảnh báo khi đồng bộ '{ch.DisplayName}': {ex.Message}");
                    if (!result.SubscriptionsByChannel.ContainsKey(ch.Id))
                        result.SubscriptionsByChannel[ch.Id] = new List<YouTubeSubscriptionItem>();
                }
            }

            // Chuyển về kênh chính sau khi đồng bộ xong nhiều kênh
            if (result.Channels.Count > 1)
            {
                try
                {
                    await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(1500, ct);
                    await TrySwitchChannelAsync(page, result.Channels[0], log, ct);
                }
                catch { }
            }

            return result;
        }

        private static async Task<List<YouTubeSubscriptionItem>> ScrapeSubscriptionsOnPageAsync(
            IPage page,
            Action<string> log,
            CancellationToken ct,
            int maxCount = 500)
        {
            log("Đang truy cập danh sách kênh đã đăng ký (youtube.com/feed/channels)...");
            await page.GotoAsync("https://www.youtube.com/feed/channels", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3000, ct);

            var collected = new Dictionary<string, YouTubeSubscriptionItem>(StringComparer.OrdinalIgnoreCase);

            async Task<int> CollectBatchAsync()
            {
                var rows = await page.EvaluateAsync<string[][]>(@"() => {
                    const out = [];
                    const cards = document.querySelectorAll('ytd-channel-renderer');
                    for (const card of cards) {
                        const link = card.querySelector('a#main-link[href], a.channel-link[href]');
                        const nameEl = card.querySelector('#channel-title #text, yt-formatted-string#text.ytd-channel-name');
                        if (!link) continue;
                        const href = link.href || '';
                        const name = (nameEl ? nameEl.innerText : link.innerText || '').trim().split('\n')[0].trim();
                        if (!href || !name) continue;
                        const cleanUrl = href.split('?')[0].replace(/\/+$/, '');
                        const id = cleanUrl.split('/').pop() || name;
                        out.push([id, name, cleanUrl]);
                    }
                    return out;
                }");

                int added = 0;
                if (rows != null)
                {
                    foreach (var r in rows)
                    {
                        if (r.Length < 3 || collected.Count >= maxCount) continue;
                        if (!collected.ContainsKey(r[2]))
                        {
                            collected[r[2]] = new YouTubeSubscriptionItem
                            {
                                ChannelId = r[0],
                                ChannelName = r[1],
                                ChannelUrl = r[2],
                                SourceLabel = "Đã đăng ký",
                                StatusText = "Sẵn sàng"
                            };
                            added++;
                        }
                    }
                }
                return added;
            }

            await CollectBatchAsync();
            int noGrowth = 0;
            for (int round = 0; round < 35 && collected.Count < maxCount; round++)
            {
                ct.ThrowIfCancellationRequested();
                await page.EvaluateAsync("window.scrollTo(0, document.documentElement.scrollHeight)");
                await page.Mouse.WheelAsync(0, 2200);
                await Task.Delay(1800, ct);

                int added = await CollectBatchAsync();
                if (added > 0)
                {
                    noGrowth = 0;
                    log($"  → Đã tải {collected.Count} kênh đăng ký (+{added})...");
                }
                else
                {
                    noGrowth++;
                    if (noGrowth >= 3) break;
                }
            }

            return collected.Values.ToList();
        }

        // ==========================================
        // 1. AUTO UPLOAD VIDEO / SHORTS LÊN YOUTUBE STUDIO
        // ==========================================

        public async Task UploadVideosAsync(
            YouTubeChannelIdentity channel,
            IReadOnlyList<YouTubeUploadVideoItem> videos,
            YouTubeUploadRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            controller?.ReportProgress(0, videos.Count, "Đang mở YouTube Studio...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            await TrySwitchChannelAsync(page, channel, log, ct);

            for (int i = 0; i < videos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);

                var video = videos[i];
                if (!File.Exists(video.FilePath))
                {
                    video.StatusText = "Không thấy file";
                    log($"[{i + 1}/{videos.Count}] Bỏ qua: file không tồn tại ({video.FilePath})");
                    continue;
                }

                video.StatusText = "Đang tải lên...";
                controller?.ReportProgress(i, videos.Count, $"[{i + 1}/{videos.Count}] Đang upload: {video.FileName}");
                log($"[{i + 1}/{videos.Count}] Bắt đầu upload '{video.FileName}'...");

                try
                {
                    await UploadSingleVideoAsync(page, video, options, log, ct);
                    video.StatusText = options.DryRun ? "Đã điền thử (Dry Run)" : "Đã xuất bản";
                    controller?.ReportProgress(i + 1, videos.Count, $"[{i + 1}/{videos.Count}] Xong: {video.FileName}");
                    log($"[{i + 1}/{videos.Count}] ✓ Hoàn tất: {video.FileName}");
                }
                catch (OperationCanceledException)
                {
                    video.StatusText = "Đã hủy";
                    throw;
                }
                catch (Exception ex)
                {
                    video.StatusText = "Lỗi";
                    log($"[{i + 1}/{videos.Count}] LỖI upload '{video.FileName}': {ex.Message}");
                    controller?.ReportProgress(i + 1, videos.Count, $"[{i + 1}/{videos.Count}] Lỗi: {video.FileName}");
                }

                if (i < videos.Count - 1)
                {
                    int minSec = Math.Max(5, options.MinDelaySeconds);
                    int maxSec = Math.Max(minSec, options.MaxDelaySeconds);
                    int waitSec = Random.Shared.Next(minSec, maxSec + 1);
                    log($"Đang nghỉ {waitSec} giây trước khi upload video tiếp theo...");
                    for (int s = waitSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);
                        controller?.ReportProgress(i + 1, videos.Count, $"Đang nghỉ {s}s trước video {i + 2}/{videos.Count}...");
                        await Task.Delay(1000, ct);
                    }
                }
            }

            if (options.DryRun)
            {
                log("[Dry Run] Giữ cửa sổ YouTube Studio 8 giây để bạn kiểm tra...");
                await Task.Delay(8000, ct);
            }
        }

        private async Task UploadSingleVideoAsync(
            IPage page,
            YouTubeUploadVideoItem video,
            YouTubeUploadRunOptions options,
            Action<string> log,
            CancellationToken ct)
        {
            await page.GotoAsync("https://studio.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(3500, ct);

            // Bấm nút Tạo (Create) -> Tải video lên (Upload videos)
            var uploadTrigger = page.Locator("#upload-icon, #create-icon, ytcp-button[id='create-icon'], button[aria-label*='Tạo'], button[aria-label*='Create']").First;
            await uploadTrigger.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 15000 });
            await uploadTrigger.ClickAsync();
            await Task.Delay(1200, ct);

            var uploadMenuItem = page.Locator("tp-yt-paper-item#text-item-0, tp-yt-paper-item")
                .Filter(new LocatorFilterOptions { HasTextRegex = new Regex("Tải video lên|Upload videos", RegexOptions.IgnoreCase) })
                .First;
            if (await uploadMenuItem.CountAsync() > 0 && await uploadMenuItem.IsVisibleAsync())
            {
                await uploadMenuItem.ClickAsync();
                await Task.Delay(1500, ct);
            }

            // Chọn file video
            var fileInput = page.Locator("ytcp-uploads-file-picker input[type='file'], input[type='file'][name='Filedata'], input[type='file']").First;
            await fileInput.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached, Timeout = 15000 });
            await fileInput.SetInputFilesAsync(video.FilePath);
            log($"  → Đã chọn tệp '{video.FileName}', đang chờ trình soạn thảo chi tiết mở ra...");

            // Chờ ô nhập Tiêu đề xuất hiện
            var titleBox = page.Locator("ytcp-social-suggestions-textbox#title-textarea div#textbox, #title-textarea #textbox").First;
            await titleBox.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 30000 });
            await Task.Delay(1500, ct);

            // Điền tiêu đề
            string rawTitle = !string.IsNullOrWhiteSpace(video.Title)
                ? video.Title.Trim()
                : Path.GetFileNameWithoutExtension(video.FileName);
            if (options.IsShorts && !rawTitle.Contains("#shorts", StringComparison.OrdinalIgnoreCase))
            {
                rawTitle = $"{rawTitle} #shorts";
            }
            if (rawTitle.Length > 100) rawTitle = rawTitle[..100];

            await titleBox.ClickAsync();
            await page.Keyboard.PressAsync("Control+A");
            await page.Keyboard.PressAsync("Backspace");
            await page.Keyboard.TypeAsync(rawTitle, new KeyboardTypeOptions { Delay = 15 });
            log($"  → Đã điền tiêu đề: {rawTitle}");

            // Điền mô tả + hashtag
            string desc = (options.Description ?? string.Empty).Trim();
            string tags = (options.Tags ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(tags))
            {
                string hashtagLine = string.Join(" ", tags
                    .Split(new[] { ',', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(t => t.StartsWith('#') ? t : "#" + Regex.Replace(t, @"\s+", "")));
                desc = string.IsNullOrEmpty(desc) ? hashtagLine : $"{desc}\n\n{hashtagLine}";
            }
            if (options.IsShorts && !desc.Contains("#shorts", StringComparison.OrdinalIgnoreCase))
            {
                desc = string.IsNullOrEmpty(desc) ? "#shorts" : $"{desc}\n#shorts";
            }

            if (!string.IsNullOrEmpty(desc))
            {
                var descBox = page.Locator("ytcp-social-suggestions-textbox#description-textarea div#textbox, #description-textarea #textbox").First;
                if (await descBox.CountAsync() > 0 && await descBox.IsVisibleAsync())
                {
                    await descBox.ClickAsync();
                    await page.Keyboard.PressAsync("Control+A");
                    await page.Keyboard.PressAsync("Backspace");
                    await page.Keyboard.TypeAsync(desc, new KeyboardTypeOptions { Delay = 10 });
                    log($"  → Đã điền mô tả ({desc.Length} ký tự).");
                }
            }

            // Tải ảnh Thumbnail nếu có
            if (!string.IsNullOrWhiteSpace(options.ThumbnailPath) && File.Exists(options.ThumbnailPath))
            {
                try
                {
                    var thumbInput = page.Locator("ytcp-video-thumbnail-with-info input[type='file'], input[type='file'][accept*='image']").First;
                    if (await thumbInput.CountAsync() > 0)
                    {
                        await thumbInput.SetInputFilesAsync(options.ThumbnailPath);
                        await Task.Delay(1500, ct);
                        log($"  → Đã tải ảnh thumbnail: {Path.GetFileName(options.ThumbnailPath)}");
                    }
                }
                catch (Exception ex)
                {
                    log($"  Cảnh báo thumbnail: {ex.Message}");
                }
            }

            // Chọn đối tượng khán giả (Không dành cho trẻ em / Dành cho trẻ em)
            string kidsName = options.MadeForKids ? "VIDEO_MADE_FOR_KIDS_MFK" : "VIDEO_MADE_FOR_KIDS_NOT_MFK";
            var kidsRadio = page.Locator($"tp-yt-paper-radio-button[name='{kidsName}']").First;
            if (await kidsRadio.CountAsync() > 0)
            {
                await kidsRadio.ScrollIntoViewIfNeededAsync();
                await kidsRadio.ClickAsync();
                await Task.Delay(600, ct);
            }

            // Chuyển qua các bước Tiếp (Next) đến bước Chế độ hiển thị (Visibility)
            for (int step = 0; step < 3; step++)
            {
                var nextBtn = page.Locator("#next-button").First;
                if (await nextBtn.CountAsync() > 0 && await nextBtn.IsVisibleAsync())
                {
                    await nextBtn.ClickAsync();
                    await Task.Delay(1200, ct);
                }
            }

            // Chọn chế độ hiển thị: PUBLIC / UNLISTED / PRIVATE
            string visName = (options.Visibility ?? "private").Trim().ToUpperInvariant() switch
            {
                "PUBLIC" => "PUBLIC",
                "UNLISTED" => "UNLISTED",
                _ => "PRIVATE"
            };
            var visRadio = page.Locator($"tp-yt-paper-radio-button[name='{visName}']").First;
            if (await visRadio.CountAsync() > 0 && await visRadio.IsVisibleAsync())
            {
                await visRadio.ClickAsync();
                await Task.Delay(800, ct);
                log($"  → Đã chọn chế độ hiển thị: {visName}");
            }

            if (options.DryRun)
            {
                log("  [Dry Run] Đã tải video & điền xong toàn bộ thông tin, KHÔNG bấm Lưu/Xuất bản.");
                return;
            }

            // Chờ tải lên hoàn tất (tối đa 90 giây) nếu nút Lưu/Xuất bản chưa sẵn sàng
            var doneBtn = page.Locator("#done-button").First;
            await doneBtn.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 15000 });
            for (int wait = 0; wait < 45; wait++)
            {
                ct.ThrowIfCancellationRequested();
                string? disabled = await doneBtn.GetAttributeAsync("aria-disabled");
                if (!string.Equals(disabled, "true", StringComparison.OrdinalIgnoreCase))
                    break;
                await Task.Delay(2000, ct);
            }

            await doneBtn.ClickAsync();
            log("  → Đã bấm Xuất bản/Lưu, chờ YouTube xác nhận...");
            await Task.Delay(5000, ct);

            // Đóng hộp thoại xác nhận đã xuất bản (nếu có)
            var closeBtn = page.Locator("ytcp-video-share-dialog #close-button, ytcp-uploads-still-processing-dialog #close-button").First;
            if (await closeBtn.CountAsync() > 0 && await closeBtn.IsVisibleAsync())
            {
                await closeBtn.ClickAsync();
                await Task.Delay(1000, ct);
            }
        }

        // ==========================================
        // 2. ĐI DẠO YOUTUBE (XEM THẬT + LIKE + SUB + RANDOM COMMENT + LIKE BÌNH LUẬN)
        // ==========================================

        public async Task<(int WatchedCount, int LikeCount, int SubCount, int CommentCount)> StrollYouTubeAsync(
            YouTubeChannelIdentity channel,
            YouTubeStrollRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            controller?.ReportProgress(0, 0, "Đang mở YouTube...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            await TrySwitchChannelAsync(page, channel, log, ct);

            // Gom danh sách URL video cần đi dạo theo chế độ đã chọn
            var videoUrls = new List<(string Url, string SourceDesc)>();
            int maxPerTarget = Math.Max(1, options.MaxVideosPerTarget);

            if (options.SourceMode == "shorts")
            {
                log($"Chế độ đi dạo YouTube Shorts (mục tiêu {maxPerTarget} Shorts)...");
                await page.GotoAsync("https://www.youtube.com/shorts", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                await Task.Delay(3000, ct);
                return await StrollShortsFeedAsync(page, maxPerTarget, options, log, ct, controller);
            }

            if (options.SourceMode == "home")
            {
                log($"Đang lấy tối đa {maxPerTarget} video từ Trang chủ YouTube...");
                var homeUrls = await CollectVideoUrlsFromCurrentPageAsync(page, maxPerTarget);
                foreach (var u in homeUrls) videoUrls.Add((u, "Trang chủ"));
            }
            else if (options.SourceMode == "urls")
            {
                foreach (var raw in options.Targets.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    ct.ThrowIfCancellationRequested();
                    string url = raw.Trim();
                    if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        url = "https://www.youtube.com/" + url.TrimStart('/');

                    if (url.Contains("/watch?", StringComparison.OrdinalIgnoreCase) || url.Contains("/shorts/", StringComparison.OrdinalIgnoreCase))
                    {
                        videoUrls.Add((url, "Link trực tiếp"));
                    }
                    else
                    {
                        string channelVideosUrl = url.TrimEnd('/') + "/videos";
                        log($"Đang lấy tối đa {maxPerTarget} video từ kênh: {channelVideosUrl}");
                        await page.GotoAsync(channelVideosUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                        await Task.Delay(2800, ct);
                        var chVideos = await CollectVideoUrlsFromCurrentPageAsync(page, maxPerTarget);
                        foreach (var u in chVideos) videoUrls.Add((u, url));
                    }
                }
            }
            else
            {
                // Mặc định: theo từ khóa tìm kiếm
                foreach (var kw in options.Targets.Where(x => !string.IsNullOrWhiteSpace(x)))
                {
                    ct.ThrowIfCancellationRequested();
                    string query = kw.Trim();
                    log($"Đang tìm kiếm từ khóa '{query}' trên YouTube...");
                    await page.GotoAsync($"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}",
                        new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(3000, ct);
                    var found = await CollectVideoUrlsFromCurrentPageAsync(page, maxPerTarget);
                    log($"  → Lấy được {found.Count} video cho từ khóa '{query}'.");
                    foreach (var u in found) videoUrls.Add((u, $"Từ khóa: {query}"));
                }
            }

            // Loại trùng URL
            var uniqueVideos = videoUrls
                .GroupBy(x => x.Url, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            if (uniqueVideos.Count == 0)
            {
                log("Không tìm thấy video nào để đi dạo.");
                return (0, 0, 0, 0);
            }

            int watched = 0, likes = 0, subs = 0, comments = 0;
            int cmtMin = Math.Max(1, options.CommentEveryMinVideos);
            int cmtMax = Math.Max(cmtMin, options.CommentEveryMaxVideos);
            int nextCommentAt = Random.Shared.Next(cmtMin, cmtMax + 1);
            int lastCommentIdx = -1;
            var validComments = options.Comments.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList();

            for (int i = 0; i < uniqueVideos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);

                var (url, src) = uniqueVideos[i];
                controller?.ReportProgress(i, uniqueVideos.Count, $"[Video {i + 1}/{uniqueVideos.Count}] Đang mở video ({src})...");
                log($"[{i + 1}/{uniqueVideos.Count}] Đang mở video ({src}): {url}");

                try
                {
                    await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                    await Task.Delay(2500, ct);
                    watched++;

                    // Xem thật video trong khoảng MinWatchSeconds - MaxWatchSeconds
                    int minW = Math.Max(5, options.MinWatchSeconds);
                    int maxW = Math.Max(minW, options.MaxWatchSeconds);
                    int watchSec = Random.Shared.Next(minW, maxW + 1);
                    log($"  → Đang xem video tự nhiên {watchSec} giây...");
                    for (int s = watchSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);
                        controller?.ReportProgress(i, uniqueVideos.Count, $"[Video {i + 1}/{uniqueVideos.Count}] Đang xem video (còn {s}s)...");
                        await Task.Delay(1000, ct);
                    }

                    if (options.DryRun)
                    {
                        log($"  [Dry Run] Đã xem {watchSec}s (KHÔNG Like/Sub/Comment thật).");
                    }
                    else
                    {
                        // 1. Like video
                        if (options.DoLike)
                        {
                            await WaitIfPausedAsync(controller, log, ct);
                            if (await TryLikeYouTubeVideoAsync(page, ct))
                            {
                                likes++;
                                log("  ✓ Đã Like video.");
                                await Task.Delay(Random.Shared.Next(800, 1600), ct);
                            }
                            else
                            {
                                log("  - Bỏ qua Like (đã Like trước đó hoặc không thấy nút).");
                            }
                        }

                        // 2. Đăng ký kênh (Subscribe)
                        if (options.DoSubscribe)
                        {
                            await WaitIfPausedAsync(controller, log, ct);
                            if (await TrySubscribeChannelOnWatchPageAsync(page, ct))
                            {
                                subs++;
                                log("  ✓ Đã Đăng ký kênh (Subscribe).");
                                await Task.Delay(Random.Shared.Next(800, 1600), ct);
                            }
                        }

                        // 3. Like các bình luận đang hiển thị (không mở toàn bộ)
                        if (options.LikeVisibleComments && options.DoLike)
                        {
                            await WaitIfPausedAsync(controller, log, ct);
                            int cmtLikes = await TryLikeVisibleYouTubeCommentsAsync(page, 4, ct, controller, log);
                            if (cmtLikes > 0)
                            {
                                likes += cmtLikes;
                                log($"  ✓ Đã Like {cmtLikes} bình luận đang hiển thị.");
                            }
                        }

                        // 4. Random Comment
                        if (options.DoComment && validComments.Count > 0)
                        {
                            if (watched >= nextCommentAt)
                            {
                                await WaitIfPausedAsync(controller, log, ct);
                                int idx = validComments.Count <= 1 ? 0 : Random.Shared.Next(validComments.Count);
                                if (idx == lastCommentIdx && validComments.Count > 1) idx = (idx + 1) % validComments.Count;
                                lastCommentIdx = idx;
                                string cmtText = validComments[idx];

                                if (await TryCommentYouTubeVideoAsync(page, cmtText, ct))
                                {
                                    comments++;
                                    nextCommentAt = watched + Random.Shared.Next(cmtMin, cmtMax + 1);
                                    log($"  ✓ Đã Comment: \"{cmtText}\" (lần tới dự kiến ở video #{nextCommentAt}).");
                                }
                                else
                                {
                                    nextCommentAt = watched + 1;
                                    log("  - Không gửi được Comment (video có thể tắt bình luận, thử ở video kế tiếp).");
                                }
                            }
                            else
                            {
                                log($"  - Bỏ qua Comment (random {cmtMin}–{cmtMax} video/lần, dự kiến video #{nextCommentAt}).");
                            }
                        }
                    }

                    controller?.ReportProgress(i + 1, uniqueVideos.Count, $"[Video {i + 1}/{uniqueVideos.Count}] Xong | Like:{likes} Sub:{subs} Cmt:{comments}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    log($"  LỖI tại video #{i + 1}: {ex.Message}");
                }

                if (i < uniqueVideos.Count - 1)
                {
                    int minD = Math.Max(2, options.MinVideoDelaySeconds);
                    int maxD = Math.Max(minD, options.MaxVideoDelaySeconds);
                    int waitSec = Random.Shared.Next(minD, maxD + 1);
                    for (int s = waitSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);
                        controller?.ReportProgress(i + 1, uniqueVideos.Count, $"Đang nghỉ {s}s trước video {i + 2}/{uniqueVideos.Count}...");
                        await Task.Delay(1000, ct);
                    }
                }
            }

            return (watched, likes, subs, comments);
        }

        private async Task<(int WatchedCount, int LikeCount, int SubCount, int CommentCount)> StrollShortsFeedAsync(
            IPage page,
            int maxShorts,
            YouTubeStrollRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller)
        {
            int watched = 0, likes = 0, subs = 0, comments = 0;
            for (int i = 0; i < maxShorts; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);
                watched++;

                int minW = Math.Max(5, options.MinWatchSeconds);
                int maxW = Math.Max(minW, options.MaxWatchSeconds);
                int watchSec = Random.Shared.Next(minW, maxW + 1);
                log($"[Shorts {i + 1}/{maxShorts}] Đang xem {watchSec}s ({page.Url})...");

                for (int s = watchSec; s > 0; s--)
                {
                    ct.ThrowIfCancellationRequested();
                    await WaitIfPausedAsync(controller, log, ct);
                    controller?.ReportProgress(i, maxShorts, $"[Shorts {i + 1}/{maxShorts}] Đang xem (còn {s}s)...");
                    await Task.Delay(1000, ct);
                }

                if (!options.DryRun)
                {
                    if (options.DoLike && await TryLikeYouTubeVideoAsync(page, ct))
                    {
                        likes++;
                        log($"  ✓ Đã Like Shorts #{i + 1}.");
                        await Task.Delay(800, ct);
                    }
                    if (options.DoSubscribe && await TrySubscribeChannelOnWatchPageAsync(page, ct))
                    {
                        subs++;
                        log($"  ✓ Đã Đăng ký kênh từ Shorts #{i + 1}.");
                        await Task.Delay(800, ct);
                    }
                }
                else
                {
                    log($"  [Dry Run] Đã lướt Shorts #{i + 1}.");
                }

                controller?.ReportProgress(i + 1, maxShorts, $"[Shorts {i + 1}/{maxShorts}] Xong | Like:{likes} Sub:{subs}");

                if (i < maxShorts - 1)
                {
                    await page.Keyboard.PressAsync("ArrowDown");
                    await Task.Delay(Random.Shared.Next(1500, 2600), ct);
                }
            }
            return (watched, likes, subs, comments);
        }

        private static async Task<List<string>> CollectVideoUrlsFromCurrentPageAsync(IPage page, int maxCount)
        {
            var urls = await page.EvaluateAsync<string[]>(@"(maxCount) => {
                const seen = new Set();
                const out = [];
                const anchors = document.querySelectorAll('a#video-title[href], a#thumbnail[href], a[href*=""/watch?v=""], a[href*=""/shorts/""]');
                for (const a of anchors) {
                    const rect = a.getBoundingClientRect();
                    if (rect.width <= 0 || rect.height <= 0) continue;
                    const href = a.href || '';
                    if (!href.includes('/watch?v=') && !href.includes('/shorts/')) continue;
                    let clean = href;
                    if (href.includes('/watch?v=')) {
                        const m = href.match(/https:\/\/www\.youtube\.com\/watch\?v=([A-Za-z0-9_-]+)/);
                        if (!m) continue;
                        clean = 'https://www.youtube.com/watch?v=' + m[1];
                    } else if (href.includes('/shorts/')) {
                        const m = href.match(/https:\/\/www\.youtube\.com\/shorts\/([A-Za-z0-9_-]+)/);
                        if (!m) continue;
                        clean = 'https://www.youtube.com/shorts/' + m[1];
                    }
                    if (!seen.has(clean)) {
                        seen.add(clean);
                        out.push(clean);
                        if (out.length >= maxCount) break;
                    }
                }
                return out;
            }", maxCount);

            return urls?.ToList() ?? new List<string>();
        }

        private static async Task<bool> TryLikeYouTubeVideoAsync(IPage page, CancellationToken ct)
        {
            string marker = $"ytlike_{Guid.NewGuid():N}";
            bool marked = await page.EvaluateAsync<bool>(@"(marker) => {
                const candidates = Array.from(document.querySelectorAll(
                    'ytd-watch-metadata like-button-view-model button, ' +
                    'ytd-segmented-like-dislike-button-renderer like-button-view-model button, ' +
                    '#like-button button, ' +
                    'ytd-reel-video-renderer[is-active] #like-button button'
                ));
                for (const btn of candidates) {
                    const rect = btn.getBoundingClientRect();
                    const style = window.getComputedStyle(btn);
                    if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;
                    if (btn.getAttribute('aria-pressed') === 'true') return false; // Đã Like rồi
                    btn.setAttribute('data-ytap-act', marker);
                    return true;
                }
                return false;
            }", marker);

            if (!marked) return false;
            var btn = page.Locator($"[data-ytap-act='{marker}']").First;
            try
            {
                await btn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                return true;
            }
            catch { return false; }
            finally
            {
                try { await btn.EvaluateAsync("el => el.removeAttribute('data-ytap-act')", null, new LocatorEvaluateOptions { Timeout = 300 }); } catch { }
            }
        }

        private static async Task<bool> TrySubscribeChannelOnWatchPageAsync(IPage page, CancellationToken ct)
        {
            string marker = $"ytsub_{Guid.NewGuid():N}";
            bool marked = await page.EvaluateAsync<bool>(@"(marker) => {
                const candidates = Array.from(document.querySelectorAll(
                    'ytd-watch-metadata ytd-subscribe-button-renderer button, ' +
                    'ytd-watch-metadata yt-subscribe-button-view-model button, ' +
                    'ytd-reel-video-renderer[is-active] ytd-subscribe-button-renderer button, ' +
                    'ytd-reel-video-renderer[is-active] yt-subscribe-button-view-model button'
                ));
                for (const btn of candidates) {
                    const rect = btn.getBoundingClientRect();
                    const style = window.getComputedStyle(btn);
                    if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;
                    const txt = (btn.innerText || '').trim().replace(/\s+/g, ' ');
                    const aria = (btn.getAttribute('aria-label') || '').trim();
                    if (/^(Đã đăng ký|Subscribed|Hủy đăng ký|Unsubscribe)/i.test(txt) ||
                        /^(Đã đăng ký|Subscribed|Hủy đăng ký|Unsubscribe)/i.test(aria)) return false;
                    if (/^(Đăng ký|Subscribe)$/i.test(txt) || /^(Đăng ký|Subscribe)/i.test(aria)) {
                        btn.setAttribute('data-ytap-act', marker);
                        return true;
                    }
                }
                return false;
            }", marker);

            if (!marked) return false;
            var btn = page.Locator($"[data-ytap-act='{marker}']").First;
            try
            {
                await btn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                return true;
            }
            catch { return false; }
            finally
            {
                try { await btn.EvaluateAsync("el => el.removeAttribute('data-ytap-act')", null, new LocatorEvaluateOptions { Timeout = 300 }); } catch { }
            }
        }

        private static async Task<int> TryLikeVisibleYouTubeCommentsAsync(
            IPage page,
            int maxComments,
            CancellationToken ct,
            TaskExecutionController? controller,
            Action<string> log)
        {
            // Cuộn nhẹ xuống khu vực bình luận để YouTube nạp các bình luận đầu tiên đang hiển thị
            await page.Mouse.WheelAsync(0, 550);
            await Task.Delay(1800, ct);

            string batch = $"ytcmt_{Guid.NewGuid():N}";
            string[] tags = await page.EvaluateAsync<string[]>(@"(args) => {
                const { batch, maxCount } = args;
                const threads = Array.from(document.querySelectorAll('ytd-comment-thread-renderer'));
                const out = [];
                for (const th of threads) {
                    if (out.length >= maxCount) break;
                    const likeBtn = th.querySelector('#comment #like-button button, ytd-comment-view-model #like-button button');
                    if (!likeBtn) continue;
                    const rect = likeBtn.getBoundingClientRect();
                    const style = window.getComputedStyle(likeBtn);
                    if (rect.width <= 0 || rect.height <= 0 || style.display === 'none' || style.visibility === 'hidden') continue;
                    if (likeBtn.getAttribute('aria-pressed') === 'true') continue;
                    const tag = `${batch}_${out.length}`;
                    likeBtn.setAttribute('data-ytap-cmt', tag);
                    out.push(tag);
                }
                return out;
            }", new { batch, maxCount = maxComments }) ?? Array.Empty<string>();

            int count = 0;
            foreach (var tag in tags)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);
                var btn = page.Locator($"[data-ytap-cmt='{tag}']").First;
                try
                {
                    if (await btn.CountAsync() == 0) continue;
                    await btn.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                    await Task.Delay(250, ct);
                    await btn.ClickAsync(new LocatorClickOptions { Timeout = 4000 });
                    count++;
                    await Task.Delay(Random.Shared.Next(500, 1000), ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally
                {
                    try { await btn.EvaluateAsync("el => el.removeAttribute('data-ytap-cmt')", null, new LocatorEvaluateOptions { Timeout = 250 }); } catch { }
                }
            }

            return count;
        }

        private static async Task<bool> TryCommentYouTubeVideoAsync(IPage page, string commentText, CancellationToken ct)
        {
            try
            {
                var placeholder = page.Locator("#placeholder-area").First;
                if (await placeholder.CountAsync() == 0)
                {
                    await page.Mouse.WheelAsync(0, 600);
                    await Task.Delay(1800, ct);
                }

                if (await placeholder.CountAsync() == 0 || !await placeholder.IsVisibleAsync())
                    return false;

                await placeholder.EvaluateAsync("el => el.scrollIntoView({ behavior: 'instant', block: 'center' })");
                await Task.Delay(400, ct);
                await placeholder.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                await Task.Delay(700, ct);

                var editable = page.Locator("#contenteditable-root[contenteditable='true']").First;
                await editable.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 5000 });
                await editable.ClickAsync();
                await page.Keyboard.TypeAsync(commentText, new KeyboardTypeOptions { Delay = 25 });
                await Task.Delay(600, ct);

                var submitBtn = page.Locator("#submit-button button, #submit-button").First;
                if (await submitBtn.CountAsync() > 0 && await submitBtn.IsVisibleAsync())
                {
                    await submitBtn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                    await Task.Delay(1800, ct);
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        // ==========================================
        // 3. GHÉ THĂM & LIKE KÊNH THEO DÕI / TƯƠNG TÁC GẦN ĐÂY
        // ==========================================

        public async Task<List<YouTubeSubscriptionItem>> ScanYouTubeContactsAsync(
            YouTubeChannelIdentity channel,
            YouTubeVisitScanOptions options,
            Action<string> log,
            CancellationToken ct)
        {
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            await TrySwitchChannelAsync(page, channel, log, ct);

            int maxPerSource = Math.Clamp(options.MaxChannelsPerSource, 1, 100);
            var merged = new Dictionary<string, (YouTubeSubscriptionItem Item, List<string> Sources)>(StringComparer.OrdinalIgnoreCase);

            void Merge(IEnumerable<YouTubeSubscriptionItem> list, string source)
            {
                int added = 0;
                foreach (var it in list)
                {
                    if (added >= maxPerSource) break;
                    if (string.IsNullOrWhiteSpace(it.ChannelUrl)) continue;
                    if (merged.TryGetValue(it.ChannelUrl, out var existing))
                    {
                        if (!existing.Sources.Contains(source, StringComparer.OrdinalIgnoreCase))
                        {
                            existing.Sources.Add(source);
                            existing.Item.SourceLabel = string.Join(", ", existing.Sources);
                        }
                    }
                    else
                    {
                        it.SourceLabel = source;
                        it.IsSelected = true;
                        it.StatusText = "Sẵn sàng";
                        merged[it.ChannelUrl] = (it, new List<string> { source });
                        added++;
                    }
                }
            }

            if (options.IncludeNotifications)
            {
                log("Đang quét kênh từ Thông báo tương tác gần đây trên YouTube...");
                var notifItems = await ScrapeChannelsFromNotificationsAsync(page, maxPerSource, ct);
                Merge(notifItems, "Thông báo");
                log($"  → Quét được {notifItems.Count} mục từ Thông báo.");
            }

            if (options.IncludeSubscriptions)
            {
                var subItems = await ScrapeSubscriptionsOnPageAsync(page, log, ct, maxPerSource);
                Merge(subItems, "Đã đăng ký");
                log($"  → Quét được {subItems.Count} kênh từ Đã đăng ký.");
            }

            var result = merged.Values
                .OrderByDescending(x => x.Sources.Contains("Thông báo"))
                .ThenByDescending(x => x.Sources.Count)
                .Select(x => x.Item)
                .ToList();

            log($"=== Hoàn tất quét YouTube: {result.Count} kênh sẵn sàng ghé thăm & Like ===");
            return result;
        }

        private static async Task<List<YouTubeSubscriptionItem>> ScrapeChannelsFromNotificationsAsync(
            IPage page,
            int maxCount,
            CancellationToken ct)
        {
            var outList = new List<YouTubeSubscriptionItem>();
            try
            {
                var bell = page.Locator("ytd-notification-topbar-button-renderer button").First;
                if (await bell.CountAsync() == 0 || !await bell.IsVisibleAsync())
                    return outList;

                await bell.ClickAsync();
                await Task.Delay(2200, ct);

                var rows = await page.EvaluateAsync<string[][]>(@"(maxCount) => {
                    const out = [];
                    const seen = new Set();
                    const items = document.querySelectorAll('ytd-notification-renderer');
                    for (const it of items) {
                        const a = it.querySelector('a[href]');
                        const msg = it.querySelector('.message, yt-formatted-string.message');
                        if (!a) continue;
                        const href = (a.href || '').split('&')[0];
                        const text = (msg ? msg.innerText : a.innerText || '').trim().split('\n')[0].trim();
                        if (!href || !text || seen.has(href)) continue;
                        seen.add(href);
                        out.push([href, text.length > 60 ? text.slice(0, 60) + '...' : text]);
                        if (out.length >= maxCount) break;
                    }
                    return out;
                }", maxCount);

                await page.Keyboard.PressAsync("Escape");
                await Task.Delay(400, ct);

                if (rows != null)
                {
                    foreach (var r in rows)
                    {
                        if (r.Length < 2) continue;
                        outList.Add(new YouTubeSubscriptionItem
                        {
                            ChannelId = CreateStableChannelId(r[1], r[0]),
                            ChannelName = r[1],
                            ChannelUrl = r[0],
                            SourceLabel = "Thông báo",
                            IsSelected = true
                        });
                    }
                }
            }
            catch
            {
                try { await page.Keyboard.PressAsync("Escape"); } catch { }
            }
            return outList;
        }

        public async Task<(int VisitedCount, int TotalLikes)> VisitChannelsAndLikeAsync(
            YouTubeChannelIdentity channel,
            IReadOnlyList<YouTubeSubscriptionItem> targets,
            YouTubeVisitRunOptions options,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            controller?.ReportProgress(0, targets.Count, "Đang mở YouTube...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            await TrySwitchChannelAsync(page, channel, log, ct);

            int visited = 0, totalLikes = 0;
            int likesGoal = Math.Max(1, options.LikesPerChannel);

            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);

                var target = targets[i];
                target.StatusText = "Đang ghé kênh...";
                controller?.ReportProgress(i, targets.Count, $"[{i + 1}/{targets.Count}] Đang ghé: {target.ChannelName}");
                log($"[{i + 1}/{targets.Count}] Đang ghé '{target.ChannelName}' ({target.ChannelUrl})");

                try
                {
                    var videosToWatch = new List<string>();
                    if (target.ChannelUrl.Contains("/watch?", StringComparison.OrdinalIgnoreCase) ||
                        target.ChannelUrl.Contains("/shorts/", StringComparison.OrdinalIgnoreCase))
                    {
                        videosToWatch.Add(target.ChannelUrl);
                    }
                    else
                    {
                        string videosTabUrl = target.ChannelUrl.TrimEnd('/') + "/videos";
                        await page.GotoAsync(videosTabUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                        await Task.Delay(2800, ct);
                        videosToWatch = await CollectVideoUrlsFromCurrentPageAsync(page, likesGoal + 2);
                    }

                    int likedForThis = 0;
                    foreach (var vUrl in videosToWatch)
                    {
                        if (likedForThis >= likesGoal) break;
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);

                        await page.GotoAsync(vUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
                        await Task.Delay(2200, ct);

                        int minW = Math.Max(5, options.MinWatchSeconds);
                        int maxW = Math.Max(minW, options.MaxWatchSeconds);
                        int watchSec = Random.Shared.Next(minW, maxW + 1);
                        for (int s = watchSec; s > 0; s--)
                        {
                            ct.ThrowIfCancellationRequested();
                            await WaitIfPausedAsync(controller, log, ct);
                            controller?.ReportProgress(i, targets.Count, $"[{i + 1}/{targets.Count}] {target.ChannelName} — Xem video ({s}s)...");
                            await Task.Delay(1000, ct);
                        }

                        if (options.DryRun)
                        {
                            likedForThis++;
                            log($"  [Dry Run] Tìm thấy video mới ({likedForThis}/{likesGoal}): {vUrl}");
                        }
                        else if (await TryLikeYouTubeVideoAsync(page, ct))
                        {
                            likedForThis++;
                            totalLikes++;
                            target.StatusText = $"Đang Like ({likedForThis}/{likesGoal})";
                            log($"  ✓ Đã Like video ({likedForThis}/{likesGoal}): {vUrl}");
                            await Task.Delay(Random.Shared.Next(1000, 2000), ct);
                        }
                        else
                        {
                            log($"  - Bỏ qua (đã Like trước đó): {vUrl}");
                        }
                    }

                    visited++;
                    string prefix = options.DryRun ? "[Dry Run] " : string.Empty;
                    target.StatusText = likedForThis > 0
                        ? $"{prefix}Xong (Like: {likedForThis}/{likesGoal})"
                        : $"{prefix}Xong (không có video mới)";
                    controller?.ReportProgress(i + 1, targets.Count, $"[{i + 1}/{targets.Count}] Xong: {target.ChannelName} (Like: {likedForThis})");
                }
                catch (OperationCanceledException)
                {
                    target.StatusText = "Đã hủy";
                    throw;
                }
                catch (Exception ex)
                {
                    target.StatusText = "Lỗi";
                    log($"[{i + 1}/{targets.Count}] LỖI khi ghé '{target.ChannelName}': {ex.Message}");
                }

                if (i < targets.Count - 1)
                {
                    int minD = Math.Max(2, options.MinChannelDelaySeconds);
                    int maxD = Math.Max(minD, options.MaxChannelDelaySeconds);
                    int waitSec = Random.Shared.Next(minD, maxD + 1);
                    for (int s = waitSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);
                        controller?.ReportProgress(i + 1, targets.Count, $"Đang nghỉ {s}s trước kênh {i + 2}/{targets.Count}...");
                        await Task.Delay(1000, ct);
                    }
                }
            }

            return (visited, totalLikes);
        }

        // ==========================================
        // 4. HỦY ĐĂNG KÝ (UNSUBSCRIBE) HÀNG LOẠT
        // ==========================================

        public async Task UnsubscribeChannelsAsync(
            YouTubeChannelIdentity channel,
            IReadOnlyList<YouTubeSubscriptionItem> targets,
            YouTubeUnsubscribeRunOptions options,
            Action<YouTubeSubscriptionItem, bool> onChannelCompleted,
            Action<string> log,
            CancellationToken ct,
            TaskExecutionController? controller = null)
        {
            controller?.ReportProgress(0, targets.Count, "Đang mở YouTube...", isIndeterminate: true);
            using var playwright = await Playwright.CreateAsync();
            await using var context = await LaunchYouTubeBrowserAsync(playwright, options.BrowserChannel, headless: false, log);
            var page = context.Pages.Count > 0 ? context.Pages[0] : await context.NewPageAsync();

            await page.GotoAsync("https://www.youtube.com/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            if (!await IsLoggedInYouTubeAsync(page))
                throw new InvalidOperationException("Chưa đăng nhập YouTube. Hãy bấm 'Đăng nhập' trước.");

            await TrySwitchChannelAsync(page, channel, log, ct);

            var excludes = options.ExcludeNames
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .ToList();

            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, log, ct);

                var item = targets[i];
                if (excludes.Any(ex => item.ChannelName.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                {
                    item.StatusText = "Bỏ qua (ngoại lệ)";
                    log($"[{i + 1}/{targets.Count}] → Bỏ qua (ngoại lệ): {item.ChannelName}");
                    onChannelCompleted(item, false);
                    controller?.ReportProgress(i + 1, targets.Count, $"[{i + 1}/{targets.Count}] Bỏ qua ngoại lệ: {item.ChannelName}");
                    continue;
                }

                item.StatusText = "Đang xử lý...";
                controller?.ReportProgress(i, targets.Count, $"[{i + 1}/{targets.Count}] Đang hủy đăng ký: {item.ChannelName}");
                log($"[{i + 1}/{targets.Count}] Đang mở kênh để hủy đăng ký: {item.ChannelName}");

                try
                {
                    bool unsubOk = await UnsubscribeSingleChannelAsync(page, item, options.DryRun, log, ct);
                    onChannelCompleted(item, unsubOk);
                    controller?.ReportProgress(i + 1, targets.Count, $"[{i + 1}/{targets.Count}] {(unsubOk ? "Đã hủy" : "Xong")}: {item.ChannelName}");
                }
                catch (OperationCanceledException)
                {
                    item.StatusText = "Đã hủy";
                    throw;
                }
                catch (Exception ex)
                {
                    item.StatusText = "Lỗi";
                    log($"[{i + 1}/{targets.Count}] LỖI hủy đăng ký '{item.ChannelName}': {ex.Message}");
                    onChannelCompleted(item, false);
                }

                if (i < targets.Count - 1)
                {
                    int minD = Math.Max(1, options.MinDelaySeconds);
                    int maxD = Math.Max(minD, options.MaxDelaySeconds);
                    int waitSec = Random.Shared.Next(minD, maxD + 1);
                    for (int s = waitSec; s > 0; s--)
                    {
                        ct.ThrowIfCancellationRequested();
                        await WaitIfPausedAsync(controller, log, ct);
                        controller?.ReportProgress(i + 1, targets.Count, $"Đang nghỉ {s}s trước kênh {i + 2}/{targets.Count}...");
                        await Task.Delay(1000, ct);
                    }
                }
            }
        }

        private static async Task<bool> UnsubscribeSingleChannelAsync(
            IPage page,
            YouTubeSubscriptionItem item,
            bool dryRun,
            Action<string> log,
            CancellationToken ct)
        {
            await page.GotoAsync(item.ChannelUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });
            await Task.Delay(2500, ct);

            // Tìm nút 'Đã đăng ký' / 'Subscribed' ở header kênh
            string marker = $"ytunsub_{Guid.NewGuid():N}";
            bool foundSubscribed = await page.EvaluateAsync<bool>(@"(marker) => {
                const btns = Array.from(document.querySelectorAll('yt-subscribe-button-view-model button, ytd-subscribe-button-renderer button, button'));
                for (const b of btns) {
                    const rect = b.getBoundingClientRect();
                    const style = window.getComputedStyle(b);
                    if (rect.width <= 0 || rect.height <= 0 || rect.y > 650 || style.display === 'none' || style.visibility === 'hidden') continue;
                    const txt = (b.innerText || '').trim().replace(/\s+/g, ' ');
                    const aria = (b.getAttribute('aria-label') || '').trim();
                    if (/^(Đã đăng ký|Subscribed)(\s|$)/i.test(txt) || /Đã đăng ký|Subscribed|Hủy đăng ký|Unsubscribe/i.test(aria)) {
                        b.setAttribute('data-ytap-unsub', marker);
                        return true;
                    }
                }
                return false;
            }", marker);

            if (!foundSubscribed)
            {
                item.StatusText = "Không còn đăng ký";
                log($"  - Không thấy nút 'Đã đăng ký' trên kênh '{item.ChannelName}' (có thể đã hủy trước đó).");
                return false;
            }

            if (dryRun)
            {
                item.StatusText = "[Dry Run] Tìm thấy nút Đã đăng ký";
                log($"  [Dry Run] Xác nhận thấy nút 'Đã đăng ký' của '{item.ChannelName}' (KHÔNG hủy thật).");
                return false;
            }

            var subBtn = page.Locator($"[data-ytap-unsub='{marker}']").First;
            await subBtn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
            await Task.Delay(1200, ct);

            // Nếu hiện menu dropdown -> bấm mục 'Hủy đăng ký' / 'Unsubscribe'
            var unsubMenuItem = page.Locator("ytd-menu-service-item-renderer, yt-list-item-view-model, tp-yt-paper-item")
                .Filter(new LocatorFilterOptions { HasTextRegex = new Regex("^(Hủy đăng ký|Unsubscribe)$", RegexOptions.IgnoreCase) })
                .First;
            if (await unsubMenuItem.CountAsync() > 0 && await unsubMenuItem.IsVisibleAsync())
            {
                await unsubMenuItem.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                await Task.Delay(1200, ct);
            }

            // Bấm nút xác nhận trên hộp thoại 'Hủy đăng ký ...?'
            var confirmBtn = page.Locator("yt-confirm-dialog-renderer #confirm-button button, yt-confirm-dialog-renderer #confirm-button, tp-yt-paper-dialog button")
                .Filter(new LocatorFilterOptions { HasTextRegex = new Regex("^(Hủy đăng ký|Unsubscribe|Xác nhận|Confirm)$", RegexOptions.IgnoreCase) })
                .First;
            if (await confirmBtn.CountAsync() > 0 && await confirmBtn.IsVisibleAsync())
            {
                await confirmBtn.ClickAsync(new LocatorClickOptions { Timeout = 5000 });
                await Task.Delay(1500, ct);
            }

            item.StatusText = "Đã hủy đăng ký";
            log($"  ✓ Đã hủy đăng ký kênh: {item.ChannelName}");
            return true;
        }
    }
}
