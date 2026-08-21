namespace CS2Utility.Core.Models;

/// <summary>Cách gửi lệnh <c>connect</c> vào CS2. Cả ba đều là cơ chế chính chủ của Valve.</summary>
public enum AutoConnectMode
{
    /// <summary>Thử VConsole → netcon, không được thì tự chuyển sang Steam.</summary>
    Auto,

    /// <summary>
    /// Giao thức VConsole2 qua TCP (launch option <c>-vconsole</c>). Im lặng tuyệt đối khi
    /// dùng được, nhưng bản CS2 bán lẻ trên Windows không mở cổng này — cs2.exe không lắng
    /// nghe TCP nào kể cả khi đã có <c>-vconsole</c>. Chủ yếu dành cho Workshop Tools.
    /// </summary>
    VConsole,

    /// <summary>Cổng text thuần từ <c>-netconport</c> (Linux / Workshop Tools).</summary>
    Netcon,

    /// <summary>steam://connect + đọc console.log (cần launch option <c>-condebug</c>).</summary>
    Steam,
}
