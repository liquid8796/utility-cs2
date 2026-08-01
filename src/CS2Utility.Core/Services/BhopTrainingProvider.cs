using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Lộ trình 3 giai đoạn để tự luyện bhop tới mức pro. Toàn bộ là cvar phía SERVER
/// (sv_*) nên chỉ có tác dụng khi người chơi là chủ server (Practice / map offline),
/// không có tác dụng trong matchmaking — tức không phải gian lận.
///
/// Ý tưởng: tách kỹ năng ra học riêng rồi mới ghép lại, thay vì tập tất cả một lúc.
/// </summary>
public sealed class BhopTrainingProvider : IBhopTrainingProvider
{
    // Giá trị mặc định của CS2 — dùng lại ở giai đoạn 3 để mô phỏng đúng matchmaking.
    private const string DefaultStaminaMax = "80";
    private const string DefaultStaminaJumpCost = "0.08";
    private const string DefaultStaminaLandCost = "0.050";
    private const string DefaultStaminaRecoveryRate = "60";

    private static IEnumerable<string> PracticeQualityOfLife() =>
    [
        "sv_cheats 1",
        "mp_warmup_end",
        "mp_freezetime 0",
        "mp_roundtime 60",
        "mp_roundtime_defuse 60",
        "mp_ignore_round_win_conditions 1",
        "mp_respawn_on_death_ct 1",
        "mp_respawn_on_death_t 1",
        "bot_kick",
        // Hiện velocity — bắt buộc phải thấy số này mới biết mình nhanh lên hay chậm đi
        "cl_showpos 1",
    ];

    private static readonly IReadOnlyList<BhopTrainingStage> Stages =
    [
        new(
            Id: "stage1",
            FileName: "cs2u_bhop_stage1.cfg",
            Name: "Giai đoạn 1 — Cảm giác strafe",
            Goal: "Học riêng động tác chuột + A/D, chưa cần lo nhịp nhảy.",
            Description:
                "Server tự nhảy hộ bạn (sv_autobunnyhopping), nên bạn rảnh tay tập trung 100% vào việc " +
                "quét chuột đồng bộ với A/D. Giữ W nhả ra, chỉ dùng A/D. Nhìn số velocity: strafe đúng thì " +
                "số tăng dần, sai thì tụt. Ở lại giai đoạn này tới khi giữ được trên 400 u/s ổn định.",
            Lines:
            [
                "// ===== CS2 Utility | Giai doan 1: cam giac strafe =====",
                "// CHI hoat dong khi ban la chu server (Practice / map offline).",
                .. PracticeQualityOfLife(),
                "sv_autobunnyhopping 1",
                "sv_enablebunnyhopping 1",
                "sv_staminamax 0",
                "sv_staminajumpcost 0",
                "sv_staminalandcost 0",
                "sv_staminarecoveryrate 0",
                "sv_falldamage_scale 0",
                "sv_airaccelerate 12",
                "echo \"[CS2 Utility] Giai doan 1: server tu nhay - ban chi tap strafe (A/D + chuot).\"",
            ]),

        new(
            Id: "stage2",
            FileName: "cs2u_bhop_stage2.cfg",
            Name: "Giai đoạn 2 — Nhịp scroll thật",
            Goal: "Tự cuộn chuột để nhảy, nhưng chưa bị game phạt tốc độ.",
            Description:
                "Tắt auto: từ giờ bạn tự cuộn con lăn. Vẫn bỏ giới hạn tốc độ (sv_enablebunnyhopping) và " +
                "bỏ stamina, nên nhảy trượt một nhịp không bị mất hết đà — rất quan trọng để không bị " +
                "chán khi mới học. Mục tiêu: chuỗi 10 nhịp liên tục không rơi tốc độ.",
            Lines:
            [
                "// ===== CS2 Utility | Giai doan 2: nhip scroll that =====",
                "// CHI hoat dong khi ban la chu server (Practice / map offline).",
                .. PracticeQualityOfLife(),
                "sv_autobunnyhopping 0",
                "sv_enablebunnyhopping 1",
                "sv_staminamax 0",
                "sv_staminajumpcost 0",
                "sv_staminalandcost 0",
                "sv_staminarecoveryrate 0",
                "sv_falldamage_scale 0",
                "sv_airaccelerate 12",
                "echo \"[CS2 Utility] Giai doan 2: tu cuon chuot de nhay, chua bi gioi han toc do.\"",
            ]),

        new(
            Id: "stage3",
            FileName: "cs2u_bhop_stage3.cfg",
            Name: "Giai đoạn 3 — Giống hệt matchmaking",
            Goal: "Đúng luật MM: có stamina, có giới hạn tốc độ. Đây là bhop thật.",
            Description:
                "Trả mọi cvar về mặc định của CS2 — chính xác điều kiện bạn gặp trong đấu hạng. Ở đây bhop " +
                "không giúp bạn bay như KZ, mà cho bạn thứ pro thật sự dùng: giữ đà khi vào site, đổi hướng " +
                "nhanh, hạ đất im hơn. Tập được ở đây là bạn đã ngang thao tác trong giải.",
            Lines:
            [
                "// ===== CS2 Utility | Giai doan 3: giong het matchmaking =====",
                "// Tra cvar ve mac dinh CS2 (cung dung de reset server ve binh thuong).",
                .. PracticeQualityOfLife(),
                "sv_autobunnyhopping 0",
                "sv_enablebunnyhopping 0",
                $"sv_staminamax {DefaultStaminaMax}",
                $"sv_staminajumpcost {DefaultStaminaJumpCost}",
                $"sv_staminalandcost {DefaultStaminaLandCost}",
                $"sv_staminarecoveryrate {DefaultStaminaRecoveryRate}",
                "sv_falldamage_scale 1",
                "sv_airaccelerate 12",
                "echo \"[CS2 Utility] Giai doan 3: dieu kien matchmaking - day moi la bhop that.\"",
            ]),
    ];

    public IReadOnlyList<BhopTrainingStage> GetStages() => Stages;
}
