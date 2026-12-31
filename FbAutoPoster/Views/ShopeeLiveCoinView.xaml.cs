using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FbAutoPoster.Models;
using FbAutoPoster.Services;
using Microsoft.Win32;

namespace FbAutoPoster.Views
{
    public partial class ShopeeLiveCoinView : UserControl
    {
        private readonly StorageService _storage = new();
        private readonly AndroidAdbService _adb = new();
        private readonly ShopeeLiveCoinService _shopeeService;
        private readonly string _logFilePath;
        private readonly object _logFileLock = new();

        private CancellationTokenSource? _cts;
        private TaskExecutionController? _runController;
        private AndroidDeviceInfo? _connectedDevice;
        private ShopeeLiveStats _latestStats = new();
        private volatile ShopeeLiveConfig? _activeRunConfig;

        public bool IsBusy { get; private set; }
        public bool IsPaused => _runController?.IsPaused == true;
        public TaskProgressSnapshot? CurrentProgress => _runController?.LastSnapshot;
        public int SessionTotalCoins => _latestStats.TotalCoinsClaimed;
        public int SessionClaimCount => _latestStats.StreamerClaimsCount + _latestStats.DailyBoxClaimsCount;

        private bool _isLoadingConfig;

        public event Action<bool>? BusyStateChanged;
        public event Action<TaskProgressSnapshot>? ProgressChanged;
        public event Action? ScheduleConfigChanged;
        public event Action<bool>? WindowsStartupChanged;

        public ShopeeLiveCoinView()
        {
            InitializeComponent();
            _shopeeService = new ShopeeLiveCoinService(_adb);
            Directory.CreateDirectory(AppPaths.DataDirectory);
            _logFilePath = Path.Combine(AppPaths.DataDirectory, "shopee_live_last.log");

            LoadConfig();
            ProgressBarPanel.SetIdle("Sẵn sàng kết nối thiết bị Android để bào xu Shopee Live.");
            AppendLog("Tiện ích Bào Xu Shopee Live sẵn sàng. Chọn thiết bị USB/Wi-Fi trong danh sách hoặc nhập IP/deviceID rồi bấm 'Kết nối' hoặc 'BẮT ĐẦU BÀO XU'.");
            Loaded += async (_, _) => await RefreshDeviceListAsync(openDropdown: false, logDetails: false);
        }

        public void CancelRunningOperation()
        {
            _cts?.Cancel();
        }

        private void LoadConfig()
        {
            _isLoadingConfig = true;
            try
            {
                var cfg = _storage.LoadShopeeLiveConfig();
                CboDeviceAddress.Text = string.IsNullOrWhiteSpace(cfg.DeviceAddress) ? "192.168.3.79:5555" : cfg.DeviceAddress;
                SelectComboByTag(CboFarmingTarget, string.IsNullOrWhiteSpace(cfg.FarmingTarget) ? "live" : cfg.FarmingTarget);
                SelectComboByTag(CboDiscoveryMode, cfg.DiscoveryMode);
                TxtMinCoin.Text = cfg.MinCoinReward.ToString();
                TxtMaxClaimsPerRoom.Text = cfg.MaxClaimsPerRoom.ToString();
                TxtMaxWaitMinutes.Text = cfg.MaxWaitMinutesPerClaim.ToString();
                TxtTargetCoins.Text = cfg.TargetTotalCoins.ToString();
                TxtMaxSessionMinutes.Text = cfg.MaxSessionMinutes.ToString();
                TxtWaitNextBoxSeconds.Text = cfg.WaitNextBoxSeconds.ToString();
                TxtAvoidRevisitMinutes.Text = cfg.AvoidRevisitRoomMinutes.ToString();
                TxtDramaSwipeSec.Text = cfg.DramaSwipeIntervalSeconds.ToString();
                TxtDramaCheckRewardMin.Text = cfg.DramaCheckRewardMinutes.ToString();
                TxtDramaSwitchEpisodes.Text = cfg.DramaSwitchSeriesAfterEpisodes.ToString();
                TxtDramaSessionMin.Text = cfg.DramaSessionMinutes.ToString();
                TxtDramaFreezeSec.Text = cfg.FreezeTimeoutSeconds.ToString();
                TxtDramaTargetCoins.Text = cfg.TargetTotalCoins.ToString();
                ChkDramaCheckIn.IsChecked = cfg.DramaAutoDailyCheckIn;
                ChkDramaClaimMilestones.IsChecked = cfg.DramaAutoClaimMilestones;
                TxtVideoSwipeSec.Text = cfg.VideoSwipeIntervalSeconds.ToString();
                TxtVideoCheckRewardMin.Text = cfg.VideoCheckRewardMinutes.ToString();
                TxtVideoSessionMin.Text = cfg.VideoSessionMinutes.ToString();
                TxtVideoFreezeSec.Text = cfg.FreezeTimeoutSeconds.ToString();
                TxtVideoTargetCoins.Text = cfg.TargetTotalCoins.ToString();
                ChkVideoCheckIn.IsChecked = cfg.VideoAutoDailyCheckIn;
                ChkVideoClaimMilestones.IsChecked = cfg.VideoAutoClaimMilestones;
                TxtSeqDramaMin.Text = cfg.DramaSessionMinutes.ToString();
                TxtSeqLiveEmpty.Text = cfg.SequenceLiveEmptyRoomsToSwitch.ToString();
                TxtSeqVideoMin.Text = cfg.VideoSessionMinutes.ToString();
                TxtSeqRecheckEmpty.Text = cfg.SequenceRecheckLiveEmptyRooms.ToString();
                ChkSequenceSleepWhenDone.IsChecked = cfg.SequenceSleepWhenAllDone;
                ChkClaimDailyBox.IsChecked = cfg.ClaimDailyWatchBox;
                ChkHumanHeart.IsChecked = cfg.HumanLikeHeartTap;
                ChkKeepAwake.IsChecked = cfg.KeepScreenAwake;
                ChkDimScreen.IsChecked = cfg.DimScreenToMinimum;
                ChkAutoPreview.IsChecked = cfg.AutoRefreshPreview;
                ChkEnableProtection.IsChecked = cfg.EnableDeviceProtection;
                TxtMaxTempC.Text = cfg.MaxTemperatureCelsius.ToString("0.#", CultureInfo.InvariantCulture);
                TxtMinBattery.Text = cfg.MinBatteryPercent.ToString();
                ChkSleepOnProtect.IsChecked = cfg.CloseAppsAndSleepOnProtect;
                ChkEnableAutoSchedule.IsChecked = cfg.EnableAutoSchedule;
                TxtAutoScheduleTimes.Text = string.IsNullOrWhiteSpace(cfg.AutoScheduleTimes)
                    ? "09:00, 12:00, 21:00, 00:00"
                    : cfg.AutoScheduleTimes;
                ChkStartWithWindows.IsChecked = WindowsStartupService.IsEnabled();

                UpdateModeSpecificUi();
                RefreshScheduleHintUi(cfg.EnableAutoSchedule, TxtAutoScheduleTimes.Text);

                string resolvedAdb = _adb.ResolveAdbPath(cfg.AdbExecutablePath);
                TxtAdbPathHint.Text = $"ADB: {resolvedAdb}";
                TxtAdbPathHint.ToolTip = resolvedAdb;
            }
            finally
            {
                _isLoadingConfig = false;
            }
        }

