using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GameLibrary.Services;

/// <summary>
/// 弹窗外壳的统一实现：把窗口铺满宿主、加一层半透明黑色遮罩、面板居中淡入。
/// 所有模态弹窗共用这一套，保证遮罩/描边/无阴影的观感一致。
/// </summary>
public static class DialogChrome
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WindowRect rect);

    /// <summary>
    /// 让弹窗窗口正好铺满宿主窗口在屏幕上的实际范围。
    /// 最大化时宿主会超出工作区几个像素，用句柄矩形再按 DPI 换算，避免漏掉边缘。
    /// </summary>
    public static void FitToOwner(Window dialog, Window owner)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rect))
        {
            var dpi = VisualTreeHelper.GetDpi(owner);
            var scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
            var scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = rect.Left / scaleX;
            dialog.Top = rect.Top / scaleY;
            dialog.Width = Math.Max((rect.Right - rect.Left) / scaleX, 480);
            dialog.Height = Math.Max((rect.Bottom - rect.Top) / scaleY, 320);
            return;
        }

        dialog.Width = Math.Max(owner.ActualWidth, 480);
        dialog.Height = Math.Max(owner.ActualHeight, 320);
        dialog.Left = owner.Left;
        dialog.Top = owner.Top;
    }

    /// <summary>
    /// 遮罩与面板淡入。窗口本身不参与透明度动画，背景只是逐渐压暗，
    /// 不会出现整窗一闪的中间帧。遮罩颜色由各方 XAML 里的 Scrim 统一声明。
    /// </summary>
    public static void Reveal(Border scrim, FrameworkElement panel, TranslateTransform? panelOffset = null)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        scrim.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
        panel.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        if (panelOffset is not null)
        {
            panelOffset.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
        }
    }
}
