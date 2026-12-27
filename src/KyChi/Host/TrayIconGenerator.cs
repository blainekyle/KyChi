using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace KyChi.Host;

public static class TrayIconGenerator
{
    private const string EmbeddedColorIconResource = "KyChi.Assets.kychi.ico";
    private const string EmbeddedMonoIconResource = "KyChi.Assets.kychi-mono.ico";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateWindowIcon()
    {
        using var stream = typeof(TrayIconGenerator).Assembly.GetManifestResourceStream(EmbeddedColorIconResource);
        if (stream is not null)
        {
            return new Icon(stream);
        }

        return CreateBrandIcon(streamingActive: true);
    }

    public static Icon CreateBrandIcon(bool streamingActive = false)
    {
        var resourceName = streamingActive ? EmbeddedColorIconResource : EmbeddedMonoIconResource;
        using var stream = typeof(TrayIconGenerator).Assembly.GetManifestResourceStream(resourceName)
            ?? typeof(TrayIconGenerator).Assembly.GetManifestResourceStream(EmbeddedColorIconResource);

        if (stream is not null)
        {
            using var baseIcon = new Icon(stream, new Size(32, 32));
            if (!streamingActive)
            {
                return (Icon)baseIcon.Clone();
            }

            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);
                g.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));

                // Live emerald indicator dot in bottom-right corner when a stream is active
                using var haloBrush = new SolidBrush(Color.FromArgb(245, 8, 11, 18));
                using var dotBrush = new SolidBrush(Color.FromArgb(255, 16, 185, 129));
                g.FillEllipse(haloBrush, 20, 20, 12, 12);
                g.FillEllipse(dotBrush, 22, 22, 8, 8);
            }

            return CloneBitmapToIcon(bmp);
        }

        using var fallback = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(fallback))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(51, 51, 51));
            using var pen = new Pen(Color.FromArgb(241, 242, 242), 2.5f);
            g.DrawRectangle(pen, 2, 2, 27, 27);
        }
        return CloneBitmapToIcon(fallback);
    }

    private static Icon CloneBitmapToIcon(Bitmap bmp)
    {
        var hIcon = bmp.GetHicon();
        try
        {
            using var wrapped = Icon.FromHandle(hIcon);
            return (Icon)wrapped.Clone();
        }
        finally
        {
            _ = DestroyIcon(hIcon);
        }
    }
}
