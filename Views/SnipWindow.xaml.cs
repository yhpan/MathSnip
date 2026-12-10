using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace MathSnip.Views;

public partial class SnipWindow : Window
{
    private readonly Bitmap _screenBitmap;
    private readonly System.Drawing.Rectangle _virtualBounds;
    private System.Windows.Point _startPoint;
    private bool _isDragging;

    public byte[]? CapturedPngBytes { get; private set; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private static readonly IntPtr HwndTopmost = new(-1);

    public SnipWindow()
    {
        InitializeComponent();

        _virtualBounds = System.Windows.Forms.SystemInformation.VirtualScreen;
        _screenBitmap = CaptureVirtualScreen(_virtualBounds);
        ScreenImage.Source = ToBitmapSource(_screenBitmap);

        Loaded += (_, _) =>
        {
            FullScreenGeometry.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            SelectionCutoutGeometry.Rect = Rect.Empty;
            Activate();
            Focus();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(
                hwnd,
                HwndTopmost,
                _virtualBounds.Left,
                _virtualBounds.Top,
                _virtualBounds.Width,
                _virtualBounds.Height,
                0x0040); // SWP_SHOWWINDOW
        };
    }

    private static Bitmap CaptureVirtualScreen(System.Drawing.Rectangle bounds)
    {
        var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        return bmp;
    }

    private static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        var hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    private void RootGrid_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(RootGrid);
        _isDragging = true;
        HintBanner.Visibility = Visibility.Collapsed;
        RootGrid.CaptureMouse();
        UpdateSelectionVisual(_startPoint, _startPoint);
    }

    private void RootGrid_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        UpdateSelectionVisual(_startPoint, e.GetPosition(RootGrid));
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        RootGrid.ReleaseMouseCapture();

        var endPoint = e.GetPosition(RootGrid);
        var rect = MakeRect(_startPoint, endPoint);

        double scaleX = _screenBitmap.Width / Math.Max(1.0, ActualWidth);
        double scaleY = _screenBitmap.Height / Math.Max(1.0, ActualHeight);

        int px = Math.Clamp((int)Math.Round(rect.X * scaleX), 0, _screenBitmap.Width - 1);
        int py = Math.Clamp((int)Math.Round(rect.Y * scaleY), 0, _screenBitmap.Height - 1);
        int pw = Math.Clamp((int)Math.Round(rect.Width * scaleX), 0, _screenBitmap.Width - px);
        int ph = Math.Clamp((int)Math.Round(rect.Height * scaleY), 0, _screenBitmap.Height - py);

        if (pw < 8 || ph < 8)
        {
            DialogResult = false;
            Close();
            return;
        }

        using var cropped = _screenBitmap.Clone(new System.Drawing.Rectangle(px, py, pw, ph), PixelFormat.Format24bppRgb);
        using var ms = new MemoryStream();
        cropped.Save(ms, ImageFormat.Png);
        CapturedPngBytes = ms.ToArray();

        DialogResult = true;
        Close();
    }

    private void UpdateSelectionVisual(System.Windows.Point p1, System.Windows.Point p2)
    {
        var rect = MakeRect(p1, p2);
        SelectionCutoutGeometry.Rect = rect;

        if (rect.Width < 2 || rect.Height < 2)
        {
            SelectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            return;
        }

        SelectionBorder.Visibility = Visibility.Visible;
        Canvas.SetLeft(SelectionBorder, rect.X);
        Canvas.SetTop(SelectionBorder, rect.Y);
        SelectionBorder.Width = rect.Width;
        SelectionBorder.Height = rect.Height;

        double scaleX = _screenBitmap.Width / Math.Max(1.0, ActualWidth);
        double scaleY = _screenBitmap.Height / Math.Max(1.0, ActualHeight);
        int pw = (int)Math.Round(rect.Width * scaleX);
        int ph = (int)Math.Round(rect.Height * scaleY);

        SizeText.Text = $"{pw} × {ph} px";
        SizeBadge.Visibility = Visibility.Visible;
        Canvas.SetLeft(SizeBadge, rect.X);
        Canvas.SetTop(SizeBadge, rect.Y >= 30 ? rect.Y - 28 : rect.Bottom + 6);
    }

    private static Rect MakeRect(System.Windows.Point p1, System.Windows.Point p2)
    {
        double x = Math.Min(p1.X, p2.X);
        double y = Math.Min(p1.Y, p2.Y);
        double w = Math.Abs(p1.X - p2.X);
        double h = Math.Abs(p1.Y - p2.Y);
        return new Rect(x, y, w, h);
    }

    protected override void OnClosed(EventArgs e)
    {
        _screenBitmap.Dispose();
        base.OnClosed(e);
    }
}
