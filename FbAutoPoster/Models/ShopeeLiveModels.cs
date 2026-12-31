using System;
using System.Collections.Generic;

namespace FbAutoPoster.Models
{
    public class ShopeeLiveConfig
    {
        public string DeviceAddress { get; set; } = "192.168.3.79:5555";
        public string AdbExecutablePath { get; set; } = string.Empty;

        /// <summary>
        /// "live" = Bào xu Shopee Live; "drama" = Bào xu Shopee Drama; "video" = Bào xu Shopee Video;
        /// "sequence" = Chuỗi tự động Drama -> Live -> Video -> Kiểm tra lại Live -> Nghỉ ngơi.
        /// </summary>
        public string FarmingTarget { get; set; } = "live";

        /// <summary>
        /// "explore" = Mở ngăn Khám phá chọn phòng có nhãn Xu cao nhất;
        /// "swipe" = Lướt tuần tự từng phiên Live.
        /// </summary>
        public string DiscoveryMode { get; set; } = "explore";

        /// <summary>
        /// Ưu tiên / lọc phòng có mức thưởng tối thiểu (Xu). 0 = nhận tất cả.
        /// </summary>
        public int MinCoinReward { get; set; } = 100;

        /// <summary>
        /// Số lần nhận xu streamer tối đa trong 1 phòng trước khi đổi phòng (0 = nhận tới khi hết xu).
        /// </summary>
        public int MaxClaimsPerRoom { get; set; } = 2;

        /// <summary>
        /// Thời gian chờ tối đa cho 1 mốc xu (phút). Mốc yêu cầu lâu hơn mức này sẽ bỏ qua ngay để tìm phòng nhanh hơn.
        /// </summary>
        public int MaxWaitMinutesPerClaim { get; set; } = 10;

        /// <summary>
        /// Tổng số phút chạy phiên bào xu (0 = chạy liên tục đến khi bấm Dừng).
        /// </summary>
        public int MaxSessionMinutes { get; set; } = 0;

        /// <summary>
        /// Mục tiêu tổng số Xu muốn nhận (0 = không giới hạn).
        /// </summary>
        public int TargetTotalCoins { get; set; } = 0;

        /// <summary>
        /// Tự động bấm nhận hộp thưởng xem Live hàng ngày (hộp cam phía trên).
        /// </summary>
        public bool ClaimDailyWatchBox { get; set; } = true;

        /// <summary>
        /// Thả tim nhẹ định kỳ để giống người xem thật.
        /// </summary>
        public bool HumanLikeHeartTap { get; set; } = true;

        /// <summary>
        /// Tự đánh thức & giữ sáng màn hình thiết bị trong lúc chạy.
        /// </summary>
        public bool KeepScreenAwake { get; set; } = true;

        /// <summary>
        /// Giảm độ sáng màn hình xuống mức tối thiểu (0/255) khi chạy để hạn chế nóng máy, tự khôi phục khi dừng.
        /// </summary>
        public bool DimScreenToMinimum { get; set; } = true;

        /// <summary>
        /// Tự động cập nhật ảnh xem trước màn hình thiết bị trên giao diện.
        /// </summary>
        public bool AutoRefreshPreview { get; set; } = true;

        /// <summary>
        /// Thời gian chờ tối đa (giây) để hộp xu kế tiếp hiện lại sau khi vừa nhận xong (mặc định 25s cho trường hợp hộp hiện lại sau 15-20s).
        /// </summary>
        public int WaitNextBoxSeconds { get; set; } = 25;

        /// <summary>
        /// Thời gian (phút) tránh quay lại cùng một shop vừa bào xong.
        /// </summary>
        public int AvoidRevisitRoomMinutes { get; set; } = 25;

        /// <summary>
        /// Bật cơ chế bảo vệ thiết bị khi quá nóng hoặc pin quá yếu.
        /// </summary>
        public bool EnableDeviceProtection { get; set; } = true;

        /// <summary>
        /// Ngưỡng nhiệt độ pin tối đa (°C). Đạt hoặc vượt ngưỡng này sẽ dừng tác vụ để máy nghỉ (0 = bỏ qua).
        /// </summary>
        public double MaxTemperatureCelsius { get; set; } = 45.0;

        /// <summary>
        /// Ngưỡng pin tối thiểu (%). Pin tụt bằng hoặc thấp hơn mức này sẽ dừng tác vụ để máy nghỉ (0 = bỏ qua).
        /// </summary>
        public int MinBatteryPercent { get; set; } = 15;

        /// <summary>
        /// Khi kích hoạt bảo vệ: tắt hẳn app Shopee, dọn nền, về Home và tắt màn hình cho máy nghỉ ngơi.
        /// </summary>
        public bool CloseAppsAndSleepOnProtect { get; set; } = true;

        // ====== CẤU HÌNH RIÊNG CHO CHẾ ĐỘ SHOPEE DRAMA ======

