# CS2 Utility

Bộ công cụ desktop cho **Counter-Strike 2** trên Windows 10/11 — tối ưu hiệu năng, thiết lập movement và tự động vào server community đang đầy, giao diện WPF dark theme hiện đại.

![.NET 10](https://img.shields.io/badge/.NET-10.0-blueviolet) ![WPF](https://img.shields.io/badge/UI-WPF-blue) ![Tests](https://img.shields.io/badge/tests-88%20passed-brightgreen)

## Tính năng

### ⚡ Tab Hiệu năng
- **3 preset đồ hoạ** (Max FPS / Thi đấu / Cân bằng) ghi thẳng vào `cs2_video.txt` của từng tài khoản Steam — hạ tối đa chi tiết để GPU nhẹ và mát mà game vẫn mượt.
- **Giới hạn FPS** (cách hiệu quả nhất để giảm nhiệt GPU) + **hạ độ phân giải 4:3** kiểu pro player.
- Ghi `autoexec.cfg` (fps_max, low latency) và sinh **launch options** để dán vào Steam.
- Tinh chỉnh Windows: power plan Ultimate/High Performance, mở nhanh Game Mode & GPU scheduling.

### 🐇 Tab Bunny hop
- Tạo **bind nhảy bằng con lăn chuột** (`mwheelup`/`mwheeldown` → `+jump`) — đúng cách các pro như donk, s1mple dùng trong giải đấu thật, kèm phím phụ tuỳ chọn (MOUSE4/MOUSE5/V/C/F/ALT).
- **Lộ trình luyện tập 3 giai đoạn** (`cs2u_bhop_stage1..3.cfg`): tách riêng cảm giác strafe → nhịp scroll → điều kiện matchmaking thật. Toàn bộ là cvar phía server (`sv_*`) nên chỉ có tác dụng khi bạn là chủ server, hoàn toàn vô hiệu trong matchmaking.

### 🌐 Tab Vào server
Tự động gửi lại `connect <ip>` tới server community đang đầy cho tới khi có suất, rồi **kêu bíp** báo bạn. Chạy ngầm nên bạn cứ làm việc khác.

| Chế độ | Cơ chế | Ghi chú |
|---|---|---|
| `VConsole` | Giao thức VConsole2 qua TCP 29000 (`-vconsole`) | **Nên dùng trên Windows** — không popup, không cướp focus, không tiếng thông báo |
| `netcon` | Cổng TCP từ `-netconport` | CS2 trên Windows **không** mở cổng này (chỉ Linux / Workshop Tools) |
| `Steam` | `steam://connect/<ip>` + đọc `console.log` | Phương án cuối — Steam mở hộp thoại *Game Info* mỗi lần thử nên tool có sẵn **bộ chắn popup** đẩy nó ra ngoài màn hình |

- **Thiết lập một lần:** thêm `-vconsole -condebug` vào Steam → chuột phải CS2 → Properties → Launch Options, rồi khởi động lại game (có nút Copy sẵn trong tab).
- Nhận biết đã vào server bằng hai đường độc lập: bắt chuỗi trong console (`SignonState_Full`, `CSGO_GAME_UI_STATE_INGAME`…) **và** gửi `status` định kỳ rồi so IP — nên vẫn đúng kể cả khi Valve đổi câu chữ.
- Thấy dấu hiệu "đã vào" thì chưa báo ngay mà nín thở 2 giây: CS2 nhảy sang trạng thái UI in-game **trước** khi server kịp đá ra bằng "Server is full", nên tin dòng đầu tiên là báo nhầm rồi tắt trong khi bạn vẫn ở ngoài.
- Nới thời gian chờ khi phát hiện đang tải map, bỏ qua lỗi tàn dư 3 giây đầu, tự kết nối lại nếu CS2 khởi động lại giữa chừng. Trước mỗi lần thử lại tool gửi `disconnect` để client không kẹt ở phiên connect trước — bảo đảm retry nào cũng thật sự tới server.
- Tuỳ chọn: nghỉ giữa hai lần thử (**1–60 giây**), chờ tối đa mỗi lần (5–180 giây), nhịp kiểm tra, giới hạn số lần, mật khẩu server, "ở lại" (bị rớt thì tự vào lại), bíp khi vào được. Đặt 1 giây thì nhịp thử lại thực tế ≈ 1 giây + thời gian server trả lời.
- Mỗi lượt thử được đánh dấu bằng một mốc `echo` riêng, nên lỗi từ chối của lượt hiện tại được xử lý ngay thay vì phải chờ hết thời gian chờ.
- Nhật ký hiển thị theo màu mức độ, tự cuộn, kèm log đầy đủ ghi ra `%LOCALAPPDATA%\CS2Utility\logs\autoconnect.log`.
- Nhớ server gần đây và mọi tuỳ chọn trong `%APPDATA%\CS2Utility\settings.json`.

### 🛡 An toàn
- Chỉ đọc/ghi file config Valve chính thức hỗ trợ (`autoexec.cfg`, `cs2_video.txt`).
- Tab Vào server chỉ dùng cơ chế chính chủ của Valve: console VConsole2, `-netconport` và `steam://connect`. **Không** đọc/ghi tiến trình game, không mở handle tới `cs2.exe`.
- **Không** inject, **không** đọc/ghi bộ nhớ game, **không** giả lập phím.
- Bộ chắn popup chỉ đụng vào cửa sổ thuộc `steam.exe` / `steamwebhelper.exe`, và *đẩy ra ngoài màn hình* chứ không đóng ngay — vì chính cửa sổ Game Info là thứ chuyển lệnh join sang game.
- Tự động **backup** (`.bak` kèm timestamp) trước mọi lần ghi config.
- Từ chối ghi cài đặt video khi CS2 đang chạy (tránh bị game ghi đè).
- Config của tool nằm trong section có marker `CS2Utility:` — gỡ sạch bằng một nút bấm.

## Cấu trúc & kiến trúc

```
CS2Utility.slnx
├── src/
│   ├── CS2Utility.Core/          # Class library thuần logic — không phụ thuộc UI
│   │   ├── Models/               # Cs2Installation, PerformancePreset, BhopConfig,
│   │   │                         # ServerAddress, AutoConnectOptions, OperationResult
│   │   ├── Abstractions/         # ICs2Locator, IAutoexecService, IAutoConnectEngine, …
│   │   └── Services/
│   │       ├── (chung)           # SteamCs2Locator, AutoexecService, VideoConfigService, …
│   │       └── AutoConnect/      # AutoConnectEngine + Session, VConsoleProtocol,
│   │                             # VConsole/Netcon transport, ConsoleLogTail,
│   │                             # ConsoleLineClassifier, SteamPopupGuard
│   └── CS2Utility.App/           # WPF app (.NET 10)
│       ├── ViewModels/           # MVVM — CommunityToolkit.Mvvm (source generators)
│       ├── Views/                # MainWindow + 4 trang (DataTemplate map VM → View)
│       ├── Themes/Theme.xaml     # Design system: màu, typography, controls restyle
│       ├── Themes/Logo.xaml      # Logo vector — nguồn duy nhất của bộ nhận diện
│       ├── Assets/               # cs2utility.ico (sinh ra từ Logo.xaml)
│       ├── Behaviors/            # PasswordBoxAssist (bind được PasswordBox.Password)
│       └── Services/             # ClipboardService, JsonAppSettingsStore, AppPaths
├── tests/
│   └── CS2Utility.Core.Tests/    # xUnit — 88 tests, gồm test tích hợp chạy engine
│                                 # qua một VConsole server giả trên loopback
└── tools/
    └── IconGen/                  # Sinh .ico nhiều độ phân giải từ Logo.xaml
```

**Design patterns:**
- **MVVM** (CommunityToolkit.Mvvm) — View không có logic, ViewModel không biết View.
- **Dependency Injection** (Microsoft.Extensions.DependencyInjection) — composition root ở `App.xaml.cs`.
- **Strategy** — preset đồ hoạ là data, thêm preset mới chỉ cần sửa `PresetProvider`; transport của auto connect cũng cắm thêm được qua `SocketConsoleTransport`.
- **ViewModel-first navigation** — thêm tab mới = 1 ViewModel + 1 View + 1 DataTemplate + 1 dòng trong `MainViewModel.Pages`.
- **Managed config sections** — mọi thứ tool ghi vào `autoexec.cfg` nằm giữa marker `// >>> CS2Utility:X >>>` … `// <<< CS2Utility:X <<<`, áp dụng lại không trùng lặp, gỡ không mất config người dùng.
- **Progress reporting qua `IProgress<T>`** — engine chạy async trên thread pool, mọi cập nhật trạng thái + nhật ký tự động marshal về thread UI, ViewModel không cần đụng `Dispatcher`.

## Build

Yêu cầu: **Visual Studio 2026** (workload .NET Desktop Development) hoặc **.NET 10 SDK**.

```bash
dotnet build CS2Utility.slnx -c Release
```

```bash
dotnet test CS2Utility.slnx -c Release
```

Chạy: `src\CS2Utility.App\bin\Release\net10.0-windows\CS2Utility.exe`

### Publish 1 file exe

```bash
dotnet publish src/CS2Utility.App -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
```

(Máy đích cần [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Thêm `--self-contained true` nếu muốn exe chạy độc lập không cần cài runtime — file sẽ nặng hơn.)

## Logo & icon

Logo là **vector thuần** định nghĩa một lần trong [`Themes/Logo.xaml`](src/CS2Utility.App/Themes/Logo.xaml) (một `DrawingImage` trên khung 64×64): ô bo góc gradient cam CS2 + vòng ngắm bốn vạch. Dùng lại ở sidebar và tab Giới thiệu qua `<Image Source="{StaticResource AppLogo}" />` nên sắc nét ở mọi mức DPI.

File `.ico` của exe **được sinh ra từ chính file XAML đó**, nên icon trên taskbar không bao giờ lệch với logo trong app. Sửa logo xong thì chạy lại:

```bash
dotnet run --project tools/IconGen -c Release -- src/CS2Utility.App/Themes/Logo.xaml src/CS2Utility.App/Assets/cs2utility.ico
```

Tool xuất 9 độ phân giải (16 → 256). Khung nhỏ dùng payload BMP, riêng 256 dùng PNG — đúng quy ước để mọi bộ giải mã icon của Windows đều đọc được.

## Mở rộng

Thêm chức năng mới (ví dụ tab Crosshair):
1. Tạo service + interface trong `CS2Utility.Core` (nếu cần logic mới).
2. Tạo `CrosshairViewModel` + `CrosshairView`.
3. Đăng ký DI trong `App.xaml.cs`, thêm `DataTemplate` trong `App.xaml`.
4. Thêm 1 dòng `NavPage` trong `MainViewModel`.
