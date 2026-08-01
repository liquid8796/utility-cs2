namespace CS2Utility.Core.Models;

/// <summary>Kết quả của một thao tác ghi/chỉnh file, kèm thông điệp cho người dùng.</summary>
public sealed record OperationResult(bool Success, string Message)
{
    public static OperationResult Ok(string message) => new(true, message);

    public static OperationResult Fail(string message) => new(false, message);
}