        /// <summary>
        /// Tự động vuốt chuyển sang tập kế tiếp sau mỗi X giây (0 = để phim tự chuyển tập).
        /// </summary>
        public int DramaSwipeIntervalSeconds { get; set; } = 75;

        /// <summary>
        /// Định kỳ mỗi X phút mở bảng PHẦN THƯỞNG để đồng bộ số dư Xu (0 = tắt mở định kỳ, CHỈ bấm khi phát hiện thật rương 🎁 Bất ngờ).
        /// </summary>
        public int DramaCheckRewardMinutes { get; set; } = 0;

        /// <summary>
        /// Sau khi xem bao nhiêu tập thì quay ra chọn bộ Drama mới (0 = xem liên tục).
        /// </summary>
        public int DramaSwitchSeriesAfterEpisodes { get; set; } = 12;

        /// <summary>
        /// Tổng số phút chạy phiên xem Drama (mặc định 95 phút đủ trọn mốc 90 phút; 0 = không giới hạn).
        /// </summary>
        public int DramaSessionMinutes { get; set; } = 95;

        /// <summary>
        /// Phát hiện đứng hình / kịch tập cuối (giây): nếu khung hình video đứng yên liên tục quá số giây này sẽ tự chuyển tập hoặc đổi bộ phim (0 = tắt).
        /// </summary>
        public int FreezeTimeoutSeconds { get; set; } = 18;

        /// <summary>
        /// Tự bấm nút Điểm danh hàng ngày khi mở trang Phần thưởng Drama.
        /// </summary>
        public bool DramaAutoDailyCheckIn { get; set; } = true;

        /// <summary>
        /// Tự bấm nhận các mốc thưởng Xem Drama khi mở trang Phần thưởng.
        /// </summary>
        public bool DramaAutoClaimMilestones { get; set; } = true;

        // ====== CẤU HÌNH RIÊNG CHO CHẾ ĐỘ SHOPEE VIDEO ======

        /// <summary>
        /// Tự động vuốt chuyển sang video ngắn tiếp theo sau mỗi X giây (mặc định 25s).
        /// </summary>
        public int VideoSwipeIntervalSeconds { get; set; } = 25;

        /// <summary>
        /// Định kỳ mỗi X phút mở bảng PHẦN THƯỞNG để đồng bộ số dư Xu (0 = tắt mở định kỳ, CHỈ bấm khi phát hiện thật rương 🎁 Bất ngờ).
        /// </summary>
        public int VideoCheckRewardMinutes { get; set; } = 0;

        /// <summary>
        /// Tổng số phút chạy phiên lướt Video (mặc định 95 phút đủ trọn mốc 90 phút; 0 = không giới hạn).
        /// </summary>
        public int VideoSessionMinutes { get; set; } = 95;

        /// <summary>
        /// Tự bấm nút Điểm danh hàng ngày khi chạy chế độ Shopee Video.
        /// </summary>
        public bool VideoAutoDailyCheckIn { get; set; } = true;

        /// <summary>
        /// Tự bấm nhận các rương/nút thưởng trong mục Xem Live & Video.
        /// </summary>
        public bool VideoAutoClaimMilestones { get; set; } = true;

        // ====== CẤU HÌNH CHUỖI TỰ ĐỘNG (DRAMA -> LIVE -> VIDEO -> CHECK LIVE -> NGHỈ) ======

        /// <summary>
        /// Ở chặng Live (chặng 2): nếu gặp liên tiếp bao nhiêu phòng không có xu / không đạt chuẩn sẽ coi như hết Live và chuyển sang Video.
        /// </summary>
        public int SequenceLiveEmptyRoomsToSwitch { get; set; } = 10;

        /// <summary>
        /// Ở chặng Kiểm tra lại Live (chặng 4): nếu gặp liên tiếp bao nhiêu phòng không có xu sẽ xác nhận đã hết hẳn và tắt app nghỉ.
        /// </summary>
        public int SequenceRecheckLiveEmptyRooms { get; set; } = 6;

        /// <summary>
        /// Tự động Force Stop Shopee, dọn nền và tắt màn hình nghỉ ngơi khi hoàn tất toàn bộ chuỗi.
        /// </summary>
        public bool SequenceSleepWhenAllDone { get; set; } = true;

        // ====== HẸN LỊCH TỰ ĐỘNG KHỞI CHẠY BÀO XU THEO KHUNG GIỜ ======

        /// <summary>
        /// Bật lịch tự động khởi chạy bào xu Shopee theo các khung giờ trong ngày (hoạt động cả khi thu gọn khay hệ thống).
        /// </summary>
        public bool EnableAutoSchedule { get; set; } = false;

        /// <summary>
        /// Danh sách khung giờ tự động chạy trong ngày (định dạng HH:mm hoặc 9h / 9h30, phân cách bằng dấu phẩy).
        /// Mặc định: "09:00, 12:00, 21:00, 00:00".
        /// </summary>
        public string AutoScheduleTimes { get; set; } = "09:00, 12:00, 21:00, 00:00";

