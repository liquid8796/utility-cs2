using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CS2Utility.IconGen;

/// <summary>
/// Sinh file .ico nhiều độ phân giải từ logo vector trong Themes/Logo.xaml.
///
/// Đọc thẳng từ file XAML mà app đang dùng, nên icon trên taskbar luôn khớp với
/// logo hiển thị trong app — không có bản sao thứ hai để lệch nhau.
/// </summary>
internal static class Program
{
    /// <summary>Bộ kích thước Windows dùng cho taskbar, alt-tab, Explorer và màn hình HiDPI.</summary>
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    private const string LogoResourceKey = "AppLogo";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Cách dùng: IconGen <đường-dẫn-Logo.xaml> <đường-dẫn-icon-đầu-ra.ico>");
            return 1;
        }

        var (logoPath, icoPath) = (args[0], args[1]);

        if (!File.Exists(logoPath))
        {
            Console.Error.WriteLine($"Không tìm thấy file logo: {logoPath}");
            return 1;
        }

        var logo = LoadLogo(logoPath);
        if (logo is null)
        {
            Console.Error.WriteLine($"Không tìm thấy resource '{LogoResourceKey}' (kiểu DrawingImage) trong {logoPath}");
            return 1;
        }

        var frames = Sizes.Select(size => EncodeFrame(logo, size)).ToArray();

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(icoPath))!);
        WriteIcon(icoPath, Sizes, frames);

        Console.WriteLine($"Đã ghi {icoPath} ({Sizes.Length} kích thước: {string.Join(", ", Sizes)})");
        return 0;
    }

    private static DrawingImage? LoadLogo(string logoPath)
    {
        using var stream = File.OpenRead(logoPath);
        var dictionary = (ResourceDictionary)XamlReader.Load(stream);
        return dictionary[LogoResourceKey] as DrawingImage;
    }

    /// <summary>
    /// PNG chỉ dùng cho khung 256: đó là quy ước mà mọi công cụ icon theo, và một số
    /// bộ giải mã cũ (kể cả System.Drawing) không đọc được khung PNG ở size nhỏ.
    /// </summary>
    private static byte[] EncodeFrame(DrawingImage logo, int size)
    {
        var rendered = Render(logo, size);
        return size >= 256 ? EncodePng(rendered) : EncodeDib(rendered, size);
    }

    private static RenderTargetBitmap Render(DrawingImage logo, int size)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(logo, new Rect(0, 0, size, size));
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// Khung DIB 32bpp: BITMAPINFOHEADER + ảnh XOR (lật ngược từ dưới lên) + mặt nạ AND.
    /// </summary>
    private static byte[] EncodeDib(BitmapSource bitmap, int size)
    {
        // Chuyển sang alpha thẳng: RenderTargetBitmap trả alpha nhân sẵn, đưa nguyên
        // vào DIB sẽ khiến viền khử răng cưa bị tối đi.
        var straight = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        var stride = size * 4;
        var pixels = new byte[stride * size];
        straight.CopyPixels(pixels, stride, 0);

        const int headerSize = 40;
        var maskStride = (size + 31) / 32 * 4;   // 1bpp, mỗi dòng canh 4 byte
        var payload = new byte[headerSize + pixels.Length + (maskStride * size)];

        using var stream = new MemoryStream(payload);
        using var writer = new BinaryWriter(stream);

        writer.Write(headerSize);
        writer.Write(size);
        writer.Write(size * 2);          // biHeight gộp cả ảnh XOR lẫn mặt nạ AND
        writer.Write((ushort)1);         // biPlanes
        writer.Write((ushort)32);        // biBitCount
        writer.Write(0);                 // biCompression = BI_RGB
        writer.Write(pixels.Length);     // biSizeImage
        writer.Write(0);                 // biXPelsPerMeter
        writer.Write(0);                 // biYPelsPerMeter
        writer.Write(0);                 // biClrUsed
        writer.Write(0);                 // biClrImportant

        for (var y = size - 1; y >= 0; y--)
        {
            writer.Write(pixels, y * stride, stride);
        }

        // Mặt nạ AND để toàn 0: độ trong suốt đã nằm ở kênh alpha của ảnh XOR.
        return payload;
    }

    /// <summary>
    /// Ghi container ICO: header 6 byte, mỗi ảnh một entry 16 byte, rồi tới dữ liệu ảnh.
    /// </summary>
    private static void WriteIcon(string path, IReadOnlyList<int> sizes, IReadOnlyList<byte[]> frames)
    {
        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);

        const int headerSize = 6;
        const int entrySize = 16;

        writer.Write((ushort)0);              // reserved
        writer.Write((ushort)1);              // type: 1 = icon
        writer.Write((ushort)frames.Count);

        var offset = headerSize + (entrySize * frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            // 0 nghĩa là 256 — đó là lý do kích thước tối đa của ICO chỉ tới 256.
            writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            writer.Write((byte)0);            // số màu bảng màu (0 = truecolor)
            writer.Write((byte)0);            // reserved
            writer.Write((ushort)1);          // color planes
            writer.Write((ushort)32);         // bits per pixel
            writer.Write(frames[i].Length);
            writer.Write(offset);
            offset += frames[i].Length;
        }

        foreach (var frame in frames)
        {
            writer.Write(frame);
        }
    }
}
