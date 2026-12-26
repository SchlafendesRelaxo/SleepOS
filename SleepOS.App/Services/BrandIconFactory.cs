using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace SleepOS.App.Services;

public static class BrandIconFactory
{
    public static Icon CreateTrayIcon(int size = 32)
    {
        using var bitmap = RenderLogoBitmap(size);
        var hIcon = bitmap.GetHicon();
        try
        {
            using var transient = Icon.FromHandle(hIcon);
            return (Icon)transient.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public static BitmapSource CreateWindowIcon(int size = 64)
    {
        using var bitmap = RenderLogoBitmap(size);
        var hBitmap = bitmap.GetHbitmap();
        try
        {
            var source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(size, size));
            source.Freeze();
            return source;
        }
        finally
        {
            DeleteObject(hBitmap);
        }
    }

    private static Bitmap RenderLogoBitmap(int size)
    {
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        var rect = new RectangleF(1, 1, size - 2, size - 2);
        var radius = size * 0.28f;
        using var bgPath = CreateRoundedRect(rect, radius);
        using var bgBrush = new LinearGradientBrush(
            rect,
            Color.FromArgb(255, 0xA0, 0x20, 0xF0),
            Color.FromArgb(255, 0x3D, 0x10, 0x6E),
            LinearGradientMode.ForwardDiagonal);
        g.FillPath(bgBrush, bgPath);

        using var ringPen = new Pen(Color.FromArgb(110, 0xE2, 0xB8, 0xFF), Math.Max(1f, size * 0.04f));
        g.DrawPath(ringPen, bgPath);

        // Crescent moon
        using var moonPath = new GraphicsPath();
        moonPath.AddEllipse(size * 0.22f, size * 0.18f, size * 0.56f, size * 0.56f);
        using var moonRegion = new Region(moonPath);
        using var cutPath = new GraphicsPath();
        cutPath.AddEllipse(size * 0.36f, size * 0.14f, size * 0.50f, size * 0.50f);
        moonRegion.Exclude(cutPath);
        using var whiteBrush = new SolidBrush(Color.FromArgb(250, 246, 240, 255));
        g.FillRegion(whiteBrush, moonRegion);

        // Spark dot
        var sparkSize = size * 0.14f;
        using var sparkBrush = new SolidBrush(Color.FromArgb(255, 0xE5, 0xB3, 0xFF));
        g.FillEllipse(sparkBrush, size * 0.62f, size * 0.22f, sparkSize, sparkSize);

        return bitmap;
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        var d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
