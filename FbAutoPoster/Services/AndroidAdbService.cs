using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using FbAutoPoster.Models;

namespace FbAutoPoster.Services
{
    public sealed class AndroidUiNode
    {
        public string Text { get; init; } = string.Empty;
        public string ResourceId { get; init; } = string.Empty;
        public string ContentDesc { get; init; } = string.Empty;
        public string ClassName { get; init; } = string.Empty;
        public string PackageName { get; init; } = string.Empty;
        public bool Clickable { get; init; }
        public bool Enabled { get; init; }
        public bool Selected { get; init; }
        public int Left { get; init; }
        public int Top { get; init; }
        public int Right { get; init; }
        public int Bottom { get; init; }

        public int Width => Math.Max(0, Right - Left);
        public int Height => Math.Max(0, Bottom - Top);
        public int CenterX => (Left + Right) / 2;
        public int CenterY => (Top + Bottom) / 2;
        public bool HasValidBounds => Width > 0 && Height > 0;

        public bool IdEndsWith(string suffix)
            => !string.IsNullOrEmpty(ResourceId) && ResourceId.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

        public bool ContainsBounds(AndroidUiNode other)
            => Left <= other.Left && Top <= other.Top && Right >= other.Right && Bottom >= other.Bottom;
    }

    public sealed class UiDumpResult
    {
        public bool Success { get; init; }
        public bool IsIdleTimeout { get; init; }
        public string ErrorMessage { get; init; } = string.Empty;
        public List<AndroidUiNode> Nodes { get; init; } = new();
    }

    public sealed class TopActivitySnapshot
    {
        public string TopActivity { get; init; } = string.Empty;
        public bool IsShopeeForeground { get; init; }
        public bool IsInLivePlayer { get; init; }
        public bool IsInDramaPlayer { get; init; }
        public bool HasVisibleRewardContainer { get; init; }
        public bool HasVisibleStreamerCoinBox { get; init; }
    }

    public sealed class AndroidScreenBrightnessState
    {
        public bool IsValid { get; init; }
        public int Mode { get; init; }
        public int Brightness { get; init; }
    }

    /// <summary>
    /// Lớp giao tiếp ADB bất đồng bộ với thiết bị Android thật (qua Wi-Fi IP:Port hoặc USB).
    /// </summary>
    public sealed class AndroidAdbService
    {
        private static readonly Regex BoundsRegex = new(@"\[(\d+),(\d+)\]\[(\d+),(\d+)\]", RegexOptions.Compiled);
        private static readonly Regex SizeRegex = new(@"(\d+)x(\d+)", RegexOptions.Compiled);
        private static readonly Regex ViewVisBoundsRegex = new(@"\{[0-9a-fA-F]+\s+([VGI])[A-Z\.]{8}\s+[^\s]+\s+(-?\d+),(-?\d+)-(-?\d+),(-?\d+)\s", RegexOptions.Compiled);

        private string _adbPath = string.Empty;
        private readonly Random _rng = new();

        public string ResolveAdbPath(string? preferredPath = null)
        {
            if (!string.IsNullOrWhiteSpace(preferredPath) && File.Exists(preferredPath))
            {
                _adbPath = preferredPath;
                return _adbPath;
            }

            if (!string.IsNullOrWhiteSpace(_adbPath) && File.Exists(_adbPath))
                return _adbPath;

            var candidates = new List<string>();

            string? androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
            if (!string.IsNullOrWhiteSpace(androidHome))
                candidates.Add(Path.Combine(androidHome, "platform-tools", "adb.exe"));

            string? androidSdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
            if (!string.IsNullOrWhiteSpace(androidSdkRoot))
                candidates.Add(Path.Combine(androidSdkRoot, "platform-tools", "adb.exe"));

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localApp))
                candidates.Add(Path.Combine(localApp, "Android", "Sdk", "platform-tools", "adb.exe"));

