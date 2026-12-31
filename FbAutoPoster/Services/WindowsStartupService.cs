using System;
using Microsoft.Win32;

namespace FbAutoPoster.Services
{
    /// <summary>
    /// Quản lý đăng ký tự động khởi động Auto Poster cùng Windows (HKCU\...\Run, không cần quyền Admin).
    /// Hỗ trợ tham số --minimized để chạy ngầm gọn vào khay hệ thống (System Tray) khi bật máy.
    /// </summary>
    public static class WindowsStartupService
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "AutoPoster";

        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: false);
                var val = key?.GetValue(AppValueName) as string;
                return !string.IsNullOrWhiteSpace(val);
            }
            catch
            {
                return false;
            }
        }

        public static (bool Success, string Message) SetEnabled(bool enable, bool startMinimized = true)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                                ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
                if (key == null)
                    return (false, "Không thể mở khóa Registry Startup của Windows.");

                if (!enable)
                {
                    if (key.GetValue(AppValueName) != null)
                        key.DeleteValue(AppValueName, throwOnMissingValue: false);
                    return (true, "Đã tắt tự động khởi động cùng Windows.");
                }

                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    return (false, "Không xác định được đường dẫn file thực thi ứng dụng.");

                string command = startMinimized
                    ? $"\"{exePath}\" --minimized"
                    : $"\"{exePath}\"";

                key.SetValue(AppValueName, command, RegistryValueKind.String);
                return (true, startMinimized
                    ? "Đã bật tự động khởi động cùng Windows (tự thu gọn vào khay hệ thống)."
                    : "Đã bật tự động khởi động cùng Windows.");
            }
            catch (Exception ex)
            {
                return (false, $"Lỗi cập nhật khởi động cùng Windows: {ex.Message}");
            }
        }
    }
}