        private string GetSelectedFarmingTarget()
            => (CboFarmingTarget?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "live";

        private bool IsDramaModeSelected()
            => string.Equals(GetSelectedFarmingTarget(), "drama", StringComparison.OrdinalIgnoreCase);

        private bool IsVideoModeSelected()
            => string.Equals(GetSelectedFarmingTarget(), "video", StringComparison.OrdinalIgnoreCase);

        private bool IsSequenceModeSelected()
            => string.Equals(GetSelectedFarmingTarget(), "sequence", StringComparison.OrdinalIgnoreCase);

        private void CboFarmingTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridLiveConfig == null || GridDramaConfig == null || GridVideoConfig == null || GridSequenceConfig == null) return;
            UpdateModeSpecificUi();
        }

        private void UpdateModeSpecificUi()
        {
            bool isSeq = IsSequenceModeSelected();
            bool isDrama = IsDramaModeSelected();
            bool isVideo = IsVideoModeSelected();
            bool isLive = !isSeq && !isDrama && !isVideo;

            GridLiveConfig.Visibility = isLive ? Visibility.Visible : Visibility.Collapsed;
            GridDramaConfig.Visibility = isDrama ? Visibility.Visible : Visibility.Collapsed;
            GridVideoConfig.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
            GridSequenceConfig.Visibility = isSeq ? Visibility.Visible : Visibility.Collapsed;
            ChkClaimDailyBox.Visibility = (isLive || isSeq) ? Visibility.Visible : Visibility.Collapsed;

            BtnOpenShopeeLive.Content = isSeq
                ? "Mở Shopee Drama"
                : (isDrama ? "Mở Shopee Drama" : (isVideo ? "Mở Shopee Video" : "Mở Shopee Live"));
            BtnStart.Content = isSeq
                ? "▶ CHẠY CHUỖI TỰ ĐỘNG"
                : (isDrama ? "▶ BẮT ĐẦU BÀO XU DRAMA" : (isVideo ? "▶ BẮT ĐẦU BÀO XU VIDEO" : "▶ BẮT ĐẦU BÀO XU LIVE"));
            TxtStatRoomsLabel.Text = isSeq
                ? "PHÒNG / TẬP / VIDEO"
                : (isDrama ? "TẬP ĐÃ XEM" : (isVideo ? "VIDEO ĐÃ LƯỚT" : "PHÒNG ĐÃ GHÉ"));
            TxtStatCurrentLabel.Text = isSeq
                ? "CHẶNG HIỆN TẠI / TRẠNG THÁI"
                : (isDrama ? "TRẠNG THÁI DRAMA / SỐ DƯ" : (isVideo ? "TRẠNG THÁI VIDEO / SỐ DƯ" : "PHÒNG ĐANG XEM / MỨC XU"));
            BtnQuickNextLive.Content = isDrama ? "⬆ Tập tiếp" : (isVideo ? "⬆ Video tiếp" : "⬆ Live tiếp");
            BtnQuickExplore.Content = isLive ? "🎯 Khám phá" : "🎁 Phần thưởng";
            BtnQuickExplore.ToolTip = isLive ? "Mở ngăn Khám phá tìm phòng có xu" : "Mở bảng PHẦN THƯỞNG / bấm nhận Giải thưởng bất ngờ";
        }