            candidates.Add(@"D:\android\sdk\platform-tools\adb.exe");
            candidates.Add(@"C:\Android\Sdk\platform-tools\adb.exe");
            candidates.Add(@"C:\platform-tools\adb.exe");

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrWhiteSpace(pathEnv))
            {
                foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        candidates.Add(Path.Combine(dir.Trim(), "adb.exe"));
                    }
                    catch { }
                }
            }

            foreach (string path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (File.Exists(path))
                {
                    _adbPath = path;
                    return _adbPath;
                }
            }

            // Thử gọi trực tiếp theo PATH hệ thống
            return "adb";
        }

        public static string NormalizeDeviceAddress(string rawAddress)
        {
            string addr = (rawAddress ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(addr))
                return "192.168.3.79:5555";

            // Nếu là IPv4 thuần (vd 192.168.3.79) chưa có :port thì tự thêm :5555
            if (!addr.Contains(':') && Regex.IsMatch(addr, @"^\d{1,3}(\.\d{1,3}){3}$"))
                return addr + ":5555";

            return addr;
        }

        public async Task<(bool Ok, string Message, string Serial)> ConnectAsync(
            string rawAddress,
            string? adbPath,
            CancellationToken ct)
        {
            string serial = NormalizeDeviceAddress(rawAddress);
            var devices = await ListDevicesAsync(adbPath, ct);
            var existing = devices.FirstOrDefault(d =>
                string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase) && d.IsOnline);
            if (existing != null)
            {
                return (true, $"Thiết bị {serial} đã kết nối sẵn.", serial);
            }

            // Chỉ gọi adb connect nếu có dạng IP:port
            if (serial.Contains(':'))
            {
                var (code, stdout, stderr) = await RunAdbTextAsync(adbPath, $"connect {serial}", 12000, ct);
                string combined = (stdout + " " + stderr).Trim();
                if (code != 0 && !combined.Contains("connected", StringComparison.OrdinalIgnoreCase))
                {
                    return (false, string.IsNullOrWhiteSpace(combined) ? "Không thể kết nối ADB." : combined, serial);
                }

                await Task.Delay(500, ct);
                devices = await ListDevicesAsync(adbPath, ct);
                existing = devices.FirstOrDefault(d =>
                    string.Equals(d.Serial, serial, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                    return (false, $"Kết nối thất bại tới {serial}: {combined}", serial);

                if (string.Equals(existing.State, "unauthorized", StringComparison.OrdinalIgnoreCase))
                    return (false, $"Thiết bị {serial} đang ở trạng thái Unauthorized. Hãy bấm 'Cho phép gỡ lỗi USB/Wi-Fi' trên điện thoại.", serial);

                if (!existing.IsOnline)
                    return (false, $"Thiết bị {serial} đang ở trạng thái '{existing.State}'.", serial);

                return (true, string.IsNullOrWhiteSpace(combined) ? $"Đã kết nối {serial}." : combined, serial);
            }

            return (false, $"Không tìm thấy thiết bị '{serial}' trong danh sách ADB.", serial);
        }

        public async Task<List<AndroidDeviceInfo>> ListDevicesAsync(string? adbPath, CancellationToken ct)
        {
            var result = new List<AndroidDeviceInfo>();
            var (code, stdout, _) = await RunAdbTextAsync(adbPath, "devices -l", 8000, ct);
            if (code != 0) return result;

            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase))
                    continue;

                var parts = Regex.Split(line, @"\s+");
                if (parts.Length < 2) continue;

                string serial = parts[0];
                string state = parts[1];
                string model = string.Empty;

                var modelPart = parts.FirstOrDefault(p => p.StartsWith("model:", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(modelPart))
                    model = modelPart["model:".Length..].Replace('_', ' ');

                result.Add(new AndroidDeviceInfo
                {
                    Serial = serial,
                    State = state,
                    Model = model
                });
            }

            return result;
        }

        public async Task<AndroidDeviceInfo> GetDeviceDetailsAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var info = new AndroidDeviceInfo { Serial = serial, State = "device" };
            var (code, stdout, _) = await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell \"getprop ro.product.model; echo '---'; getprop ro.build.version.release; echo '---'; wm size; echo '---'; pm list packages com.shopee.vn\"",
                10000,
                ct);

            if (code != 0)
            {
                info.State = "offline";
                return info;
            }

            var sections = stdout.Split("---", StringSplitOptions.None);
            if (sections.Length > 0)
                info.Model = sections[0].Trim();
            if (sections.Length > 1)
                info.AndroidVersion = sections[1].Trim();
            if (sections.Length > 2)
            {
                var (w, h) = ParseEffectiveScreenSize(sections[2]);
                info.ScreenWidth = w;
                info.ScreenHeight = h;
            }
            if (sections.Length > 3)
            {
                info.IsShopeeInstalled = sections[3].Contains("com.shopee.vn", StringComparison.OrdinalIgnoreCase);
            }

            return info;
        }

        private static (int Width, int Height) ParseEffectiveScreenSize(string wmSizeOutput)
        {
            int physW = 720, physH = 1480;
            int? ovW = null, ovH = null;

            foreach (string line in wmSizeOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = SizeRegex.Match(line);
                if (!m.Success) continue;
                int w = int.Parse(m.Groups[1].Value);
                int h = int.Parse(m.Groups[2].Value);

                if (line.Contains("Override", StringComparison.OrdinalIgnoreCase))
                {
                    ovW = w;
                    ovH = h;
                }
                else if (line.Contains("Physical", StringComparison.OrdinalIgnoreCase))
                {
                    physW = w;
                    physH = h;
                }
            }

            return (ovW ?? physW, ovH ?? physH);
        }

        public async Task WakeScreenAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var (_, stdout, _) = await RunAdbTextAsync(adbPath, $"-s {serial} shell \"dumpsys power | grep mWakefulness\"", 6000, ct);
            if (!stdout.Contains("Awake", StringComparison.OrdinalIgnoreCase))
            {
                await RunAdbTextAsync(adbPath, $"-s {serial} shell input keyevent 224", 5000, ct); // KEYCODE_WAKEUP
                await Task.Delay(500, ct);
                // Mở màn hình khóa dạng Vuốt (Swipe / None) nếu máy vừa ngủ dậy
                await RunAdbTextAsync(adbPath, $"-s {serial} shell wm dismiss-keyguard", 5000, ct);
                await Task.Delay(400, ct);
            }
        }

        public async Task LaunchShopeeAsync(string serial, string? adbPath, CancellationToken ct)
        {
            await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell monkey -p com.shopee.vn -c android.intent.category.LAUNCHER 1",
                8000,
                ct);
        }

        public async Task ForceStopShopeeAsync(string serial, string? adbPath, CancellationToken ct)
        {
            await RunAdbTextAsync(adbPath, $"-s {serial} shell am force-stop com.shopee.vn", 8000, ct);
        }

        /// <summary>
        /// Đảm bảo Shopee đang chạy ở màn hình chính (nếu chưa chạy sẽ tự khởi chạy và đợi tối đa ~10s cho tới khi vào app).
        /// </summary>
        public async Task<TopActivitySnapshot> EnsureShopeeRunningAsync(
            string serial,
            string? adbPath,
            Action<string> log,
            CancellationToken ct)
        {
            var top = await GetTopActivitySnapshotAsync(serial, adbPath, ct);
            if (top.IsShopeeForeground)
                return top;

            log("Shopee chưa chạy (hoặc đang ở ứng dụng khác) — đang tự khởi chạy com.shopee.vn...");
            await LaunchShopeeAsync(serial, adbPath, ct);

            for (int i = 0; i < 10; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1000, ct);
                top = await GetTopActivitySnapshotAsync(serial, adbPath, ct);
                if (top.IsShopeeForeground)
                {
                    await Task.Delay(1800, ct); // Chờ Dashboard Shopee tải xong giao diện
                    return await GetTopActivitySnapshotAsync(serial, adbPath, ct);
                }
            }

            return top;
        }

        /// <summary>
        /// Force-stop Shopee và khởi chạy lại sạch từ đầu (về Dashboard trang chủ).
        /// </summary>
        public async Task<TopActivitySnapshot> ForceRestartShopeeAsync(
            string serial,
            string? adbPath,
            Action<string> log,
            CancellationToken ct)
        {
            log("🔄 Đang Force Stop ứng dụng Shopee (com.shopee.vn) và mở lại từ đầu...");
            await ForceStopShopeeAsync(serial, adbPath, ct);
            await Task.Delay(1500, ct);
            await LaunchShopeeAsync(serial, adbPath, ct);

            for (int i = 0; i < 12; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1000, ct);
                var top = await GetTopActivitySnapshotAsync(serial, adbPath, ct);
                if (top.IsShopeeForeground)
                {
                    log("✓ Shopee đã khởi chạy lại — chờ trang chủ ổn định...");
                    await Task.Delay(2600, ct);
                    return await GetTopActivitySnapshotAsync(serial, adbPath, ct);
                }
            }

            return await GetTopActivitySnapshotAsync(serial, adbPath, ct);
        }

        public async Task TapAsync(string serial, string? adbPath, int x, int y, bool addHumanJitter, CancellationToken ct)
        {
            int tx = x;
            int ty = y;
            if (addHumanJitter)
            {
                tx = Math.Max(5, x + _rng.Next(-5, 6));
                ty = Math.Max(5, y + _rng.Next(-5, 6));
            }
            await RunAdbTextAsync(adbPath, $"-s {serial} shell input tap {tx} {ty}", 6000, ct);
        }

        public async Task SwipeAsync(
            string serial,
            string? adbPath,
            int x1, int y1,
            int x2, int y2,
            int durationMs,
            CancellationToken ct)
        {
            int jx1 = Math.Max(10, x1 + _rng.Next(-12, 13));
            int jx2 = Math.Max(10, x2 + _rng.Next(-12, 13));
            int dur = Math.Max(120, durationMs + _rng.Next(-35, 45));
            await RunAdbTextAsync(adbPath, $"-s {serial} shell input swipe {jx1} {y1} {jx2} {y2} {dur}", 8000, ct);
        }

        public async Task KeyEventAsync(string serial, string? adbPath, int keyCode, CancellationToken ct)
        {
            await RunAdbTextAsync(adbPath, $"-s {serial} shell input keyevent {keyCode}", 6000, ct);
        }

        /// <summary>
        /// Đọc nhanh phần trăm pin, trạng thái sạc và nhiệt độ pin thực tế từ dumpsys battery (~40ms).
        /// </summary>
        public async Task<AndroidBatteryInfo> GetBatteryInfoAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var (code, stdout, _) = await RunAdbTextAsync(adbPath, $"-s {serial} shell dumpsys battery", 6000, ct);
            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
                return new AndroidBatteryInfo { IsValid = false };

            int level = -1;
            int scale = 100;
            int tempTenths = -1;
            bool ac = false, usb = false, wireless = false;
            int status = 0;
            int health = 2;

            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;

                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (key.Equals("level", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int lv))
                    level = lv;
                else if (key.Equals("scale", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int sc) && sc > 0)
                    scale = sc;
                else if (key.Equals("temperature", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int tp))
                    tempTenths = tp;
                else if (key.Equals("AC powered", StringComparison.OrdinalIgnoreCase))
                    ac = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals("USB powered", StringComparison.OrdinalIgnoreCase))
                    usb = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals("Wireless powered", StringComparison.OrdinalIgnoreCase))
                    wireless = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (key.Equals("status", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int st))
                    status = st;
                else if (key.Equals("health", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, out int hl))
                    health = hl;
            }

            if (level < 0 && tempTenths < 0)
                return new AndroidBatteryInfo { IsValid = false };

            int percent = level >= 0 ? Math.Clamp((int)Math.Round(level * 100.0 / scale), 0, 100) : 0;
            double tempC = tempTenths >= 0 ? Math.Round(tempTenths / 10.0, 1) : 0;
            bool isCharging = ac || usb || wireless || status == 2 || status == 5;

            return new AndroidBatteryInfo
            {
                IsValid = true,
                BatteryPercent = percent,
                TemperatureCelsius = tempC,
                IsCharging = isCharging,
                IsOverheatHealth = health == 3 // BatteryManager.BATTERY_HEALTH_OVERHEAT = 3
            };
        }

        /// <summary>
        /// Đưa thiết bị về trạng thái nghỉ ngơi: tắt hẳn Shopee, dọn các tiến trình nền, về Home và tắt màn hình.
        /// </summary>
        public async Task RestDeviceForProtectionAsync(string serial, string? adbPath, Action<string> log, CancellationToken ct)
        {
            log("🛡️ Đang tắt hẳn ứng dụng Shopee & dọn tiến trình nền trên thiết bị...");
            await RunAdbTextAsync(adbPath, $"-s {serial} shell am force-stop com.shopee.vn", 8000, ct);
            await RunAdbTextAsync(adbPath, $"-s {serial} shell am kill-all", 8000, ct);
            await Task.Delay(400, ct);

            log("🛡️ Đang đưa máy về màn hình chính và tắt màn hình để thiết bị nghỉ ngơi...");
            await RunAdbTextAsync(adbPath, $"-s {serial} shell input keyevent 3", 5000, ct);   // KEYCODE_HOME
            await Task.Delay(350, ct);
            await RunAdbTextAsync(adbPath, $"-s {serial} shell input keyevent 223", 5000, ct); // KEYCODE_SLEEP
        }

        public async Task<AndroidScreenBrightnessState> GetScreenBrightnessAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var (code, stdout, _) = await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell \"settings get system screen_brightness_mode; settings get system screen_brightness\"",
                6000,
                ct);
            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
                return new AndroidScreenBrightnessState { IsValid = false };

            var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length < 2)
                return new AndroidScreenBrightnessState { IsValid = false };

            if (int.TryParse(lines[0].Trim(), out int mode) && int.TryParse(lines[1].Trim(), out int brightness))
            {
                return new AndroidScreenBrightnessState
                {
                    IsValid = true,
                    Mode = mode,
                    Brightness = Math.Clamp(brightness, 0, 255)
                };
            }

            return new AndroidScreenBrightnessState { IsValid = false };
        }

        public async Task<bool> SetMinimumBrightnessAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var (code, _, _) = await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell \"settings put system screen_brightness_mode 0; settings put system screen_brightness 0\"",
                6000,
                ct);
            return code == 0;
        }

        public async Task RestoreScreenBrightnessAsync(string serial, string? adbPath, AndroidScreenBrightnessState state)
        {
            if (!state.IsValid) return;
            await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell \"settings put system screen_brightness {Math.Clamp(state.Brightness, 0, 255)}; settings put system screen_brightness_mode {state.Mode}\"",
                6000,
                CancellationToken.None);
        }

        public async Task<UiDumpResult> DumpUiHierarchyAsync(string serial, string? adbPath, CancellationToken ct)
        {
            const string remotePath = "/sdcard/ap_shopee_dump.xml";
            var (code, stdout, stderr) = await RunAdbTextAsync(
                adbPath,
                $"-s {serial} shell uiautomator dump {remotePath}",
                14000,
                ct);

            string msg = (stdout + " " + stderr).Trim();
            if (msg.Contains("could not get idle state", StringComparison.OrdinalIgnoreCase))
            {
                return new UiDumpResult
                {
                    Success = false,
                    IsIdleTimeout = true,
                    ErrorMessage = "uiautomator dump gặp 'could not get idle state' (phòng live đang chạy animation/chat liên tục)."
                };
            }

            if (code != 0 && !msg.Contains("dumped to", StringComparison.OrdinalIgnoreCase))
            {
                return new UiDumpResult
                {
                    Success = false,
                    ErrorMessage = string.IsNullOrWhiteSpace(msg) ? "uiautomator dump thất bại." : msg
                };
            }

            byte[]? xmlBytes = await RunAdbBytesAsync(adbPath, $"-s {serial} exec-out cat {remotePath}", 8000, ct);
            if (xmlBytes == null || xmlBytes.Length < 32)
            {
                return new UiDumpResult
                {
                    Success = false,
                    ErrorMessage = "Không đọc được nội dung XML từ thiết bị."
                };
            }

            try
            {
                string xmlText = Encoding.UTF8.GetString(xmlBytes);
                int firstTag = xmlText.IndexOf('<');
                if (firstTag > 0)
                    xmlText = xmlText[firstTag..];

                var doc = XDocument.Parse(xmlText);
                var nodes = new List<AndroidUiNode>();
                foreach (var el in doc.Descendants("node"))
                {
                    string boundsStr = (string?)el.Attribute("bounds") ?? string.Empty;
                    var m = BoundsRegex.Match(boundsStr);
                    int l = 0, t = 0, r = 0, b = 0;
                    if (m.Success)
                    {
                        l = int.Parse(m.Groups[1].Value);
                        t = int.Parse(m.Groups[2].Value);
                        r = int.Parse(m.Groups[3].Value);
                        b = int.Parse(m.Groups[4].Value);
                    }

                    nodes.Add(new AndroidUiNode
                    {
                        Text = ((string?)el.Attribute("text") ?? string.Empty).Trim(),
                        ResourceId = (string?)el.Attribute("resource-id") ?? string.Empty,
                        ContentDesc = ((string?)el.Attribute("content-desc") ?? string.Empty).Trim(),
                        ClassName = (string?)el.Attribute("class") ?? string.Empty,
                        PackageName = (string?)el.Attribute("package") ?? string.Empty,
                        Clickable = string.Equals((string?)el.Attribute("clickable"), "true", StringComparison.OrdinalIgnoreCase),
                        Enabled = !string.Equals((string?)el.Attribute("enabled"), "false", StringComparison.OrdinalIgnoreCase),
                        Selected = string.Equals((string?)el.Attribute("selected"), "true", StringComparison.OrdinalIgnoreCase),
                        Left = l,
                        Top = t,
                        Right = r,
                        Bottom = b
                    });
                }

                return new UiDumpResult
                {
                    Success = true,
                    Nodes = nodes
                };
            }
            catch (Exception ex)
            {
                return new UiDumpResult
                {
                    Success = false,
                    ErrorMessage = $"Lỗi phân tích XML UI: {ex.Message}"
                };
            }
        }

        /// <summary>
        /// Kiểm tra cực nhanh (~80ms) trạng thái Activity & hộp Xu bằng dumpsys activity top.
        /// Không bao giờ bị lỗi 'could not get idle state' dù livestream đang chạy rất nhiều animation.
        /// </summary>
        public async Task<TopActivitySnapshot> GetTopActivitySnapshotAsync(string serial, string? adbPath, CancellationToken ct)
        {
            var (code, stdout, _) = await RunAdbTextAsync(adbPath, $"-s {serial} shell dumpsys activity top", 8000, ct);
            if (code != 0 || string.IsNullOrWhiteSpace(stdout))
                return new TopActivitySnapshot();

            string topActivity = string.Empty;
            bool visibleAnchor = false;
            bool visibleRewardBox = false;
            bool visibleStreamerCoinBox = false;

            foreach (string rawLine in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Trim();
                // dumpsys activity top liệt kê Activity từ dưới lên trên -> Activity CUỐI CÙNG mới là màn hình đang hiển thị (foreground)
                if (line.StartsWith("ACTIVITY ", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        topActivity = parts[1];
                        visibleAnchor = false;
                        visibleRewardBox = false;
                        visibleStreamerCoinBox = false;
                    }
                    continue;
                }

                if (line.Contains(":id/tv_anchor_name", StringComparison.OrdinalIgnoreCase) && IsViewLineVisibleWithSize(line))
                    visibleAnchor = true;
                else if (line.Contains(":id/box_view_reward_container_v2", StringComparison.OrdinalIgnoreCase) && IsViewLineVisibleWithSize(line))
                    visibleRewardBox = true;
                else if (line.Contains(":id/box_view_coin_streamer_v2", StringComparison.OrdinalIgnoreCase) && IsViewLineVisibleWithSize(line))
                    visibleStreamerCoinBox = true;
            }

            bool isShopee = topActivity.Contains("com.shopee.vn", StringComparison.OrdinalIgnoreCase);
            bool isDramaActivity = isShopee && topActivity.Contains("NativePlayerActivity", StringComparison.OrdinalIgnoreCase);

            return new TopActivitySnapshot
            {
                TopActivity = topActivity,
                IsShopeeForeground = isShopee,
                IsInLivePlayer = isShopee && !isDramaActivity && (visibleAnchor || visibleRewardBox),
                IsInDramaPlayer = isDramaActivity,
                HasVisibleRewardContainer = isShopee && visibleRewardBox,
                HasVisibleStreamerCoinBox = isShopee && visibleStreamerCoinBox
            };
        }

        private static bool IsViewLineVisibleWithSize(string line)
        {
            var m = ViewVisBoundsRegex.Match(line);
            if (!m.Success) return false;
            if (m.Groups[1].Value != "V") return false;

            int l = int.Parse(m.Groups[2].Value);
            int t = int.Parse(m.Groups[3].Value);
            int r = int.Parse(m.Groups[4].Value);
            int b = int.Parse(m.Groups[5].Value);
            return (r - l) > 10 && (b - t) > 10;
        }

        public async Task<byte[]?> CaptureScreenshotPngAsync(string serial, string? adbPath, CancellationToken ct)
        {
            byte[]? raw = await RunAdbBytesAsync(adbPath, $"-s {serial} exec-out screencap -p", 10000, ct);
            if (raw == null || raw.Length < 24) return null;

            // Xác nhận header PNG: 89 50 4E 47 0D 0A 1A 0A
            if (raw[0] == 0x89 && raw[1] == 0x50 && raw[2] == 0x4E && raw[3] == 0x47)
                return raw;

            return null;
        }

        private async Task<(int ExitCode, string StdOut, string StdErr)> RunAdbTextAsync(
            string? customAdbPath,
            string arguments,
            int timeoutMs,
            CancellationToken ct)
        {
            string exe = ResolveAdbPath(customAdbPath);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var proc = new Process { StartInfo = psi };
            try
            {
                proc.Start();
            }
            catch (Exception ex)
            {
                return (-1, string.Empty, $"Không chạy được ADB ({exe}): {ex.Message}");
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);

            var outTask = proc.StandardOutput.ReadToEndAsync(linked.Token);
            var errTask = proc.StandardError.ReadToEndAsync(linked.Token);

            try
            {
                await proc.WaitForExitAsync(linked.Token);
                string stdout = await outTask;
                string stderr = await errTask;
                return (proc.ExitCode, stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return (-2, string.Empty, $"Lệnh ADB quá thời gian ({timeoutMs / 1000}s): adb {arguments}");
            }
        }

        private async Task<byte[]?> RunAdbBytesAsync(
            string? customAdbPath,
            string arguments,
            int timeoutMs,
            CancellationToken ct)
        {
            string exe = ResolveAdbPath(customAdbPath);
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = new Process { StartInfo = psi };
            try
            {
                proc.Start();
            }
            catch
            {
                return null;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeoutMs);

            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, linked.Token);
            var errTask = proc.StandardError.ReadToEndAsync(linked.Token);

            try
            {
                await copyTask;
                await proc.WaitForExitAsync(linked.Token);
                await errTask;
                return ms.ToArray();
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return null;
            }
        }
    }
}
