# CS2 Utility

Bộ công cụ desktop cho **Counter-Strike 2** trên Windows 10/11 — tối ưu hiệu năng và thiết lập movement, giao diện WPF dark theme hiện đại.

![.NET 10](https://img.shields.io/badge/.NET-10.0-blueviolet) ![WPF](https://img.shields.io/badge/UI-WPF-blue) ![Tests](https://img.shields.io/badge/tests-15%20passed-brightgreen)

## Tính năng

### ⚡ Tab Hiệu năng
- **3 preset đồ hoạ** (Max FPS / Thi đấu / Cân bằng) ghi thẳng vào `cs2_video.txt` của từng tài khoản Steam — hạ tối đa chi tiết để GPU nhẹ và mát mà game vẫn mượt.
- **Giới hạn FPS** (cách hiệu quả nhất để giảm nhiệt GPU) + **hạ độ phân giải 4:3** kiểu pro player.
- Ghi `autoexec.cfg` (fps_max, low latency) và sinh **launch options** để dán vào Steam.
- Tinh chỉnh Windows: power plan Ultimate/High Performance, mở nhanh Game Mode & GPU scheduling.

### 🐇 Tab Bunny hop
- Tạo **bind nhảy bằng con lăn chuột** (`mwheelup`/`mwheeldown` → `+jump`) — đúng cách các pro như donk, s1mple dùng trong giải đấu thật, kèm phím phụ tuỳ chọn (MOUSE4/MOUSE5/V/C/F/ALT).
- **Chế độ luyện tập offline**: file `cs2utility_practice.cfg` bật `sv_autobunnyhopping` trên server riêng để luyện nhịp nhảy.

### 🛡 An toàn
- Chỉ đọc/ghi file config Valve chính thức hỗ trợ (`autoexec.cfg`, `cs2_video.txt`).
- **Không** inject, **không** đọc/ghi bộ nhớ game, **không** giả lập phím.
- Tự động **backup** (`.bak` kèm timestamp) trước mọi lần ghi.
- Từ chối ghi cài đặt video khi CS2 đang chạy (tránh bị game ghi đè).
- Config của tool nằm trong section có marker `CS2Utility:` — gỡ sạch bằng một nút bấm.

## Cấu trúc & kiến trúc

```
CS2Utility.slnx
├── src/
│   ├── CS2Utility.Core/          # Class library thuần logic — không phụ thuộc UI
│   │   ├── Models/               # Cs2Installation, PerformancePreset, BhopConfig, OperationResult
│   │   ├── Abstractions/         # ICs2Locator, IAutoexecService, IVideoConfigService, …
│   │   └── Services/             # SteamCs2Locator, AutoexecService, VideoConfigService, …
│   └── CS2Utility.App/           # WPF app (.NET 10)
│       ├── ViewModels/           # MVVM — CommunityToolkit.Mvvm (source generators)
│       ├── Views/                # MainWindow + 3 trang (DataTemplate map VM → View)
│       ├── Themes/Theme.xaml     # Design system: màu, typography, controls restyle
│       └── Services/             # ClipboardService (bọc API WPF)
└── tests/
    └── CS2Utility.Core.Tests/    # xUnit — 15 tests cho logic ghi file
```

**Design patterns:**
- **MVVM** (CommunityToolkit.Mvvm) — View không có logic, ViewModel không biết View.
- **Dependency Injection** (Microsoft.Extensions.DependencyInjection) — composition root ở `App.xaml.cs`.
- **Strategy** — preset đồ hoạ là data, thêm preset mới chỉ cần sửa `PresetProvider`.
- **ViewModel-first navigation** — thêm tab mới = 1 ViewModel + 1 View + 1 DataTemplate + 1 dòng trong `MainViewModel.Pages`.
- **Managed config sections** — mọi thứ tool ghi vào `autoexec.cfg` nằm giữa marker `// >>> CS2Utility:X >>>` … `// <<< CS2Utility:X <<<`, áp dụng lại không trùng lặp, gỡ không mất config người dùng.

## Build

Yêu cầu: **Visual Studio 2026** (workload .NET Desktop Development) hoặc **.NET 10 SDK**.

```bash
dotnet build CS2Utility.slnx -c Release
dotnet test  CS2Utility.slnx -c Release
```

Chạy: `src\CS2Utility.App\bin\Release\net10.0-windows\CS2Utility.exe`

### Publish 1 file exe

```bash
dotnet publish src/CS2Utility.App -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
```

(Máy đích cần [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Thêm `--self-contained true` nếu muốn exe chạy độc lập không cần cài runtime — file sẽ nặng hơn.)

## Mở rộng

Thêm chức năng mới (ví dụ tab Crosshair):
1. Tạo service + interface trong `CS2Utility.Core` (nếu cần logic mới).
2. Tạo `CrosshairViewModel` + `CrosshairView`.
3. Đăng ký DI trong `App.xaml.cs`, thêm `DataTemplate` trong `App.xaml`.
4. Thêm 1 dòng `NavPage` trong `MainViewModel`.
