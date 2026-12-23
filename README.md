# FbAutoPoster — Phần mềm Đăng bài Facebook (Fanpage & Group) trên Windows

Ứng dụng desktop viết bằng **C# WPF (.NET 8)** kết hợp **Microsoft.Playwright**, chạy cục bộ hoàn toàn trên máy Windows của bạn.

## Tính năng chính
- **Quản lý Mẫu bài đăng (Templates):** Tạo, lưu, cập nhật, nhân bản và xóa mẫu (ví dụ: `Bài đăng BA -> G1, G2, G8`; `Bài đăng BB -> G1, G4, G5`; `Bài đăng BC -> G3, G6, G7`). Chọn mẫu sẽ tự động nạp lại nội dung, tư cách đăng, thứ tự ảnh và tích sẵn các nhóm đã chọn.
- **Chọn tư cách đăng:** Đăng bằng **Tài khoản cá nhân** hoặc **Fanpage đang quản lý** (tự động chuyển trang cá nhân trên trình duyệt trước khi đăng).
- **Lưới hình ảnh 4 cột & Kéo-thả đổi vị trí:** Chọn toàn bộ ảnh từ một thư mục hoặc thêm ảnh lẻ, kéo thả trực tiếp giữa các ô để sắp xếp thứ tự `#1, #2, #3...` trước khi đăng lên bài viết.
- **Đồng bộ danh sách Group & Fanpage thực tế:** Dùng trình duyệt thật (`Playwright Persistent Context`) giữ phiên đăng nhập cục bộ trong thư mục `fb_profile/`, tự quét danh sách nhóm đã tham gia và Fanpage quản lý.
- **Cơ chế chạy an toàn:** Hỗ trợ **Chế độ chạy thử (Dry Run)** để điền nội dung và tải ảnh mà chưa bấm Đăng, giãn cách ngẫu nhiên giữa các nhóm (giây) và nút **Dừng khẩn cấp**.

## Yêu cầu hệ thống
1. Windows 10 hoặc Windows 11 (64-bit).
2. **.NET 8.0 SDK** (tải tại `https://dotnet.microsoft.com/en-us/download/dotnet/8.0`).
3. **Google Chrome** hoặc **Microsoft Edge** cài sẵn (hoặc dùng Chromium của Playwright).
4. (Tùy chọn) **Visual Studio 2022** (có cài workload *.NET desktop development*) nếu muốn mở chỉnh sửa mã nguồn.

## Hướng dẫn cài đặt & chạy nhanh
### Cách 1: Chạy bằng script PowerShell tự động
1. Giải nén file `.zip`.
2. Bấm chuột phải vào `setup_and_run.ps1` → chọn **Run with PowerShell** (hoặc mở Terminal trong thư mục giải nén và chạy):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\setup_and_run.ps1
   ```

### Cách 2: Mở bằng Visual Studio 2022
1. Mở file `FbAutoPoster.sln`.
2. Nhấn **Ctrl + Shift + B** để NuGet tự tải `Microsoft.Playwright` và build project.
3. Mở cửa sổ **Terminal** trong Visual Studio (hoặc PowerShell) chạy lệnh cài driver trình duyệt (chỉ cần làm 1 lần):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\FbAutoPoster\bin\Debug\net8.0-windows\playwright.ps1 install chromium
   ```
4. Nhấn **F5** để chạy phần mềm.

## Lưu ý bảo mật
- Toàn bộ phiên đăng nhập được lưu cục bộ tại thư mục `fb_profile/` cạnh file `.exe`. **Không chia sẻ thư mục này cho người khác.**
- Dữ liệu mẫu bài đăng và danh sách nhóm được lưu tại thư mục `data/`.
