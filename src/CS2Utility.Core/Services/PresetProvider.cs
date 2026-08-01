using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Danh sách preset đồ hoạ. Các khoá "setting.videocfg_*" bám theo định dạng
/// cs2_video.txt hiện tại của CS2; nếu Valve đổi tên khoá sau update,
/// VideoConfigService sẽ báo lại các khoá không khớp thay vì ghi sai.
/// </summary>
public sealed class PresetProvider : IPresetProvider
{
    private static readonly IReadOnlyList<string> SharedAutoexecLines =
    [
        "// Giam do tre input, on dinh frametime",
        "engine_low_latency_sleep_after_client_tick true",
    ];

    private static readonly IReadOnlyList<PerformancePreset> Presets =
    [
        new(
            Id: "max-fps",
            Name: "Max FPS",
            Description: "Hạ toàn bộ đồ hoạ xuống thấp nhất — ưu tiên tuyệt đối FPS và độ mát của GPU.",
            Highlights:
            [
                "Mọi chi tiết đồ hoạ: thấp nhất",
                "Tắt MSAA, tắt V-Sync, tắt sharpen",
                "Bật Low Latency (NVIDIA Reflex)",
                "Giữ Boost Player Contrast để dễ thấy địch",
            ],
            VideoSettings: new Dictionary<string, string>
            {
                ["setting.shaderquality"] = "0",
                ["setting.videocfg_shadow_quality"] = "0",
                ["setting.videocfg_texture_detail"] = "0",
                ["setting.videocfg_shader_detail"] = "0",
                ["setting.videocfg_particle_detail"] = "0",
                ["setting.videocfg_ao_detail"] = "0",
                ["setting.videocfg_hdr_detail"] = "0",
                ["setting.videocfg_msaa_mode"] = "1",
                ["setting.videocfg_texture_filtering"] = "0",
                ["setting.videocfg_vsync_mode"] = "0",
                ["setting.videocfg_dynamic_sharpen"] = "0",
                ["setting.videocfg_boost_player_contrast"] = "1",
                ["setting.videocfg_low_latency_mode"] = "1",
            },
            AutoexecLines: SharedAutoexecLines),

        new(
            Id: "esports",
            Name: "Thi đấu",
            Description: "Thiết lập kiểu pro player: đồ hoạ thấp nhưng giữ những gì giúp nhìn địch rõ.",
            Highlights:
            [
                "Shadow thấp — vẫn thấy bóng địch",
                "Texture mức trung bình cho hình sạch",
                "MSAA 2x để viền đỡ nhấp nháy",
                "Low Latency + Boost Contrast bật",
            ],
            VideoSettings: new Dictionary<string, string>
            {
                ["setting.shaderquality"] = "0",
                ["setting.videocfg_shadow_quality"] = "1",
                ["setting.videocfg_texture_detail"] = "1",
                ["setting.videocfg_shader_detail"] = "0",
                ["setting.videocfg_particle_detail"] = "0",
                ["setting.videocfg_ao_detail"] = "0",
                ["setting.videocfg_hdr_detail"] = "0",
                ["setting.videocfg_msaa_mode"] = "2",
                ["setting.videocfg_texture_filtering"] = "1",
                ["setting.videocfg_vsync_mode"] = "0",
                ["setting.videocfg_dynamic_sharpen"] = "0",
                ["setting.videocfg_boost_player_contrast"] = "1",
                ["setting.videocfg_low_latency_mode"] = "1",
            },
            AutoexecLines: SharedAutoexecLines),

        new(
            Id: "balanced",
            Name: "Cân bằng",
            Description: "Đẹp hơn một chút mà vẫn nhẹ — cho máy tầm trung muốn hình ảnh dễ chịu.",
            Highlights:
            [
                "Chi tiết mức trung bình",
                "MSAA 2x, lọc texture khá",
                "Vẫn tắt V-Sync để giảm input lag",
                "Low Latency bật",
            ],
            VideoSettings: new Dictionary<string, string>
            {
                ["setting.shaderquality"] = "1",
                ["setting.videocfg_shadow_quality"] = "1",
                ["setting.videocfg_texture_detail"] = "1",
                ["setting.videocfg_shader_detail"] = "1",
                ["setting.videocfg_particle_detail"] = "1",
                ["setting.videocfg_ao_detail"] = "1",
                ["setting.videocfg_hdr_detail"] = "0",
                ["setting.videocfg_msaa_mode"] = "2",
                ["setting.videocfg_texture_filtering"] = "2",
                ["setting.videocfg_vsync_mode"] = "0",
                ["setting.videocfg_dynamic_sharpen"] = "0",
                ["setting.videocfg_boost_player_contrast"] = "1",
                ["setting.videocfg_low_latency_mode"] = "1",
            },
            AutoexecLines: SharedAutoexecLines),
    ];

    public IReadOnlyList<PerformancePreset> GetPresets() => Presets;
}
