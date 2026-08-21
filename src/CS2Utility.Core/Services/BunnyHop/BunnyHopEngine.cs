using System.Diagnostics;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;

namespace CS2Utility.Core.Services.BunnyHop;

/// <summary>
/// Vòng lặp Bunny Hop Assist. Engine không đọc trạng thái nhân vật: nó chỉ phát các
/// cạnh Space ngắn, đều khi người dùng giữ phím kích hoạt và CS2 đang foreground.
/// </summary>
public sealed class BunnyHopEngine(IBunnyHopInputState inputState, IJumpInputSender jumpSender) : IBunnyHopEngine
{
    public async Task<BunnyHopOutcome> RunAsync(
        BunnyHopOptions options,
        IProgress<BunnyHopUpdate> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(progress);
        options.Validate();

        var clock = Stopwatch.StartNew();
        var nextJumpAt = TimeSpan.Zero;
        var nextProgressAt = TimeSpan.Zero;
        var jumpCount = 0L;
        var outcome = BunnyHopOutcome.Stopped;
        BunnyHopPhase? lastPhase = null;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var isCs2Foreground = inputState.IsCs2Foreground();
                var isActivationKeyDown = inputState.IsActivationKeyDown(options.ActivationKey);
                var now = clock.Elapsed;

                BunnyHopPhase phase;
                if (options.RequireCs2Foreground && !isCs2Foreground)
                {
                    phase = lastPhase is BunnyHopPhase.Active or BunnyHopPhase.Paused
                        ? BunnyHopPhase.Paused
                        : BunnyHopPhase.WaitingForGame;
                    nextJumpAt = now;
                }
                else if (!isActivationKeyDown)
                {
                    phase = BunnyHopPhase.Ready;
                    nextJumpAt = now;
                }
                else
                {
                    phase = BunnyHopPhase.Active;
                    if (now >= nextJumpAt)
                    {
                        if (!jumpSender.TryPulseJump())
                        {
                            outcome = BunnyHopOutcome.Failed;
                            Report(
                                progress,
                                BunnyHopPhase.Failed,
                                jumpCount,
                                isActivationKeyDown,
                                isCs2Foreground,
                                "Windows đã từ chối mô phỏng Space. Nếu CS2 chạy bằng quyền quản trị, hãy mở tool cùng quyền rồi thử lại.");
                            break;
                        }

                        jumpCount++;
                        nextJumpAt += options.JumpInterval;
                        if (nextJumpAt <= now)
                        {
                            // Không bắn dồn một cụm để bù thời gian khi thread vừa bị scheduler giữ lại.
                            nextJumpAt = now + options.JumpInterval;
                        }
                    }
                }

                if (phase != lastPhase || now >= nextProgressAt)
                {
                    Report(progress, phase, jumpCount, isActivationKeyDown, isCs2Foreground, MessageFor(phase));
                    lastPhase = phase;
                    nextProgressAt = now + options.ProgressInterval;
                }

                await Task.Delay(options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = BunnyHopOutcome.Stopped;
        }
        finally
        {
            // Mỗi pulse vốn đã kết thúc bằng UP; lệnh cuối này là dây an toàn cho mọi
            // đường thoát, kể cả lỗi SendInput hoặc app đóng giữa một nhịp.
            jumpSender.ReleaseJump();
        }

        if (outcome == BunnyHopOutcome.Stopped)
        {
            Report(
                progress,
                BunnyHopPhase.Stopped,
                jumpCount,
                isActivationKeyDown: false,
                isCs2Foreground: false,
                "Đã dừng và nhả Space an toàn.");
        }

        return outcome;
    }

    private static string MessageFor(BunnyHopPhase phase) => phase switch
    {
        BunnyHopPhase.WaitingForGame => "Đang chờ cửa sổ Counter-Strike 2 ở foreground.",
        BunnyHopPhase.Ready => "Sẵn sàng — giữ phím kích hoạt để bunny hop.",
        BunnyHopPhase.Active => "Đang phát nhịp Space.",
        BunnyHopPhase.Paused => "Đã mất focus CS2 — nhịp Space được tạm dừng.",
        _ => string.Empty,
    };

    private static void Report(
        IProgress<BunnyHopUpdate> progress,
        BunnyHopPhase phase,
        long jumpCount,
        bool isActivationKeyDown,
        bool isCs2Foreground,
        string? message) =>
        progress.Report(new BunnyHopUpdate
        {
            Phase = phase,
            JumpCount = jumpCount,
            IsActivationKeyDown = isActivationKeyDown,
            IsCs2Foreground = isCs2Foreground,
            Message = message,
        });
}
