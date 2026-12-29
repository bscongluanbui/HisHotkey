# HisHotkey — Phím tắt Duyệt/Ký số & Bệnh sử nhanh (FPT eHospital)

Tiện ích desktop `.NET Framework 4.8` (WinForms, single `.exe`) hỗ trợ bác sĩ trên **FPT.eHospital 2.0+**:

- **Phím tắt Duyệt & Ký số**: `Ctrl + 1` (Ký số & In), `Ctrl + 2` (Ký số không in), `F3` (Ký số & giữ cửa sổ Xem phiếu). Chốt chặn bắt buộc kiểm tra đã duyệt (`Bỏ duyệt` / `Hủy duyệt`) trước khi ký.
- **Hỗ trợ Save (`Ctrl + S`)**: tự tăng +1 phút ô Ngày duyệt khi gặp lỗi thời gian duyệt.
- **Thiết bị mặc định**: tự chọn máy siêu âm khi mở ca mới (không khóa, vẫn đổi lại bình thường trong HIS).
- **Bệnh sử nhanh (CLS)**: hiển thị kết luận gần nhất của Siêu âm (tách theo từng nhóm dịch vụ), X-quang (`XQ`), CT, MRI và Nội soi ngay trên màn hình nhập kết quả.

## Cập nhật tự động (Auto-Update)

Mặc định ứng dụng kiểm tra bản mới ngầm từ **GitHub Releases** (`version.json`):
- URL mặc định: `https://github.com/bscongluanbui/HisHotkey/releases/latest/download/version.json`
- Tự kiểm tra sau khi mở 12 giây và mỗi 4 giờ một lần (hoặc bấm **Kiểm tra cập nhật** trong app / Tray menu).
- Khi có phiên bản mới: **tự tải ngầm**, kiểm tra định dạng PE (`MZ`) + **mã băm SHA-256**, lưu sẵn vào `updates\HisHotkey.new.exe`, và **tự áp dụng ở lần mở app tiếp theo** (hoặc bấm nút **Cập nhật ngay** khi rảnh).

### Đổi sang server cập nhật riêng (tuỳ chọn)

Sửa `UpdateManifestUrl` trong `config.json` trỏ tới file `version.json` trên VPS / web server nội bộ:

```json
{
  "AutoUpdateEnabled": true,
  "UpdateManifestUrl": "https://your-server/hishotkey/version.json"
}
```

Cấu trúc `version.json`:

```json
{
  "version": "1.0.1",
  "downloadUrl": "https://your-server/hishotkey/HisHotkey.exe",
  "sha256": "<sha256-hex>",
  "releaseNotes": "Mô tả thay đổi",
  "publishedAt": "2026-12-29T00:00:00Z"
}
```

## Biên dịch từ mã nguồn

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe HisHotkey.csproj /p:Configuration=Release /t:Rebuild /v:minimal
```

Chạy bộ tự kiểm thử:

```powershell
Start-Process -FilePath .\HisHotkey.exe -ArgumentList '--self-test' -Wait -PassThru -NoNewWindow
Get-Content .\selftest_result.txt -Encoding UTF8
```

## Phát hành bản cập nhật mới

- **Cách 1 (GitHub Actions tự động)**: đẩy tag dạng `v1.0.1` lên GitHub → workflow [.github/workflows/release.yml](.github/workflows/release.yml) tự biên dịch `HisHotkey.exe`, tính SHA-256, sinh `version.json` và tạo Release mới.
- **Cách 2 (từ máy cục bộ bằng PowerShell)**:
  ```powershell
  .\scripts\publish-release.ps1 -Version "1.0.1" -Notes "Nội dung cập nhật"
  ```
