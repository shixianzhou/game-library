using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameLibrary.Services;

/// <summary>
/// 把当前游戏的封面缩成一张小图再做盒式模糊，作为窗口背景。
/// 只在选中游戏变化时算一次，渲染时就是普通图片拉伸，开销可以忽略。
/// </summary>
public static class BackdropBlur
{
    public static BitmapSource? Create(string? path, int targetWidth = 360)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            var source = new BitmapImage();
            source.BeginInit();
            source.CacheOption = BitmapCacheOption.OnLoad;
            source.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            source.DecodePixelWidth = Math.Max(64, targetWidth);
            source.UriSource = new Uri(path, UriKind.Absolute);
            source.EndInit();
            source.Freeze();

            return Blur(source);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>对已经解码好的位图（如离屏渲染的预设封面）套用同一套模糊。</summary>
    public static BitmapSource? Create(BitmapSource source)
    {
        if (source == null) return null;
        try
        {
            return Blur(source);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? Blur(BitmapSource source)
    {
        try
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var width = converted.PixelWidth;
            var height = converted.PixelHeight;
            if (width < 8 || height < 8) return null;

            var stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            // 半径按小图宽度缩放；两轮横竖交替，得到看不到网格的平滑渐层。
            var radius = Math.Max(4, width / 24);
            pixels = Blur(pixels, width, height, radius, horizontal: true);
            pixels = Blur(pixels, width, height, radius, horizontal: false);
            pixels = Blur(pixels, width, height, radius * 2, horizontal: true);
            pixels = Blur(pixels, width, height, radius * 2, horizontal: false);

            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] Blur(byte[] src, int width, int height, int radius, bool horizontal)
    {
        var diameter = radius * 2 + 1;
        var dst = new byte[src.Length];

        if (horizontal)
        {
            for (var y = 0; y < height; y++)
            {
                var row = y * width * 4;
                long b = 0, g = 0, r = 0, a = 0;
                for (var x = -radius; x <= radius; x++)
                {
                    var i = Math.Clamp(x, 0, width - 1) * 4 + row;
                    b += src[i];
                    g += src[i + 1];
                    r += src[i + 2];
                    a += src[i + 3];
                }

                for (var x = 0; x < width; x++)
                {
                    var o = row + x * 4;
                    dst[o] = (byte)(b / diameter);
                    dst[o + 1] = (byte)(g / diameter);
                    dst[o + 2] = (byte)(r / diameter);
                    dst[o + 3] = (byte)(a / diameter);

                    var add = Math.Clamp(x + radius + 1, 0, width - 1) * 4 + row;
                    var sub = Math.Clamp(x - radius, 0, width - 1) * 4 + row;
                    b += src[add] - src[sub];
                    g += src[add + 1] - src[sub + 1];
                    r += src[add + 2] - src[sub + 2];
                    a += src[add + 3] - src[sub + 3];
                }
            }
        }
        else
        {
            var stride = width * 4;
            for (var x = 0; x < width; x++)
            {
                var col = x * 4;
                long b = 0, g = 0, r = 0, a = 0;
                for (var y = -radius; y <= radius; y++)
                {
                    var i = Math.Clamp(y, 0, height - 1) * stride + col;
                    b += src[i];
                    g += src[i + 1];
                    r += src[i + 2];
                    a += src[i + 3];
                }

                for (var y = 0; y < height; y++)
                {
                    var o = y * stride + col;
                    dst[o] = (byte)(b / diameter);
                    dst[o + 1] = (byte)(g / diameter);
                    dst[o + 2] = (byte)(r / diameter);
                    dst[o + 3] = (byte)(a / diameter);

                    var add = Math.Clamp(y + radius + 1, 0, height - 1) * stride + col;
                    var sub = Math.Clamp(y - radius, 0, height - 1) * stride + col;
                    b += src[add] - src[sub];
                    g += src[add + 1] - src[sub + 1];
                    r += src[add + 2] - src[sub + 2];
                    a += src[add + 3] - src[sub + 3];
                }
            }
        }

        return dst;
    }
}
