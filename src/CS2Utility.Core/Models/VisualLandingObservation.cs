namespace CS2Utility.Core.Models;

/// <summary>
/// Kết quả cực bảo thủ của bộ ước lượng tiếp đất bằng hình ảnh. <see cref="Unknown"/>
/// bao gồm cả trường hợp đang làm nóng, tín hiệu không chắc và khung hình không hợp lệ.
/// </summary>
public enum VisualLandingState
{
    Unknown,
    ContactLikely,
}

/// <summary>
/// Ảnh chụp trạng thái của bộ ước lượng hình ảnh. Timestamp dùng cùng miền đơn điệu
/// với <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> để phía gọi tự loại
/// quan sát đã cũ trước khi cân nhắc điều chỉnh nhịp.
/// </summary>
public sealed record VisualLandingObservation
{
    public VisualLandingObservation(
        VisualLandingState state,
        double confidence,
        long timestamp,
        bool isSupported,
        bool isValid,
        string? diagnosticCode = null)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }

        if (!double.IsFinite(confidence) || confidence is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(confidence), confidence, "Độ tin cậy phải nằm trong khoảng 0–1.");
        }

        if (state == VisualLandingState.ContactLikely && (!isSupported || !isValid))
        {
            throw new ArgumentException("ContactLikely chỉ hợp lệ khi bộ ước lượng được hỗ trợ và khung hình hợp lệ.");
        }

        State = state;
        Confidence = confidence;
        Timestamp = timestamp;
        IsSupported = isSupported;
        IsValid = isValid;
        DiagnosticCode = diagnosticCode;
    }

    public VisualLandingState State { get; }

    public double Confidence { get; }

    public long Timestamp { get; }

    public bool IsSupported { get; }

    public bool IsValid { get; }

    /// <summary>Mã ngắn ổn định để log/test; không phải chuỗi hiển thị trực tiếp cho người dùng.</summary>
    public string? DiagnosticCode { get; }

    public bool IsContactLikely => State == VisualLandingState.ContactLikely;

    public static VisualLandingObservation Unknown(
        long timestamp,
        bool isSupported,
        bool isValid,
        string? diagnosticCode = null) =>
        new(VisualLandingState.Unknown, 0, timestamp, isSupported, isValid, diagnosticCode);
}
