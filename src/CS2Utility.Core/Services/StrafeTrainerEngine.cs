using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services;

/// <summary>
/// Chấm điểm thao tác air-strafe: người chơi quét chuột sang hướng nào thì phải
/// giữ đúng phím hướng đó (quét trái + A, quét phải + D), và quét không được quá
/// nhanh — đúng nguyên lý air acceleration của Source engine.
///
/// Đây là bài tập chạy hoàn toàn trong CS2 Utility: chỉ đọc chuột/bàn phím trong
/// cửa sổ của tool, KHÔNG giao tiếp gì với CS2. Con số tốc độ là mô phỏng mang tính
/// tương đối để bạn thấy tiến bộ, không phải giá trị velocity thật trong game.
/// </summary>
public sealed class StrafeTrainerEngine
{
    /// <summary>Tốc độ chạy bộ tối đa trong CS2 (u/s) — mốc khởi điểm.</summary>
    public const double RunSpeed = 250d;

    /// <summary>Chặn trên để con số không phi thực tế.</summary>
    public const double MaxSpeed = 1300d;

    // Ngưỡng tốc độ quét chuột, tính bằng pixel/giây.
    private const double TurnDeadzone = 120d;
    private const double OverturnThreshold = 2600d;

    // Tốc độ thay đổi speed, tính bằng u/s mỗi giây.
    private const double GoodGainRate = 190d;
    private const double OverturnLossRate = 60d;
    private const double WrongKeyLossRate = 520d;
    private const double BothKeysLossRate = 380d;
    private const double NoKeyLossRate = 240d;
    private const double IdleDecayRate = 90d;

    /// <summary>Số mẫu dùng để tính % sync (≈2 giây ở 60 Hz).</summary>
    private const int SyncWindowSize = 120;

    private readonly Queue<bool> _syncWindow = new(SyncWindowSize);

    private double _speed = RunSpeed;
    private double _peakSpeed = RunSpeed;

    public StrafeTrainerState Reset()
    {
        _syncWindow.Clear();
        _speed = RunSpeed;
        _peakSpeed = RunSpeed;
        return BuildState(StrafeVerdict.Idle, TurnDirection.None);
    }

    /// <param name="deltaSeconds">Thời gian từ lần cập nhật trước.</param>
    /// <param name="mouseDeltaX">Chuột đã dịch ngang bao nhiêu pixel trong khoảng đó (âm = sang trái).</param>
    /// <param name="leftKeyHeld">Đang giữ A.</param>
    /// <param name="rightKeyHeld">Đang giữ D.</param>
    public StrafeTrainerState Update(double deltaSeconds, double mouseDeltaX, bool leftKeyHeld, bool rightKeyHeld)
    {
        if (deltaSeconds <= 0)
        {
            return BuildState(StrafeVerdict.Idle, TurnDirection.None);
        }

        var turnRate = mouseDeltaX / deltaSeconds;
        var turnSpeed = Math.Abs(turnRate);
        var turn = turnSpeed < TurnDeadzone
            ? TurnDirection.None
            : turnRate < 0 ? TurnDirection.Left : TurnDirection.Right;

        var verdict = Evaluate(turn, turnSpeed, leftKeyHeld, rightKeyHeld);
        ApplySpeedChange(verdict, deltaSeconds);

        // Chỉ tính điểm khi người chơi đang thực sự quét chuột — đứng im không bị trừ.
        if (turn != TurnDirection.None)
        {
            RecordSyncSample(verdict == StrafeVerdict.Good);
        }

        return BuildState(verdict, turn);
    }

    private static StrafeVerdict Evaluate(TurnDirection turn, double turnSpeed, bool leftKeyHeld, bool rightKeyHeld)
    {
        if (turn == TurnDirection.None)
        {
            return StrafeVerdict.Idle;
        }

        if (leftKeyHeld && rightKeyHeld)
        {
            return StrafeVerdict.BothKeys;
        }

        if (!leftKeyHeld && !rightKeyHeld)
        {
            return StrafeVerdict.NoKey;
        }

        var keyMatchesTurn = turn == TurnDirection.Left ? leftKeyHeld : rightKeyHeld;
        if (!keyMatchesTurn)
        {
            return StrafeVerdict.WrongKey;
        }

        return turnSpeed > OverturnThreshold ? StrafeVerdict.Overturn : StrafeVerdict.Good;
    }

    private void ApplySpeedChange(StrafeVerdict verdict, double deltaSeconds)
    {
        var delta = verdict switch
        {
            // Càng nhanh càng khó tăng thêm — giống cảm giác thật khi bhop.
            StrafeVerdict.Good => GoodGainRate * (1d - _speed / MaxSpeed),
            StrafeVerdict.Overturn => -OverturnLossRate,
            StrafeVerdict.WrongKey => -WrongKeyLossRate,
            StrafeVerdict.BothKeys => -BothKeysLossRate,
            StrafeVerdict.NoKey => -NoKeyLossRate,
            _ => -IdleDecayRate,
        };

        _speed = Math.Clamp(_speed + delta * deltaSeconds, RunSpeed, MaxSpeed);
        _peakSpeed = Math.Max(_peakSpeed, _speed);
    }

    private void RecordSyncSample(bool isGood)
    {
        if (_syncWindow.Count == SyncWindowSize)
        {
            _syncWindow.Dequeue();
        }

        _syncWindow.Enqueue(isGood);
    }

    private StrafeTrainerState BuildState(StrafeVerdict verdict, TurnDirection turn) => new(
        Speed: _speed,
        PeakSpeed: _peakSpeed,
        SyncPercent: _syncWindow.Count == 0 ? 0d : _syncWindow.Count(good => good) * 100d / _syncWindow.Count,
        Verdict: verdict,
        Turn: turn,
        Coaching: CoachingFor(verdict, turn));

    private static string CoachingFor(StrafeVerdict verdict, TurnDirection turn) => verdict switch
    {
        StrafeVerdict.Good => "Đúng rồi — giữ nguyên nhịp này, quét đều tay.",
        StrafeVerdict.Overturn => "Quét chuột quá nhanh: engine không kịp gia tốc. Quét chậm và dài hơn.",
        StrafeVerdict.WrongKey => turn == TurnDirection.Left
            ? "Bạn quét sang TRÁI thì phải giữ A (đang giữ D)."
            : "Bạn quét sang PHẢI thì phải giữ D (đang giữ A).",
        StrafeVerdict.NoKey => turn == TurnDirection.Left
            ? "Thiếu phím: quét trái thì giữ thêm A."
            : "Thiếu phím: quét phải thì giữ thêm D.",
        StrafeVerdict.BothKeys => "Đang giữ cả A và D — hai hướng triệt tiêu, nhả một phím ra.",
        _ => "Quét chuột sang trái/phải và giữ A/D tương ứng để bắt đầu.",
    };
}
