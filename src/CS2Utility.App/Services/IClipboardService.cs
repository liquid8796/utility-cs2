namespace CS2Utility.Services;

/// <summary>Bọc clipboard của WPF để ViewModel không phụ thuộc trực tiếp vào UI framework.</summary>
public interface IClipboardService
{
    bool TrySetText(string text);
}