        /// <summary>
        /// Phân tích chuỗi khung giờ (hỗ trợ "09:00", "9:00", "9h", "9h30", "24:00" -> "00:00") thành danh sách giờ duy nhất đã sắp xếp.
        /// </summary>
        public static List<TimeSpan> ParseScheduleTimes(string? raw)
        {
            var result = new SortedSet<TimeSpan>();
            if (string.IsNullOrWhiteSpace(raw)) return new List<TimeSpan>();

            var tokens = raw.Split(new[] { ',', ';', '|', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawToken in tokens)
            {
                string t = rawToken.Trim().ToLowerInvariant();
                if (string.IsNullOrEmpty(t)) continue;

                int hour = -1;
                int minute = 0;

                int colonIdx = t.IndexOf(':');
                int hIdx = t.IndexOf('h');
                if (colonIdx > 0)
                {
                    if (int.TryParse(t[..colonIdx], out int hh) && int.TryParse(t[(colonIdx + 1)..], out int mm))
                    {
                        hour = hh;
                        minute = mm;
                    }
                }
                else if (hIdx > 0)
                {
                    string hPart = t[..hIdx];
                    string mPart = t[(hIdx + 1)..].TrimEnd('p', 'm');
                    if (int.TryParse(hPart, out int hh))
                    {
                        hour = hh;
                        if (!string.IsNullOrEmpty(mPart))
                        {
                            if (!int.TryParse(mPart, out minute))
                                continue;
                        }
                    }
                }
                else if (int.TryParse(t, out int onlyHour))
                {
                    hour = onlyHour;
                    minute = 0;
                }

                if (hour == 24 && minute == 0) hour = 0;
                if (hour >= 0 && hour <= 23 && minute >= 0 && minute <= 59)
                {
                    result.Add(new TimeSpan(hour, minute, 0));
                }
            }

            return new List<TimeSpan>(result);
        }

        public static string FormatScheduleTimes(IEnumerable<TimeSpan> slots)
            => string.Join(", ", System.Linq.Enumerable.Select(slots, s => $"{s.Hours:D2}:{s.Minutes:D2}"));

        public static DateTime? GetNextScheduledOccurrence(IEnumerable<TimeSpan> slots, DateTime nowLocal)
        {
            DateTime? best = null;
            foreach (var slot in slots)
            {
                var candidate = nowLocal.Date.Add(slot);
                if (candidate <= nowLocal)
                    candidate = candidate.AddDays(1);
                if (!best.HasValue || candidate < best.Value)
                    best = candidate;
            }
            return best;
        }
    }

    public class AndroidBatteryInfo
    {
        public bool IsValid { get; set; }
        public int BatteryPercent { get; set; }
        public double TemperatureCelsius { get; set; }
        public bool IsCharging { get; set; }
        public bool IsOverheatHealth { get; set; }

        public string ShortBadgeText =>
            !IsValid
                ? "Pin/Nhiệt: —"
                : $"🔋 {BatteryPercent}%{(IsCharging ? "⚡" : "")} • 🌡️ {TemperatureCelsius:0.0}°C";
    }

    public class AndroidDeviceInfo
    {
        public string Serial { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string Model { get; set; } = string.Empty;
        public string AndroidVersion { get; set; } = string.Empty;
        public int ScreenWidth { get; set; } = 720;
        public int ScreenHeight { get; set; } = 1480;
        public bool IsShopeeInstalled { get; set; }

        public bool IsOnline => string.Equals(State, "device", StringComparison.OrdinalIgnoreCase);
        public bool IsTcpIp => Serial.Contains(':');
        public string TransportTag => IsTcpIp ? "Wi-Fi" : "USB";
        public string DropdownSubtitle =>
            string.IsNullOrWhiteSpace(Model)
                ? $"[{TransportTag}] {State}"
                : $"{Model} [{TransportTag}]{(IsOnline ? string.Empty : $" - {State}")}";

        public string DisplayLabel =>
            string.IsNullOrWhiteSpace(Model)
                ? $"{Serial} ({State})"
                : $"{Serial} — {Model} ({ScreenWidth}×{ScreenHeight}, Android {AndroidVersion})";

        public override string ToString() => Serial;
    }

    public class ShopeeLiveStats
    {
        public int TotalCoinsClaimed { get; set; }
        public int StreamerClaimsCount { get; set; }
        public int DailyBoxClaimsCount { get; set; }
        public int RoomsVisited { get; set; }
        public string CurrentRoomName { get; set; } = "—";
        public string CurrentCoinOffer { get; set; } = "—";
        public string CurrentStatus { get; set; } = "Sẵn sàng";
        public DateTime? StartedAt { get; set; }
        public AndroidBatteryInfo? BatteryInfo { get; set; }
        public bool StoppedByProtection { get; set; }
        public string ProtectionReason { get; set; } = string.Empty;
        public int ActiveSequenceStage { get; set; } // 0 = đơn lẻ, 1 = Drama, 2 = Live, 3 = Video, 4 = Check Live, 5 = Đã nghỉ
        public bool FinishedFullSequence { get; set; }
    }
}
