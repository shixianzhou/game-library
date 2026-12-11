using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameLibrary.Services;

namespace GameLibrary;

/// <summary>
/// 封面裁剪窗口：固定 16:9 取景框，拖动/缩放选好区域后导出 JPG。
/// </summary>
public partial class CoverCropDialog : Window
{
    private const double ViewWidth = 736;
    private const double ViewHeight = 414;
    private const int MaxOutputWidth = 1920;
    private const int JpegQuality = 90;

    private readonly BitmapSource? _source;
    private double _minScale = 1;
    private double _scale = 1;
    private double _zoom = 1;
    private double _offsetX;
    private double _offsetY;

    private bool _dragging;
    private Point _dragStart;
    private double _dragOriginX;
    private double _dragOriginY;

    /// <summary>裁剪后的临时 JPG 路径；点击「使用原图」时为 null。</summary>
    public string? CroppedPath { get; private set; }

    /// <summary>用户选择直接使用原图。</summary>
    public bool UseOriginalImage { get; private set; }

    public CoverCropDialog(string imagePath)
    {
        InitializeComponent();
        _source = LoadBitmap(imagePath);

        if (_source == null)
        {
            SourceHint.Text = "无法读取这张图片，换一张试试。";
            CropButton.IsEnabled = false;
            ZoomSlider.IsEnabled = false;
            return;
        }

        SourceHint.Text = $"拖动调整位置，滚轮缩放；从 {_source.PixelWidth} × {_source.PixelHeight} 里裁出 16:9，导出 JPG。";
    }

    private static BitmapSource? LoadBitmap(string path)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 先铺满宿主并取景做磨砂，再淡入遮罩与面板；面板定位好之后抓屏才不会错位。
        DialogChrome.FitToOwner(this, Owner);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            FrostedPanel.Apply(this, Panel, 14, 0x3D, Color.FromRgb(0x14, 0x17, 0x10), 0.1);
            FrostedPanel.ClipContent(ContentGrid, 14);
            DialogChrome.Reveal(Scrim, Panel);
        }));

        if (_source == null) return;

        _minScale = Math.Max(ViewWidth / _source.PixelWidth, ViewHeight / _source.PixelHeight);
        _zoom = 1;
        ZoomSlider.Value = 100;
        ApplyZoom(anchorX: ViewWidth / 2, anchorY: ViewHeight / 2, keepAnchor: false);
    }

    private void ApplyZoom(double anchorX, double anchorY, bool keepAnchor)
    {
        if (_source == null) return;

        var nextScale = _minScale * _zoom;
        if (keepAnchor)
        {
            // 让光标下的像素在缩放前后保持不动。
            _offsetX = anchorX - (anchorX - _offsetX) * (nextScale / _scale);
            _offsetY = anchorY - (anchorY - _offsetY) * (nextScale / _scale);
        }

        _scale = nextScale;
        var width = _source.PixelWidth * _scale;
        var height = _source.PixelHeight * _scale;

        CropImage.Width = width;
        CropImage.Height = height;
        CropImage.Source = _source;

        if (!keepAnchor)
        {
            _offsetX = (ViewWidth - width) / 2;
            _offsetY = (ViewHeight - height) / 2;
        }

        ClampOffset(width, height);
        Canvas.SetLeft(CropImage, _offsetX);
        Canvas.SetTop(CropImage, _offsetY);
        ZoomLabel.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void ClampOffset(double width, double height)
    {
        _offsetX = width <= ViewWidth
            ? (ViewWidth - width) / 2
            : Math.Min(0, Math.Max(ViewWidth - width, _offsetX));
        _offsetY = height <= ViewHeight
            ? (ViewHeight - height) / 2
            : Math.Min(0, Math.Max(ViewHeight - height, _offsetY));
    }

    private void OnZoomSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _source == null) return;
        _zoom = Math.Max(1, e.NewValue / 100);
        ApplyZoom(ViewWidth / 2, ViewHeight / 2, keepAnchor: false);
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_source == null) return;

        var point = e.GetPosition(CropCanvas);
        var candidate = _zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12);
        candidate = Math.Clamp(candidate, 1, 4);
        if (Math.Abs(candidate - _zoom) < 0.001) return;

        _zoom = candidate;
        ZoomSlider.Value = Math.Round(_zoom * 100);
        ApplyZoom(point.X, point.Y, keepAnchor: true);
        e.Handled = true;
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_source == null) return;
        _dragging = true;
        _dragStart = e.GetPosition(CropCanvas);
        _dragOriginX = _offsetX;
        _dragOriginY = _offsetY;
        CropCanvas.CaptureMouse();
        CropCanvas.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        CropCanvas.ReleaseMouseCapture();
        CropCanvas.Cursor = Cursors.Arrow;
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _source == null) return;

        var point = e.GetPosition(CropCanvas);
        _offsetX = _dragOriginX + (point.X - _dragStart.X);
        _offsetY = _dragOriginY + (point.Y - _dragStart.Y);
        ClampOffset(_source.PixelWidth * _scale, _source.PixelHeight * _scale);
        Canvas.SetLeft(CropImage, _offsetX);
        Canvas.SetTop(CropImage, _offsetY);
    }

    private void OnCropClick(object sender, RoutedEventArgs e)
    {
        if (_source == null) return;

        var path = RenderCrop();
        if (path == null) return;

        CroppedPath = path;
        UseOriginalImage = false;
        DialogResult = true;
    }

    private string? RenderCrop()
    {
        try
        {
            // 取景框在源图里的像素区域。
            var cropWidth = ViewWidth / _scale;
            var cropHeight = ViewHeight / _scale;
            var cropX = -_offsetX / _scale;
            var cropY = -_offsetY / _scale;

            cropX = Math.Clamp(cropX, 0, Math.Max(0, _source!.PixelWidth - cropWidth));
            cropY = Math.Clamp(cropY, 0, Math.Max(0, _source.PixelHeight - cropHeight));

            // 16:9 输出，宽度限制在 1920 内，取 16 的倍数保证 9/16 是整数。
            var outWidth = Math.Min(MaxOutputWidth, (int)Math.Round(cropWidth));
            outWidth = Math.Max(16, outWidth / 16 * 16);
            var outHeight = outWidth * 9 / 16;

            var scaleToOutput = outWidth / cropWidth;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0F, 0x0F, 0x0D)), null,
                    new Rect(0, 0, outWidth, outHeight));
                dc.DrawImage(_source,
                    new Rect(-cropX * scaleToOutput, -cropY * scaleToOutput,
                        _source.PixelWidth * scaleToOutput, _source.PixelHeight * scaleToOutput));
            }

            var bitmap = new RenderTargetBitmap(outWidth, outHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();

            var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            // 临时文件放在数据目录里：应用可能运行在只读的临时目录环境（比如受限沙箱），
            // 数据目录本身一定是可写的，导入封面后由 AddGameDialog 删除。
            var tempDirectory = Path.Combine(AppPaths.DataDirectory, "crop-tmp");
            Directory.CreateDirectory(tempDirectory);
            var path = Path.Combine(tempDirectory, $"cover-crop-{Guid.NewGuid():N}.jpg");
            using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            return path;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "裁剪失败：" + ex.Message, "裁剪封面", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    private void OnUseOriginalClick(object sender, RoutedEventArgs e)
    {
        UseOriginalImage = true;
        CroppedPath = null;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OnCropClick(sender, e);
            e.Handled = true;
        }
    }
}
