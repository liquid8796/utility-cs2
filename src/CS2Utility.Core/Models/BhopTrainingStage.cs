namespace CS2Utility.Core.Models;

/// <summary>
/// Một giai đoạn trong lộ trình luyện bhop. Mỗi giai đoạn là một file cfg
/// độc lập (self-contained) để exec trên server riêng của người chơi.
/// </summary>
public sealed record BhopTrainingStage(
    string Id,
    string FileName,
    string Name,
    string Goal,
    string Description,
    IReadOnlyList<string> Lines)
{
    /// <summary>Lệnh console để chạy giai đoạn này (exec không cần đuôi .cfg).</summary>
    public string ExecCommand => $"exec {Path.GetFileNameWithoutExtension(FileName)}";
}
