using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>一条码:内容与符号制式(QR_CODE/CODE_128/EAN_13…)。</summary>
public sealed record BarcodeHit(string Text, string Format);

/// <summary>
/// 二维码/条码识别(ZXing.Net,全离线):图像解码 → 灰度亮度矩阵 → MultiFormatReader;
/// 不依赖任何图形渲染绑定(自定义灰度 LuminanceSource,Skia 只管解图)。
/// </summary>
public sealed class BarcodeService
{
    private readonly Dictionary<DecodeHintType, object> _hints = new()
    {
        [DecodeHintType.TRY_HARDER] = true,
    };

    /// <summary>识别图像里的码;没有码或解不开图返回 null(不抛)。</summary>
    public BarcodeHit? Decode(byte[] imageBytes)
    {
        try
        {
            using var bitmap = SKBitmap.Decode(imageBytes);
            if (bitmap is null || bitmap.Width < 8 || bitmap.Height < 8)
            {
                return null;
            }

            return DecodeLuminance(ToLuminance(bitmap), bitmap.Width, bitmap.Height);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>灰度矩阵 → 码;没有码返回 null。冷读 + 黑白翻转各试一次。</summary>
    public BarcodeHit? DecodeLuminance(byte[] luminance, int width, int height)
    {
        if (luminance.Length < width * height)
        {
            return null;
        }

        var hit = TryDecode(luminance, width, height);
        if (hit is not null)
        {
            return hit;
        }

        var inverted = new byte[luminance.Length];
        for (var i = 0; i < luminance.Length; i++)
        {
            inverted[i] = (byte)(255 - luminance[i]);
        }

        return TryDecode(inverted, width, height);
    }

    private BarcodeHit? TryDecode(byte[] luminance, int width, int height)
    {
        try
        {
            var reader = new MultiFormatReader();
            var bitmap = new BinaryBitmap(new GlobalHistogramBinarizer(
                new GrayLuminanceSource(luminance, width, height)));
            var result = reader.decode(bitmap, _hints);
            return new BarcodeHit(result.Text, result.BarcodeFormat.ToString());
        }
        catch (Exception ex) when (ex is ReaderException or NullReferenceException or InvalidOperationException)
        {
            // ZXing 找不到码抛 ReaderException;个别图会带出内部 NRE,统一按「无码」处理。
            return null;
        }
    }

    /// <summary>Skia 像素 → 0-255 灰度(标准加权)。</summary>
    public static byte[] ToLuminance(SKBitmap bitmap)
    {
        var pixels = bitmap.Pixels;
        var luminance = new byte[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            luminance[i] = (byte)((pixel.Red * 19595 + pixel.Green * 38469 + pixel.Blue * 7472) >> 16);
        }

        return luminance;
    }

    /// <summary>灰度亮度源:整帧矩阵直接持有,行按需拷贝。</summary>
    private sealed class GrayLuminanceSource(byte[] luminances, int width, int height)
        : LuminanceSource(width, height)
    {
        public override byte[] getRow(int y, byte[] row)
        {
            var start = y * width;
            if (row is null || row.Length < width)
            {
                row = new byte[width];
            }

            Array.Copy(luminances, start, row, 0, width);
            return row;
        }

        public override byte[] Matrix => luminances;
    }
}
