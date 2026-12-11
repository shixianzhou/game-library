using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameLibrary.Services;

/// <summary>
/// 给无边框面板做「磨砂玻璃」：抓取屏幕上面板那块画面，缩到很小的尺寸后做一次均值模糊，
/// 再作为面板底纹铺上去，最后压一层半透明深色。
/// 只有面板内部是模糊的，背后的主窗口保持清晰、仅被遮罩压暗。
/// </summary>
public static class FrostedPanel
{
    private const uint SrcCopy = 0x00CC0020;
    private const uint CaptureBlt = 0x40000000;

    /// <summary>
    /// 全局：是否启用磨砂玻璃。关闭模糊封面背景时置 false，面板改用不透明纯色填充（与纯色主窗口协调）。
    /// 由 MainWindow.ApplyBackgroundSettings 按 BlurredBackdrop 同步。
    /// </summary>
    public static bool GlassEnabled { get; set; } = true;

    private static readonly Color SolidPanelColor = Color.FromRgb(0x10, 0x10, 0x14);

    /// <summary>
    /// 把 <paramref name="panel"/> 的背景换成磨砂底纹；关闭磨砂时用纯色填充。
    /// 取不到画面时保持原样（调用方应有实色兜底）。
    /// </summary>
    public static void Apply(Window dialog, FrameworkElement panel, double cornerRadius, byte tintAlpha, Color? tint = null, double scrimOpacity = 0)
    {
        if (!GlassEnabled)
        {
            panel.SetCurrentValue(PanelBackgroundProperty(panel), new SolidColorBrush(SolidPanelColor));
            return;
        }

        try
        {
            if (dialog.Owner is null) return;

            panel.UpdateLayout();
            var width = panel.ActualWidth;
            var height = panel.ActualHeight;
            if (width < 8 || height < 8) return;

            var dpi = VisualTreeHelper.GetDpi(panel);
            var scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            var scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

            // 直接抓屏幕像素：比 RenderTargetBitmap 渲染宿主视觉树便宜得多，
            // 也不会触发主窗口重绘（那一步会让弹窗出现的瞬间闪一下）。
            var origin = panel.PointToScreen(new Point(0, 0));
            var pixelWidth = Math.Max(1, (int)Math.Round(width * scaleX));
            var pixelHeight = Math.Max(1, (int)Math.Round(height * scaleY));

            var capture = CaptureScreen((int)Math.Round(origin.X), (int)Math.Round(origin.Y), pixelWidth, pixelHeight);
            if (capture is null) return;

            var frosted = Soften(capture);

            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), cornerRadius, cornerRadius));
                dc.DrawRectangle(new ImageBrush(frosted) { Stretch = Stretch.Fill }, null, new Rect(0, 0, width, height));
                if (scrimOpacity > 0)
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Round(scrimOpacity * 255), 0x0B, 0x0D, 0x09)), null,
                        new Rect(0, 0, width, height));
                }
                var tintColor = tint ?? Color.FromRgb(0x17, 0x16, 0x14);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(tintAlpha, tintColor.R, tintColor.G, tintColor.B)), null,
                    new Rect(0, 0, width, height));
                dc.Pop();
            }

            panel.SetCurrentValue(PanelBackgroundProperty(panel), new DrawingBrush(drawing) { Stretch = Stretch.Fill });
        }
        catch
        {
            // 截不到画面就保持 XAML 里的实色底，不影响功能。
        }
    }

    /// <summary>
    /// 把面板内容裁成和面板一致的圆角：Border 只按圆角画自己的背景/描边，子元素（关闭按钮、
    /// 页脚底色、遮罩）仍会画成直角盖住圆角，所以这里给内容根节点加一个圆角裁剪。
    /// </summary>
    public static void ClipContent(FrameworkElement content, double cornerRadius)
    {
        void Apply()
        {
            var width = content.ActualWidth;
            var height = content.ActualHeight;
            if (width <= 0 || height <= 0) return;

            content.Clip = new RectangleGeometry(new Rect(0, 0, width, height), cornerRadius, cornerRadius);
        }

        content.SizeChanged += (_, _) => Apply();
        Apply();
    }

    private static BitmapSource? CaptureScreen(int x, int y, int width, int height)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        var memoryDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        var previous = IntPtr.Zero;

        try
        {
            previous = SelectObject(memoryDc, bitmap);
            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SrcCopy | CaptureBlt)) return null;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return converted;
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memoryDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>取出面板上用于背景的属性；Border 用 Border.Background，Panel 用 Panel.Background。</summary>
    private static DependencyProperty PanelBackgroundProperty(FrameworkElement panel)
    {
        return panel switch
        {
            System.Windows.Controls.Border => System.Windows.Controls.Border.BackgroundProperty,
            System.Windows.Controls.Panel => System.Windows.Controls.Panel.BackgroundProperty,
            System.Windows.Controls.Control => System.Windows.Controls.Control.BackgroundProperty,
            _ => System.Windows.Controls.Border.BackgroundProperty,
        };
    }

    /// <summary>缩到 40 像素以内再做一次 3x3 均值模糊，放大回来就是柔和的磨砂质感。</summary>
    private static BitmapSource Soften(BitmapSource source)
    {
        var scale = Math.Min(1.0, 40.0 / Math.Max(source.PixelWidth, source.PixelHeight));
        var small = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var converted = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);

        var width = converted.PixelWidth;
        var height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);

        var blurred = new byte[pixels.Length];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                int b = 0, g = 0, r = 0, a = 0, count = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if (ny < 0 || ny >= height) continue;
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx < 0 || nx >= width) continue;
                        var i = ny * stride + nx * 4;
                        b += pixels[i];
                        g += pixels[i + 1];
                        r += pixels[i + 2];
                        a += pixels[i + 3];
                        count++;
                    }
                }

                var o = y * stride + x * 4;
                blurred[o] = (byte)(b / count);
                blurred[o + 1] = (byte)(g / count);
                blurred[o + 2] = (byte)(r / count);
                blurred[o + 3] = (byte)(a / count);
            }
        }

        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, blurred, stride);
        result.Freeze();
        return result;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint rop);
}
