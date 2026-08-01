using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CS2Utility.Core.Abstractions;
using CS2Utility.Core.Models;
using CS2Utility.Core.Services;
using CS2Utility.Services;

namespace CS2Utility.ViewModels;

/// <summary>
/// Tab bunny hop: bind nhảy hợp lệ (cách pro dùng thật) + lộ trình luyện 3 giai đoạn
/// bằng cvar phía server.
/// </summary>
public partial class BhopViewModel : ObservableObject
{
    private const string BhopSectionId = "BHOP";
    private const string Cs2NotFoundMessage =
        "Không tìm thấy CS2 trên máy. Sang tab Giới thiệu bấm 'Quét lại' sau khi cài game.";

    private readonly IAutoexecService _autoexec;
    private readonly IClipboardService _clipboard;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BindPreview))]
    private bool _bindWheelDown = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BindPreview))]
    private bool _bindWheelUp = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BindPreview))]
    private bool _keepSpace = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BindPreview))]
    private bool _useExtraKey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BindPreview))]
    private string _selectedExtraKey = "MOUSE4";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _lastOperationSucceeded = true;

    public BhopViewModel(
        Cs2Context context,
        IAutoexecService autoexec,
        IBhopTrainingProvider trainingProvider,
        IClipboardService clipboard)
    {
        Context = context;
        _autoexec = autoexec;
        _clipboard = clipboard;
        Stages = trainingProvider.GetStages();
    }

    public Cs2Context Context { get; }

    public IReadOnlyList<BhopTrainingStage> Stages { get; }

    public IReadOnlyList<string> ExtraKeyOptions { get; } = ["MOUSE4", "MOUSE5", "V", "C", "F", "ALT"];

    public string BindPreview
    {
        get
        {
            var builder = new StringBuilder();
            foreach (var line in BhopBindBuilder.Build(CurrentConfig))
            {
                builder.AppendLine(line);
            }

            return builder.ToString().TrimEnd();
        }
    }

    private BhopConfig CurrentConfig => new()
    {
        BindMouseWheelUp = BindWheelUp,
        BindMouseWheelDown = BindWheelDown,
        KeepSpaceJump = KeepSpace,
        ExtraJumpKey = UseExtraKey ? SelectedExtraKey : null,
    };

    [RelayCommand]
    private void ApplyBinds()
    {
        if (Context.Installation is not { } install)
        {
            SetStatus(false, Cs2NotFoundMessage);
            return;
        }

        var result = _autoexec.WriteSection(install.AutoexecPath, BhopSectionId, BhopBindBuilder.Build(CurrentConfig));
        SetStatus(result.Success, result.Message);
    }

    [RelayCommand]
    private void RemoveBinds()
    {
        if (Context.Installation is not { } install)
        {
            SetStatus(false, Cs2NotFoundMessage);
            return;
        }

        var result = _autoexec.RemoveSection(install.AutoexecPath, BhopSectionId);
        SetStatus(result.Success, result.Message);
    }

    [RelayCommand]
    private void WriteTrainingStages()
    {
        if (Context.Installation is not { } install)
        {
            SetStatus(false, Cs2NotFoundMessage);
            return;
        }

        var written = 0;
        foreach (var stage in Stages)
        {
            var path = Path.Combine(install.CfgFolder, stage.FileName);
            var result = _autoexec.WriteStandaloneConfig(path, stage.Lines);
            if (!result.Success)
            {
                SetStatus(false, $"Lỗi khi ghi {stage.FileName}: {result.Message}");
                return;
            }

            written++;
        }

        SetStatus(true, $"Đã ghi {written} file luyện tập vào thư mục cfg. Vào Practice, mở console và exec từng giai đoạn.");
    }

    [RelayCommand]
    private void CopyExecCommand(BhopTrainingStage? stage)
    {
        if (stage is null)
        {
            return;
        }

        var copied = _clipboard.TrySetText(stage.ExecCommand);
        SetStatus(copied, copied
            ? $"Đã copy '{stage.ExecCommand}' — dán vào console trong game."
            : "Không copy được vào clipboard, thử lại.");
    }

    private void SetStatus(bool succeeded, string message)
    {
        LastOperationSucceeded = succeeded;
        StatusMessage = message;
    }
}
