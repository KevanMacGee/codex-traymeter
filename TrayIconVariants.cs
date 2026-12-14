using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CodexTraymeter;

internal sealed class TrayIconVariants : IDisposable
{
    private readonly Icon normal;
    private readonly Icon green;
    private readonly Icon yellow;
    private readonly Icon red;
    private readonly Icon warning;

    public TrayIconVariants(Icon normal)
    {
        this.normal = normal;
        green = Recolor(normal, Color.FromArgb(48, 184, 76));
        yellow = Recolor(normal, Color.FromArgb(255, 200, 0));
        red = Recolor(normal, Color.FromArgb(226, 56, 56));
        warning = CreateWarning();
    }

    public Icon Get(ResetIconColor color) => color switch
    {
        ResetIconColor.Green => green,
        ResetIconColor.Yellow => yellow,
        ResetIconColor.Red => red,
        ResetIconColor.Warning => warning,
        _ => normal
    };

    private static Icon CreateWarning()
    {
        using var bitmap = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var red = new SolidBrush(Color.FromArgb(218, 38, 46));
            graphics.FillEllipse(red, 0, 0, 32, 32);
            using var stem = new Pen(Color.White, 5.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.DrawLine(stem, 16, 8, 16, 17);
            graphics.FillEllipse(Brushes.White, 13, 22, 6, 6);
        }
        return ToIcon(bitmap);
    }

    private static Icon Recolor(Icon source, Color tint)
    {
        using Bitmap original = source.ToBitmap();
        using var colored = new Bitmap(original.Width, original.Height, PixelFormat.Format32bppArgb);

        for (int y = 0; y < original.Height; y++)
        for (int x = 0; x < original.Width; x++)
        {
            Color pixel = original.GetPixel(x, y);
            if (pixel.A == 0) continue;

            int luminance = (pixel.R * 2126 + pixel.G * 7152 + pixel.B * 722) / 10000;
            int shade = 64 + luminance * 191 / 255;
            int Scale(byte channel) => channel * shade / 255;
            colored.SetPixel(x, y, Color.FromArgb(pixel.A, Scale(tint.R), Scale(tint.G), Scale(tint.B)));
        }

        return ToIcon(colored);
    }

    private static Icon ToIcon(Bitmap bitmap)
    {
        IntPtr handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    public void Dispose()
    {
        warning.Dispose();
        red.Dispose();
        yellow.Dispose();
        green.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
