# CS2 Utility

Bộ công cụ desktop cho **Counter-Strike 2** trên Windows 10/11 — tối ưu hiệu năng, luyện movement và tự động vào server community đang đầy, giao diện WPF dark theme hiện đại.

![.NET 10](https://img.shields.io/badge/.NET-10.0-blueviolet) ![WPF](https://img.shields.io/badge/UI-WPF-blue) ![Tests](https://img.shields.io/badge/tests-537%20passed-brightgreen)

## Tính năng

### ⚡ Tab Hiệu năng
- **3 preset đồ hoạ** (Max FPS / Thi đấu / Cân bằng) ghi thẳng vào `cs2_video.txt` của từng tài khoản Steam — hạ tối đa chi tiết để GPU nhẹ và mát mà game vẫn mượt.
- **Giới hạn FPS** (cách hiệu quả nhất để giảm nhiệt GPU) + **hạ độ phân giải 4:3** kiểu pro player.
- Ghi `autoexec.cfg` (fps_max, low latency) và sinh **launch options** để dán vào Steam.
- Tinh chỉnh Windows: power plan Ultimate/High Performance, mở nhanh Game Mode & GPU scheduling.

### 🐇 Tab Bunny Hop
- Tạo nhiều **Auto Combo profile**, mỗi profile có tên, phím giữ riêng và một snapshot cấu hình độc lập. Phím không được trùng giữa các profile; danh sách hỗ trợ Mouse 4/5, chuột giữa, Alt/Shift trái và C/V/X.
- Nút **Bật bộ profile** chỉ arm listener và không trực tiếp phát Space/A/D/mouse. Combo chỉ chạy khi đang giữ phím của một profile; nếu giữ nhiều phím, lần nhấn xuống được quan sát gần nhất thắng, và khi thả profile đó tool quay về profile cũ vẫn còn được giữ.
- Cấu hình profile tự ghi xuống `%APPDATA%\CS2Utility\settings.json` ngay sau mỗi thay đổi; ngoài ra khung **Cấu hình profile đang chọn** có nút **Lưu & sao lưu** để chốt thêm một bản snapshot có dấu thời gian trong `%APPDATA%\CS2Utility\backups\settings-<ngày>-<giờ>.json`. Chỉ 20 bản gần nhất được giữ lại; nhãn bên cạnh nút cho biết đã sao lưu lúc nào và khi nào còn thay đổi chưa nằm trong bản sao lưu nào. Sao lưu dùng được cả lúc bộ profile đang chạy vì nó chỉ ghi file, không đụng vòng lặp input.
- Nhịp **6 / 8 / 12 ms** được chọn riêng cho từng profile; `Tối ưu · 8 ms` và cơ chế quỹ đạo dự đoán cũ vẫn là mặc định khi tạo profile đầu tiên.
- Cấu hình **Auto combo đường thẳng** trong từng profile tự phối hợp Space + A/D + relative mouse MOVE bằng một mô hình air-acceleration Source-style 64 Hz. Ba chu kỳ S dài 512 / 640 / **768 ms (mặc định)**, tương ứng nhịp ổn định giữ mỗi phía 256 / 320 / **384 ms**. Để xuất phát từ tâm, cung đầu tiên chỉ dài nửa nhịp (preset mặc định: 192 ms), rồi các nửa cùng phía ở biên chu kỳ ghép thành đủ 384 ms. Micro-step 4 ms chỉ làm chuyển động mượt, còn tốc độ yaw được khóa tối đa 48°/s theo sensitivity. Mọi chu kỳ đều khép tổng mouse delta X về 0 và từng micro-step còn có chặn cứng ±64 count. Người dùng phải nhập đúng sensitivity CS2 và xác nhận `m_yaw 0.022` cho từng profile trước khi bật bộ profile.
- Tùy chọn con **Rẽ theo chuột vật lý khi auto combo** cho phép người chơi đổi hướng mà không phải dừng combo. Khi nhận chuyển động tay, tool tạm ngừng yaw tự động và ghép chuột trái + A hoặc chuột phải + D; giữ hướng đó tối đa tới khi chuột ngừng quá 30 ms. Sau đó tool nhả A/D, chờ neutral 16 ms và khởi động một cung S tương đối mới quanh hướng camera hiện tại, không phát yaw bù để kéo giật camera về đường cũ. Raw Input bỏ qua các mouse MOVE có marker do chính tool phát nên không tự phản hồi vào quỹ đạo.
- Clip tham chiếu mới dùng chuyển động chuột để gọi chuỗi `+jump/-jump` và hạ `fps_max 32`; đó không phải telemetry A/D hay bằng chứng về một quy luật strafe tối ưu. Tool **không đổi FPS của game** và chỉ dùng các cung camera chậm quan sát được làm giới hạn tham khảo.
- Auto Combo có đúng hai cơ chế điều khiển theo thứ tự trên UI: **Cơ chế cũ · quỹ đạo dự đoán** vẫn là lựa chọn mặc định và giữ nguyên planner open-loop; **Adaptive read memory · A/D + mouse** là lựa chọn thứ hai, chỉ chạy khi người dùng chủ động chọn. Option 2 lọc velocity XYZ, previous origin, view yaw và các capability tùy khả dụng (stamina, contact surface, command/landing tick), rồi chạy các cung S hysteresis tối đa 13° liên tục: gain scheduler giữ cung tăng tốc mạnh qua mốc 300, tự thu corridor theo acceleration/tick ở 128 Hz để phía sửa tuyến vẫn positive-gain, còn cross-track world-space đóng vòng vị trí để không tích lũy lệch trái/phải. Landing coherent giữ horizontal state nhưng reset derivative; mỗi command tick chỉ được phát một mouse step. Cửa an toàn cuối dùng acceleration budget bảo thủ, tách khỏi phase/tick boost của scheduler, để không phát A/D khi mô hình vật lý thật có thể làm giảm tốc. Teleport/respawn vượt travel envelope sẽ phát một bước neutral, re-anchor route và xóa baseline planner cũ. Benchmark raw-memory → filter → controller nhiều hop đạt 300 sau khoảng **5,66 giây ở 64 Hz** và **3,76 giây ở 128 Hz**, với peak lần lượt khoảng 397/450 và không có tick giảm velocity; đây là benchmark Source-style lý tưởng, không phải cam kết cho mọi server/map. Freshness, median/Hampel, acceleration, jerk, angular-rate, yaw unwrap, confidence, hysteresis và slew/rate cap đều fail-closed về đúng bước planner cũ.
- Vòng input ngắn dùng **high-resolution waitable timer** one-shot của Windows, tự fallback sang timer thường khi cần. Scheduler không replay hay bắn dồn các tick bị lỡ, nhờ đó giữ quỹ đạo đều và vẫn dừng an toàn khi mất focus.
- Tuỳ chọn cha **Quan sát địa hình qua memory game (thử nghiệm)** vẫn độc lập với cơ chế Auto Combo: nó cho phép cạnh airborne → grounded kéo sớm một nhịp Space tối đa 4 ms. Reader lấy snapshot coherent của on-ground, velocity, global view yaw và previous origin; extended telemetry chỉ được nhận khi pawn/movement pointer và tick trước/sau còn khớp.
- Bên dưới parent có hai option con **mặc định tắt** cho Auto Combo: **Tránh vật cản bên trái/phải** sweep player hull theo hành lang ngang và hai cung thân người trước-trái/trước-phải; **Tránh cửa/lối vào có khoảng hở thấp** dự đoán ba lane nhảy giữa/trái/phải. Probe grounded theo ramp/bậc cao tối đa 18 unit thay vì xem chúng là tường. Khi còn đủ khoảng tiến 24–40 unit và hành lang thân người an toàn, controller giữ Space, neo origin/hướng cửa ban đầu rồi chạy maneuver S hai pha: strafe lệch khỏi mép nguy hiểm và đảo A/D + mouse về tâm cửa; chỉ `SPACE PAUSED` khi lintel ở quá sát hoặc không còn đường né khả thi. Geometry collision tĩnh được đọc từ VPK của map đang chạy trên background; cache snapshot, gain theo speed, tick identity, hysteresis, debounce và planner rebase giúp giảm jitter quanh mép cửa.
- Attach/read/profile, nhận dạng map, load VPK hoặc sweep geometry lỗi đều fail-safe: không dùng mẫu đó để thay đổi A/D, mouse hay nhịp Space. Health nội bộ vẫn phân biệt `READ WAIT`, `STALE`, `UNSUPPORTED`, `CLEAR`, `AVOID`, `BLOCKED` và `SPACE PAUSED`, nhưng overlay runtime không liệt kê các config/trạng thái vật cản này. Collision thuộc prop/cửa di động không nằm trong world physics tĩnh có thể không được nhận ra.
- Chỉ chạy khi cửa sổ Counter-Strike 2 đang foreground; Alt+Tab hoặc nhả activation sẽ tạm ngừng và mọi đường dừng đều cưỡng bức nhả Space/A/D.
- Overlay trong game là tùy chọn chung và mặc định tắt; khi bật, nó chỉ hiện trên client area lúc CS2 thật sự foreground và không nhận focus/click. Overlay chỉ nêu tên profile runtime đang active (hoặc chưa có profile active), không liệt kê chi tiết config. Reader memory chạy liên tục trong suốt lúc bộ profile được arm — kể cả chưa giữ phím hoặc profile active đang dùng cơ chế cũ — để velocity XYZ, view yaw/heading, stamina, contact/terrain và command tick trên overlay không phụ thuộc vòng đời combo.
- Đây là input assist thử nghiệm và không thể bảo đảm mọi cú tiếp đất trên mọi tickrate/FPS. Chỉ dùng offline, Practice, private hoặc community server cho phép; Valve official server có thể kick movement automation.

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

### ⚙ Tab Cài đặt
Tuỳ chọn của bản thân app, ghi ngay xuống `%APPDATA%\CS2Utility\settings.json` lúc gạt công tắc (tab này không có nút Lưu).

- **Bấm nút đóng thì thu xuống khay hệ thống** — mặc định TẮT. Bật lên thì nút ✕ chỉ giấu cửa sổ, app chạy tiếp dưới khay nên phiên tự vào server hay bunny hop không bị ngắt. Nhấp đúp icon ở khay để mở lại, chuột phải → *Thoát* để tắt hẳn (vẫn chạy đủ trình tự dọn dẹp).
- Cửa sổ chỉ được giấu **sau khi** chắc chắn icon đã nằm trong khay; tạo icon thất bại thì nút đóng quay về thoát như thường, không bao giờ để app biến mất mà không có đường gọi lại.
- **Chỉ một bản chạy mỗi phiên đăng nhập.** Mở app lần nữa (shortcut, taskbar) không tạo cửa sổ thứ hai mà gọi bản đang chạy ra trước mặt — kể cả khi nó đang ẩn dưới khay — rồi tự thoát. Nếu không có chốt này, bản ẩn dưới khay là vô hình nên rất dễ mở trùng và có hai bản cùng lái auto connect. App bị kill/crash vẫn mở lại được bình thường.

### 🛡 An toàn
- Các tính năng cấu hình chỉ đọc/ghi file Valve chính thức hỗ trợ (`autoexec.cfg`, `cs2_video.txt`). Quan sát vật cản chỉ đọc `console.log` và collision asset trong VPK đã cài; không sửa, giải nén ra hay ghi lại game/map.
- Tab Vào server chỉ dùng cơ chế chính chủ của Valve: console VConsole2, `-netconport` và `steam://connect`. **Không** đọc/ghi tiến trình game, không mở handle tới `cs2.exe`.
- **Không inject và không ghi memory game.** Bunny Hop nhận hướng chuột vật lý qua Raw Input, loại các gói synthetic mang marker riêng của tool, hoặc phát relative mouse MOVE và mô phỏng scan code Space/A/D bằng `SendInput`. Trong suốt lúc bộ profile được arm, tool mở handle `PROCESS_VM_READ | PROCESS_QUERY_LIMITED_INFORMATION` tới đúng tiến trình CS2 foreground và duy trì reader dù chưa có combo active hoặc profile đang dùng cơ chế cũ; đọc local-player/on-ground/velocity/view yaw và chỉ nhận stamina/contact/tick khi profile mở rộng đã được xác minh. Các option landing/adaptive chỉ quyết định telemetry có được phép ảnh hưởng input hay không. Mất focus hoặc tắt bộ profile sẽ reset nguồn đọc.
- Bộ chắn popup chỉ đụng vào cửa sổ thuộc `steam.exe` / `steamwebhelper.exe`, và *đẩy ra ngoài màn hình* chứ không đóng ngay — vì chính cửa sổ Game Info là thứ chuyển lệnh join sang game.
- Tự động **backup** (`.bak` kèm timestamp) trước mọi lần ghi config.
- Từ chối ghi cài đặt video khi CS2 đang chạy (tránh bị game ghi đè).
- Config của tool nằm trong section có marker `CS2Utility:` — gỡ sạch bằng một nút bấm.

## Cấu trúc & kiến trúc

```
CS2Utility.slnx
├── src/
│   ├── CS2Utility.Core/          # Class library thuần logic — không phụ thuộc UI
│   │   ├── Models/               # Cs2Installation, PerformancePreset, ServerAddress,
│   │   │                         # AutoConnectOptions, BunnyHopOptions, OperationResult
│   │   ├── Abstractions/         # ICs2Locator, IAutoConnectEngine, IBunnyHopEngine, …
│   │   └── Services/
│   │       ├── (chung)           # SteamCs2Locator, AutoexecService, VideoConfigService, …
│   │       ├── AutoConnect/      # AutoConnectEngine + Session, VConsoleProtocol,
│   │                             # VConsole/Netcon transport, ConsoleLogTail,
│   │                             # ConsoleLineClassifier, SteamPopupGuard
│   │       └── BunnyHop/         # Engine nhịp, Raw Input, SendInput, memory landing reader
│   └── CS2Utility.App/           # WPF app (.NET 10)
│       ├── ViewModels/           # MVVM — CommunityToolkit.Mvvm (source generators)
│       ├── Views/                # MainWindow + 5 trang (DataTemplate map VM → View)
│       ├── Themes/Theme.xaml     # Design system: màu, typography, controls restyle
│       ├── Themes/Logo.xaml      # Logo vector — nguồn duy nhất của bộ nhận diện
│       ├── Assets/               # cs2utility.ico (sinh ra từ Logo.xaml)
│       ├── Behaviors/            # PasswordBoxAssist (bind được PasswordBox.Password)
│       └── Services/             # ClipboardService, JsonAppSettingsStore, AppPaths,
│                                 # TrayIcon (NotifyIcon ở khay hệ thống)
├── tests/
│   ├── CS2Utility.Core.Tests/    # xUnit — 482 tests: config, AutoConnect, BunnyHop
│   │                             # và VConsole server giả trên loopback
│   └── CS2Utility.App.Tests/     # xUnit — 55 tests: cấu hình app + sơ đồ DI + overlay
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

## Third-party attribution

- Phần đọc Source 2 VPK/world physics dùng các package [ValveResourceFormat](https://github.com/ValveResourceFormat/ValveResourceFormat) và `ValveResourceFormat.Renderer` của dự án [Source 2 Viewer](https://s2v.app/), phát hành theo giấy phép MIT.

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