        private ShopeeLiveConfig ReadConfigFromUi()
        {
            var saved = _storage.LoadShopeeLiveConfig();
            bool isSeq = IsSequenceModeSelected();
            bool isDrama = IsDramaModeSelected();
            bool isVideo = IsVideoModeSelected();
            string targetCoinText = isDrama ? TxtDramaTargetCoins.Text : (isVideo ? TxtVideoTargetCoins.Text : TxtTargetCoins.Text);
            int dramaMin = ParseNonNegInt(isSeq ? TxtSeqDramaMin.Text : TxtDramaSessionMin.Text, 95);
            int videoMin = ParseNonNegInt(isSeq ? TxtSeqVideoMin.Text : TxtVideoSessionMin.Text, 95);
            return new ShopeeLiveConfig
            {
                DeviceAddress = AndroidAdbService.NormalizeDeviceAddress(GetSelectedDeviceInput()),
                AdbExecutablePath = saved.AdbExecutablePath,
                FarmingTarget = GetSelectedFarmingTarget(),
                DiscoveryMode = (CboDiscoveryMode.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "explore",
                MinCoinReward = ParseNonNegInt(TxtMinCoin.Text, 100),
                MaxClaimsPerRoom = ParseNonNegInt(TxtMaxClaimsPerRoom.Text, 2),
                MaxWaitMinutesPerClaim = Math.Max(1, ParseNonNegInt(TxtMaxWaitMinutes.Text, 10)),
                TargetTotalCoins = ParseNonNegInt(targetCoinText, 0),
                MaxSessionMinutes = ParseNonNegInt(TxtMaxSessionMinutes.Text, 0),
                WaitNextBoxSeconds = ParseNonNegInt(TxtWaitNextBoxSeconds.Text, 25),
                AvoidRevisitRoomMinutes = ParseNonNegInt(TxtAvoidRevisitMinutes.Text, 25),
                DramaSwipeIntervalSeconds = ParseNonNegInt(TxtDramaSwipeSec.Text, 75),
                DramaCheckRewardMinutes = ParseNonNegInt(TxtDramaCheckRewardMin.Text, 0),
                DramaSwitchSeriesAfterEpisodes = ParseNonNegInt(TxtDramaSwitchEpisodes.Text, 12),
                DramaSessionMinutes = dramaMin,
                FreezeTimeoutSeconds = ParseNonNegInt(isVideo ? TxtVideoFreezeSec.Text : TxtDramaFreezeSec.Text, 18),
                DramaAutoDailyCheckIn = ChkDramaCheckIn.IsChecked == true,
                DramaAutoClaimMilestones = ChkDramaClaimMilestones.IsChecked == true,
                VideoSwipeIntervalSeconds = ParseNonNegInt(TxtVideoSwipeSec.Text, 25),
                VideoCheckRewardMinutes = ParseNonNegInt(TxtVideoCheckRewardMin.Text, 0),
                VideoSessionMinutes = videoMin,
                VideoAutoDailyCheckIn = ChkVideoCheckIn.IsChecked == true,
                VideoAutoClaimMilestones = ChkVideoClaimMilestones.IsChecked == true,
                SequenceLiveEmptyRoomsToSwitch = Math.Max(3, ParseNonNegInt(TxtSeqLiveEmpty.Text, 10)),
                SequenceRecheckLiveEmptyRooms = Math.Max(2, ParseNonNegInt(TxtSeqRecheckEmpty.Text, 6)),
                SequenceSleepWhenAllDone = ChkSequenceSleepWhenDone.IsChecked == true,
                ClaimDailyWatchBox = ChkClaimDailyBox.IsChecked == true,
                HumanLikeHeartTap = ChkHumanHeart.IsChecked == true,
                KeepScreenAwake = ChkKeepAwake.IsChecked == true,
                DimScreenToMinimum = ChkDimScreen.IsChecked == true,
                AutoRefreshPreview = ChkAutoPreview.IsChecked == true,
                EnableDeviceProtection = ChkEnableProtection.IsChecked == true,
                MaxTemperatureCelsius = ParseNonNegDouble(TxtMaxTempC.Text, 45.0),
                MinBatteryPercent = Math.Clamp(ParseNonNegInt(TxtMinBattery.Text, 15), 0, 99),
                CloseAppsAndSleepOnProtect = ChkSleepOnProtect.IsChecked == true,
                EnableAutoSchedule = ChkEnableAutoSchedule.IsChecked == true,
                AutoScheduleTimes = NormalizeScheduleTimesText(TxtAutoScheduleTimes.Text)
            };
        }

        private static string NormalizeScheduleTimesText(string? raw)
        {
            var slots = ShopeeLiveConfig.ParseScheduleTimes(raw);
            return slots.Count > 0
                ? ShopeeLiveConfig.FormatScheduleTimes(slots)
                : "09:00, 12:00, 21:00, 00:00";
        }

        public void SyncStartWithWindowsCheckbox(bool enabled)
        {
            Dispatcher.Invoke(() =>
            {
                _isLoadingConfig = true;
                try
                {
                    ChkStartWithWindows.IsChecked = enabled;
                }
                finally
                {
                    _isLoadingConfig = false;
                }
            });
        }

        public void RefreshScheduleHintUi(bool enabled, string? rawTimes)
        {
            Dispatcher.Invoke(() =>
            {
                var slots = ShopeeLiveConfig.ParseScheduleTimes(rawTimes);
                if (!enabled)
                {
                    TxtNextScheduleHint.Text = "Đang tắt";
                    TxtNextScheduleHint.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6B7280"));
                    return;
                }

                if (slots.Count == 0)
                {
                    TxtNextScheduleHint.Text = "Giờ chưa hợp lệ";
                    TxtNextScheduleHint.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC2626"));
                    return;
                }

                var next = ShopeeLiveConfig.GetNextScheduledOccurrence(slots, DateTime.Now);
                if (next.HasValue)
                {
                    var span = next.Value - DateTime.Now;
                    string remain = span.TotalHours >= 1
                        ? $"{(int)span.TotalHours}g{span.Minutes:D2}p"
                        : $"{Math.Max(1, (int)Math.Ceiling(span.TotalMinutes))}p";
                    TxtNextScheduleHint.Text = $"Kế: {next.Value:HH:mm} (còn {remain})";
                    TxtNextScheduleHint.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                }
            });
        }

        private void ChkEnableAutoSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingConfig) return;
            SaveScheduleSettings(logMessage: true);
        }

        private void TxtAutoScheduleTimes_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isLoadingConfig) return;
            SaveScheduleSettings(logMessage: false);
        }

        private void SaveScheduleSettings(bool logMessage)
        {
            var cfg = ReadConfigFromUi();
            TxtAutoScheduleTimes.Text = cfg.AutoScheduleTimes;
            _storage.SaveShopeeLiveConfig(cfg);
            RefreshScheduleHintUi(cfg.EnableAutoSchedule, cfg.AutoScheduleTimes);
            ScheduleConfigChanged?.Invoke();

            if (logMessage)
            {
                AppendLog(cfg.EnableAutoSchedule
                    ? $"⏰ Đã BẬT lịch tự động bào xu vào các khung giờ: {cfg.AutoScheduleTimes} (chế độ: {cfg.FarmingTarget})."
                    : "⏰ Đã TẮT lịch tự động bào xu theo khung giờ.");
            }
        }

        private void ChkStartWithWindows_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingConfig) return;
            bool wantEnable = ChkStartWithWindows.IsChecked == true;
            var (ok, msg) = WindowsStartupService.SetEnabled(wantEnable, startMinimized: true);
            AppendLog(ok ? $"🚀 {msg}" : $"⚠ {msg}");
            if (!ok)
            {
                SyncStartWithWindowsCheckbox(WindowsStartupService.IsEnabled());
                MessageBox.Show(msg, "Khởi động cùng Windows", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            WindowsStartupChanged?.Invoke(wantEnable);
        }

        private static double ParseNonNegDouble(string text, double fallback)
        {
            string normalized = (text ?? string.Empty).Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0
                ? Math.Round(v, 1)
                : fallback;
        }

        private string GetSelectedDeviceInput()
        {
            if (CboDeviceAddress.SelectedItem is AndroidDeviceInfo sel &&
                string.Equals(CboDeviceAddress.Text?.Trim(), sel.Serial, StringComparison.OrdinalIgnoreCase))
            {
                return sel.Serial;
            }
            return (CboDeviceAddress.Text ?? string.Empty).Trim();
        }

        private void CboDeviceAddress_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CboDeviceAddress.SelectedItem is AndroidDeviceInfo sel)
            {
                CboDeviceAddress.Text = sel.Serial;
                _connectedDevice = null;
            }
        }

        private void SaveCurrentConfig()
        {
            var cfg = ReadConfigFromUi();
            CboDeviceAddress.Text = cfg.DeviceAddress;
            _storage.SaveShopeeLiveConfig(cfg);
        }

        private static int ParseNonNegInt(string text, int fallback)
            => int.TryParse((text ?? string.Empty).Trim(), out int v) && v >= 0 ? v : fallback;

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private string? GetConfiguredAdbPath()
        {
            var cfg = _storage.LoadShopeeLiveConfig();
            return string.IsNullOrWhiteSpace(cfg.AdbExecutablePath) ? null : cfg.AdbExecutablePath;
        }

        private async void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (IsBusy) return;
            SaveCurrentConfig();
            await ConnectAndInspectDeviceAsync(capturePreview: true);
        }

        private async Task<AndroidDeviceInfo?> ConnectAndInspectDeviceAsync(bool capturePreview)
        {
            string rawAddr = GetSelectedDeviceInput();
            string? adbPath = GetConfiguredAdbPath();
            UpdateDeviceBadge("Đang kết nối ADB...", "#EFF6FF", "#BFDBFE", "#1D4ED8");

            try
            {
                var (ok, msg, serial) = await _adb.ConnectAsync(rawAddr, adbPath, CancellationToken.None);
                AppendLog(msg);

                if (!ok)
                {
                    _connectedDevice = null;
                    UpdateDeviceBadge("✕ Chưa kết nối được", "#FEF2F2", "#FECACA", "#B91C1C");
                    return null;
                }

                CboDeviceAddress.Text = serial;
                var info = await _adb.GetDeviceDetailsAsync(serial, adbPath, CancellationToken.None);
                _connectedDevice = info;

                if (info.IsOnline)
                {
                    string shopeeTag = info.IsShopeeInstalled ? "Shopee OK" : "Chưa có Shopee";
                    UpdateDeviceBadge($"● {info.Model} ({info.ScreenWidth}×{info.ScreenHeight})", "#ECFDF5", "#A7F3D0", "#047857");

                    var bat = await _adb.GetBatteryInfoAsync(serial, adbPath, CancellationToken.None);
                    if (bat.IsValid)
                    {
                        UpdateBatteryHealthBadge(bat);
                        AppendLog($"✓ Đã kết nối: {info.DisplayLabel} | {shopeeTag} | {bat.ShortBadgeText}");
                    }
                    else
                    {
                        AppendLog($"✓ Đã kết nối: {info.DisplayLabel} | {shopeeTag}");
                    }

                    if (capturePreview)
                    {
                        await CaptureAndShowPreviewAsync(serial, adbPath);
                    }
                    return info;
                }

                UpdateDeviceBadge($"○ {serial} ({info.State})", "#FEF3C7", "#FDE68A", "#B45309");
                return null;
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI kết nối ADB: {ex.Message}");
                UpdateDeviceBadge("✕ Lỗi ADB", "#FEF2F2", "#FECACA", "#B91C1C");
                return null;
            }
        }

        private async void BtnScanDevices_Click(object sender, RoutedEventArgs e)
        {
            if (IsBusy) return;
            await RefreshDeviceListAsync(openDropdown: true, logDetails: true);
        }

        private async Task RefreshDeviceListAsync(bool openDropdown, bool logDetails)
        {
            try
            {
                string currentText = GetSelectedDeviceInput();
                var list = await _adb.ListDevicesAsync(GetConfiguredAdbPath(), CancellationToken.None);

                Dispatcher.Invoke(() =>
                {
                    CboDeviceAddress.ItemsSource = list;
                    if (!string.IsNullOrWhiteSpace(currentText))
                    {
                        CboDeviceAddress.Text = currentText;
                    }
                    else
                    {
                        var firstOnline = list.FirstOrDefault(d => d.IsOnline);
                        if (firstOnline != null)
                            CboDeviceAddress.Text = firstOnline.Serial;
                    }

                    if (openDropdown && list.Count > 0)
                    {
                        CboDeviceAddress.IsDropDownOpen = true;
                    }
                });

                if (logDetails)
                {
                    if (list.Count == 0)
                    {
                        AppendLog("ADB không thấy thiết bị nào. Hãy kiểm tra cáp USB hoặc nhập IP:5555 rồi bấm 'Kết nối'.");
                    }
                    else
                    {
                        AppendLog($"Tìm thấy {list.Count} thiết bị ADB (đã nạp vào danh sách chọn):");
                        foreach (var d in list)
                        {
                            AppendLog($"  • {d.Serial} [{d.TransportTag}, {d.State}]{(string.IsNullOrWhiteSpace(d.Model) ? "" : $" — {d.Model}")}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (logDetails)
                    AppendLog($"LỖI quét ADB: {ex.Message}");
            }
        }

        private async void BtnOpenShopeeLive_Click(object sender, RoutedEventArgs e)
        {
            if (IsBusy) return;
            SaveCurrentConfig();

            var dev = _connectedDevice ?? await ConnectAndInspectDeviceAsync(capturePreview: false);
            if (dev == null || !dev.IsOnline) return;

            try
            {
                BtnOpenShopeeLive.IsEnabled = false;
                bool isSeq = IsSequenceModeSelected();
                bool isDrama = IsDramaModeSelected() || isSeq;
                bool isVideo = IsVideoModeSelected();
                bool ok = isDrama
                    ? await _shopeeService.NavigateToShopeeDramaAsync(
                        dev.Serial, GetConfiguredAdbPath(), dev.ScreenWidth, dev.ScreenHeight, AppendLog, CancellationToken.None)
                    : (isVideo
                        ? await _shopeeService.NavigateToShopeeVideoAsync(
                            dev.Serial, GetConfiguredAdbPath(), dev.ScreenWidth, dev.ScreenHeight, AppendLog, CancellationToken.None)
                        : await _shopeeService.NavigateToShopeeLiveAsync(
                            dev.Serial, GetConfiguredAdbPath(), dev.ScreenWidth, dev.ScreenHeight, AppendLog, CancellationToken.None));

                AppendLog(ok
                    ? (isDrama ? "✓ Đã mở tới màn hình phát Shopee Drama." : (isVideo ? "✓ Đã mở tới màn hình phát Shopee Video." : "✓ Đã mở tới màn hình Shopee Live."))
                    : "Chưa xác nhận được màn hình đích — xem ảnh màn hình bên phải.");
                await CaptureAndShowPreviewAsync(dev.Serial, GetConfiguredAdbPath());
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI mở Shopee: {ex.Message}");
            }
            finally
            {
                BtnOpenShopeeLive.IsEnabled = true;
            }
        }

        private void BtnPickAdb_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Chọn file thực thi adb.exe (Android Platform-Tools)",
                Filter = "ADB Executable (adb.exe)|adb.exe|Tất cả (*.exe)|*.exe"
            };
            if (dlg.ShowDialog() != true) return;

            var cfg = ReadConfigFromUi();
            cfg.AdbExecutablePath = dlg.FileName;
            _storage.SaveShopeeLiveConfig(cfg);
            TxtAdbPathHint.Text = $"ADB: {dlg.FileName}";
            TxtAdbPathHint.ToolTip = dlg.FileName;
            AppendLog($"Đã chọn đường dẫn ADB: {dlg.FileName}");
        }

        private void BtnSaveConfig_Click(object sender, RoutedEventArgs e)
        {
            var updated = ReadConfigFromUi();
            // Đồng bộ các ô chung giữa chế độ đơn & Chuỗi tự động
            TxtDramaFreezeSec.Text = updated.FreezeTimeoutSeconds.ToString();
            TxtVideoFreezeSec.Text = updated.FreezeTimeoutSeconds.ToString();
            TxtDramaSessionMin.Text = updated.DramaSessionMinutes.ToString();
            TxtSeqDramaMin.Text = updated.DramaSessionMinutes.ToString();
            TxtVideoSessionMin.Text = updated.VideoSessionMinutes.ToString();
            TxtSeqVideoMin.Text = updated.VideoSessionMinutes.ToString();
            TxtAutoScheduleTimes.Text = updated.AutoScheduleTimes;
            CboDeviceAddress.Text = updated.DeviceAddress;
            _storage.SaveShopeeLiveConfig(updated);
            RefreshScheduleHintUi(updated.EnableAutoSchedule, updated.AutoScheduleTimes);
            ScheduleConfigChanged?.Invoke();

            if (IsBusy)
            {
                _activeRunConfig = updated;
                AppendLog("✓ Đã lưu & ÁP DỤNG NGAY thông số mới vào phiên đang chạy!");
            }
            else
            {
                AppendLog("Đã lưu cấu hình Bào Xu Shopee.");
            }
        }

        public void TriggerScheduledRun(string slotLabel)
        {
            Dispatcher.InvokeAsync(async () =>
            {
                if (IsBusy)
                {
                    AppendLog($"⏰ [Lịch tự động {slotLabel}] Bỏ qua vì phiên bào xu đang chạy.");
                    return;
                }

                // Tải lại cấu hình mới nhất đã lưu từ ổ đĩa để đảm bảo chạy đúng chế độ & thiết bị đã cài
                LoadConfig();
                AppendLog($"⏰ [Lịch tự động {slotLabel}] Tới khung giờ hẹn — tự động khởi chạy bào xu Shopee!");
                await StartFarmingInternalAsync(scheduledSlotLabel: slotLabel);
            });
        }

        private async void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            await StartFarmingInternalAsync(scheduledSlotLabel: null);
        }

        private async Task StartFarmingInternalAsync(string? scheduledSlotLabel)
        {
            if (IsBusy) return;

            SaveCurrentConfig();
            var cfg = ReadConfigFromUi();
            _activeRunConfig = cfg;

            SetBusyState(true);
            _cts = new CancellationTokenSource();
            _runController = new TaskExecutionController();
            _runController.ProgressChanged += snap =>
            {
                ProgressBarPanel.UpdateFromSnapshot(snap);
                ProgressChanged?.Invoke(snap);
            };
            _runController.PauseStateChanged += paused =>
            {
                Dispatcher.Invoke(() =>
                {
                    BtnPauseResume.Content = paused ? "▶ Tiếp tục" : "⏸ Tạm dừng";
                });
            };

            try
            {
                lock (_logFileLock)
                {
                    try { File.WriteAllText(_logFilePath, string.Empty); } catch { }
                }

                string modeLabel = cfg.FarmingTarget.ToLowerInvariant() switch
                {
                    "sequence" => "CHUỖI TỰ ĐỘNG (DRAMA → LIVE → VIDEO → CHECK LIVE)",
                    "drama" => "SHOPEE DRAMA",
                    "video" => "SHOPEE VIDEO",
                    _ => "SHOPEE LIVE"
                };
                string schedPrefix = string.IsNullOrWhiteSpace(scheduledSlotLabel)
                    ? string.Empty
                    : $"[LỊCH {scheduledSlotLabel}] ";
                AppendLog($"=== {schedPrefix}BẮT ĐẦU TỰ ĐỘNG BÀO XU {modeLabel} ({cfg.DeviceAddress}) ===");
                var stats = await _shopeeService.RunCoinFarmingAsync(
                    cfg,
                    AppendLog,
                    UpdateStatsUi,
                    UpdatePreviewFromBytes,
                    _runController,
                    _cts.Token,
                    () => _activeRunConfig ?? cfg);

                UpdateStatsUi(stats);
                if (stats.StoppedByProtection)
                {
                    string protMsg = $"🛡️ Đã tự dừng để bảo vệ thiết bị: {stats.ProtectionReason} | Tổng nhận: +{stats.TotalCoinsClaimed:N0} Xu.";
                    ProgressBarPanel.SetStopped(protMsg);
                    AppendLog($"=== {protMsg} ===");
                }
                else if (stats.FinishedFullSequence)
                {
                    string seqDoneMsg = $"🏁 Đã bào hết chuỗi (Drama → Live → Video → Check Live): +{stats.TotalCoinsClaimed:N0} Xu{(cfg.SequenceSleepWhenAllDone ? " • Đã tắt Shopee & tắt màn hình nghỉ." : ".")}";
                    ProgressBarPanel.SetCompleted(seqDoneMsg, stats.TotalCoinsClaimed, cfg.TargetTotalCoins);
                    AppendLog($"=== {seqDoneMsg} ===");
                }
                else
                {
                    string doneMsg = $"Hoàn tất: đã nhận +{stats.TotalCoinsClaimed:N0} Xu ({stats.StreamerClaimsCount} lần nhận, {stats.DailyBoxClaimsCount} rương/hộp) qua {stats.RoomsVisited} lượt.";
                    ProgressBarPanel.SetCompleted(doneMsg, stats.TotalCoinsClaimed, cfg.TargetTotalCoins);
                    AppendLog($"=== {doneMsg} ===");
                }
            }
            catch (OperationCanceledException)
            {
                string stopMsg = $"Đã dừng bào xu. Tổng phiên: +{_latestStats.TotalCoinsClaimed} Xu ({_latestStats.StreamerClaimsCount} lần nhận).";
                ProgressBarPanel.SetStopped(stopMsg);
                AppendLog($"=== {stopMsg} ===");
            }
            catch (Exception ex)
            {
                ProgressBarPanel.SetError($"Lỗi: {ex.Message}");
                AppendLog($"LỖI BÀO XU: {ex.Message}");
                // Khi chạy tự động theo lịch hẹn ngầm thì KHÔNG bật MessageBox chặn luồng để các khung giờ kế tiếp vẫn chạy bình thường
                if (string.IsNullOrWhiteSpace(scheduledSlotLabel))
                {
                    MessageBox.Show(ex.Message, "Lỗi Bào Xu Shopee Live", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private void BtnPauseResume_Click(object sender, RoutedEventArgs e)
        {
            if (_runController == null || !IsBusy) return;
            _runController.TogglePause();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            AppendLog("Đang gửi tín hiệu dừng bào xu...");
        }

        private async void BtnCaptureScreen_Click(object sender, RoutedEventArgs e)
        {
            string serial = _connectedDevice?.Serial ?? AndroidAdbService.NormalizeDeviceAddress(GetSelectedDeviceInput());
            string? adbPath = GetConfiguredAdbPath();
            await CaptureAndShowPreviewAsync(serial, adbPath);
            var bat = await _adb.GetBatteryInfoAsync(serial, adbPath, CancellationToken.None);
            if (bat.IsValid) UpdateBatteryHealthBadge(bat);
        }

        private async void BtnQuickNextLive_Click(object sender, RoutedEventArgs e)
        {
            await RunQuickDeviceActionAsync("Vuốt sang Live tiếp theo", async (serial, adbPath, w, h) =>
            {
                await _adb.SwipeAsync(serial, adbPath, w / 2, (int)(h * 0.76), w / 2, (int)(h * 0.22), 320, CancellationToken.None);
                await Task.Delay(1500);
            });
        }

        private async void BtnQuickExplore_Click(object sender, RoutedEventArgs e)
        {
            if (IsDramaModeSelected() || IsVideoModeSelected())
            {
                await RunQuickDeviceActionAsync("Bấm ô PHẦN THƯỞNG / Giải thưởng bất ngờ", async (serial, adbPath, w, h) =>
                {
                    await _adb.TapAsync(serial, adbPath, (int)(w * 0.835), (int)(h * 0.152), true, CancellationToken.None);
                    await Task.Delay(1800);
                });
                return;
            }

            await RunQuickDeviceActionAsync("Mở ngăn Khám phá", async (serial, adbPath, w, h) =>
            {
                await _adb.TapAsync(serial, adbPath, (int)(w * 0.89), (int)(h * 0.156), true, CancellationToken.None);
                await Task.Delay(1500);
            });
        }

        private async void BtnQuickBack_Click(object sender, RoutedEventArgs e)
        {
            await RunQuickDeviceActionAsync("Gửi nút Back", async (serial, adbPath, _, _) =>
            {
                await _adb.KeyEventAsync(serial, adbPath, 4, CancellationToken.None);
                await Task.Delay(900);
            });
        }

        private async void BtnQuickWake_Click(object sender, RoutedEventArgs e)
        {
            await RunQuickDeviceActionAsync("Bật sáng màn hình", async (serial, adbPath, _, _) =>
            {
                await _adb.WakeScreenAsync(serial, adbPath, CancellationToken.None);
                await Task.Delay(500);
            });
        }

        private async Task RunQuickDeviceActionAsync(string label, Func<string, string?, int, int, Task> action)
        {
            try
            {
                string? adbPath = GetConfiguredAdbPath();
                string serial = _connectedDevice?.Serial ?? AndroidAdbService.NormalizeDeviceAddress(GetSelectedDeviceInput());
                int w = _connectedDevice?.ScreenWidth ?? 720;
                int h = _connectedDevice?.ScreenHeight ?? 1480;
                AppendLog($"Thao tác nhanh: {label}...");
                await action(serial, adbPath, w, h);
                await CaptureAndShowPreviewAsync(serial, adbPath);
            }
            catch (Exception ex)
            {
                AppendLog($"LỖI thao tác nhanh ({label}): {ex.Message}");
            }
        }

        private async Task CaptureAndShowPreviewAsync(string serial, string? adbPath)
        {
            try
            {
                byte[]? png = await _adb.CaptureScreenshotPngAsync(serial, adbPath, CancellationToken.None);
                if (png != null && png.Length > 0)
                {
                    UpdatePreviewFromBytes(png);
                }
                else
                {
                    AppendLog("Không chụp được màn hình thiết bị (kiểm tra kết nối ADB).");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Lỗi chụp màn hình: {ex.Message}");
            }
        }

        private void UpdatePreviewFromBytes(byte[] pngBytes)
        {
            try
            {
                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(pngBytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                }
                bmp.Freeze();

                Dispatcher.Invoke(() =>
                {
                    ImgDevicePreview.Source = bmp;
                    TxtPreviewPlaceholder.Visibility = Visibility.Collapsed;
                    TxtPreviewTimestamp.Text = $"Cập nhật lúc {DateTime.Now:HH:mm:ss}";
                });
            }
            catch { }
        }

        private void UpdateStatsUi(ShopeeLiveStats stats)
        {
            _latestStats = stats;
            Dispatcher.Invoke(() =>
            {
                TxtStatTotalCoins.Text = $"{stats.TotalCoinsClaimed:N0} Xu";
                TxtStatClaims.Text = (IsDramaModeSelected() || IsVideoModeSelected() || IsSequenceModeSelected())
                    ? $"{stats.StreamerClaimsCount} lần ({stats.DailyBoxClaimsCount} rương)"
                    : $"{stats.StreamerClaimsCount} ({stats.DailyBoxClaimsCount} hộp cam)";
                TxtStatRooms.Text = IsSequenceModeSelected()
                    ? $"{stats.RoomsVisited} lượt"
                    : (IsDramaModeSelected()
                        ? $"{stats.RoomsVisited} tập"
                        : (IsVideoModeSelected() ? $"{stats.RoomsVisited} video" : $"{stats.RoomsVisited} phòng"));
                TxtStatCurrentRoom.Text = string.IsNullOrWhiteSpace(stats.CurrentCoinOffer) || stats.CurrentCoinOffer == "—"
                    ? stats.CurrentRoomName
                    : $"{stats.CurrentRoomName} ({stats.CurrentCoinOffer})";
                TxtStatCurrentRoom.ToolTip = $"{stats.CurrentRoomName}\n{stats.CurrentStatus}";
                if (stats.ActiveSequenceStage > 0)
                {
                    UpdateSequenceStagePills(stats.ActiveSequenceStage);
                }
                if (stats.BatteryInfo != null && stats.BatteryInfo.IsValid)
                {
                    UpdateBatteryHealthBadge(stats.BatteryInfo);
                }
            });
        }

        private void UpdateSequenceStagePills(int activeStage)
        {
            var pills = new (Border Border, TextBlock Label, int Stage)[]
            {
                (PillStage1, TxtStage1, 1),
                (PillStage2, TxtStage2, 2),
                (PillStage3, TxtStage3, 3),
                (PillStage4, TxtStage4, 4),
                (PillStage5, TxtStage5, 5)
            };

            foreach (var (border, label, stage) in pills)
            {
                if (stage < activeStage || (activeStage == 5 && stage == 5))
                {
                    // Đã hoàn thành chặng
                    border.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
                    border.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#10B981"));
                    label.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
                }
                else if (stage == activeStage)
                {
                    // Đang chạy chặng này
                    border.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFF7ED"));
                    border.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EA580C"));
                    label.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#C2410C"));
                }
                else
                {
                    // Chờ tới lượt
                    border.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F3F4F6"));
                    border.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D1D5DB"));
                    label.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6B7280"));
                }
            }
        }

        private void UpdateBatteryHealthBadge(AndroidBatteryInfo bat)
        {
            Dispatcher.Invoke(() =>
            {
                double maxTemp = ParseNonNegDouble(TxtMaxTempC.Text, 45.0);
                int minBat = ParseNonNegInt(TxtMinBattery.Text, 15);

                bool danger = bat.IsOverheatHealth
                              || (maxTemp > 0 && bat.TemperatureCelsius >= maxTemp)
                              || (minBat > 0 && bat.BatteryPercent <= minBat);
                bool warn = !danger && ((maxTemp > 0 && bat.TemperatureCelsius >= maxTemp - 2.5)
                                        || (minBat > 0 && bat.BatteryPercent <= minBat + 5));

                BadgeBatteryHealth.Visibility = Visibility.Visible;
                TxtBatteryHealth.Text = bat.ShortBadgeText;

                if (danger)
                {
                    BadgeBatteryHealth.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF2F2"));
                    BadgeBatteryHealth.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCA5A5"));
                    TxtBatteryHealth.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B91C1C"));
                }
                else if (warn)
                {
                    BadgeBatteryHealth.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFBEB"));
                    BadgeBatteryHealth.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FCD34D"));
                    TxtBatteryHealth.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));
                }
                else
                {
                    BadgeBatteryHealth.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ECFDF5"));
                    BadgeBatteryHealth.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A7F3D0"));
                    TxtBatteryHealth.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
                }
            });
        }

        private void UpdateDeviceBadge(string text, string bgHex, string borderHex, string fgHex)
        {
            Dispatcher.Invoke(() =>
            {
                TxtDeviceStatus.Text = text;
                BadgeDeviceStatus.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
                BadgeDeviceStatus.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(borderHex));
                TxtDeviceStatus.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
            });
        }

        private void SetBusyState(bool busy)
        {
            IsBusy = busy;
            Dispatcher.Invoke(() =>
            {
                BtnStart.IsEnabled = !busy;
                BtnPauseResume.IsEnabled = busy;
                BtnPauseResume.Content = "⏸ Tạm dừng";
                BtnStop.IsEnabled = busy;
                BtnConnect.IsEnabled = !busy;
                BtnScanDevices.IsEnabled = !busy;
                BtnOpenShopeeLive.IsEnabled = !busy;
                CboDeviceAddress.IsEnabled = !busy;
                CboFarmingTarget.IsEnabled = !busy;
                CboDiscoveryMode.IsEnabled = !busy;
                BtnSaveApplyConfig.Content = busy ? "💾 Áp dụng ngay" : "Lưu cấu hình";
                BtnSaveApplyConfig.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(busy ? "#ECFDF5" : "#FFFFFF"));
                BtnSaveApplyConfig.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(busy ? "#10B981" : "#D1D5DB"));
                BtnSaveApplyConfig.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(busy ? "#047857" : "#1F2937"));
            });
            BusyStateChanged?.Invoke(busy);
        }

        private void BtnClearLog_Click(object sender, RoutedEventArgs e) => TxtLog.Clear();

        private void AppendLog(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
            lock (_logFileLock)
            {
                try { File.AppendAllText(_logFilePath, line); } catch { }
            }

            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.Invoke(() =>
            {
                TxtLog.AppendText(line);
                if (TxtLog.Text.Length > 40000)
                {
                    TxtLog.Text = TxtLog.Text[^30000..];
                }
                TxtLog.ScrollToEnd();
            });
        }
    }
}
