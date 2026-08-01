namespace CS2Utility.Core.Models;

/// <summary>Hướng người chơi đang quét chuột.</summary>
public enum TurnDirection
{
    None,
    Left,
    Right,
}

/// <summary>Đánh giá thao tác ở thời điểm hiện tại.</summary>
public enum StrafeVerdict
{
    /// <summary>Không quét chuột — chưa strafe.</summary>
    Idle,

    /// <summary>Đúng: hướng chuột khớp phím, tốc độ quét nằm trong vùng tối ưu.</summary>
    Good,

    /// <summary>Quét chuột quá nhanh so với đà — Source engine sẽ không cho tăng tốc.</summary>
    Overturn,

    /// <summary>Giữ sai phím (quét trái mà giữ D, hoặc ngược lại).</summary>
    WrongKey,

    /// <summary>Quét chuột nhưng không giữ A/D nào.</summary>
    NoKey,

    /// <summary>Giữ cả A và D — hai hướng triệt tiêu nhau.</summary>
    BothKeys,
}

/// <summary>Trạng thái tức thời của bài luyện strafe.</summary>
public sealed record StrafeTrainerState(
    double Speed,
    double PeakSpeed,
    double SyncPercent,
    StrafeVerdict Verdict,
    TurnDirection Turn,
    string Coaching);
