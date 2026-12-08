using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace LiteWebApp.Shared.Services;

/// <summary>
/// Builds crisp multi-size Windows .ico files (PNG-encoded frames for 256/64/48/32/16)
/// and generates clean fallback monogram icons when a website has no raster favicon.
/// </summary>
public static class IconBuilder
{
    private static readonly int[] IconSizes = [256, 64, 48, 32, 16];

    private static readonly Color[] AccentPalette =
    [
        Color.FromArgb(255, 0, 120, 212),   // Fluent Blue
        Color.FromArgb(255, 16, 124, 16),   // Emerald
        Color.FromArgb(255, 135, 100, 184), // Iris Purple
        Color.FromArgb(255, 0, 130, 114),   // Teal
        Color.FromArgb(255, 209, 52, 56),   // Coral Red
        Color.FromArgb(255, 202, 80, 16),   // Warm Orange
        Color.FromArgb(255, 74, 84, 89),    // Slate
    ];

    public static string SaveIconFromBytesOrFallback(byte[]? imageBytes, string appId, string displayName)
    {
        AppPaths.EnsureDirectories();
        var icoPath = Path.Combine(AppPaths.IconsDir, $"{appId}.ico");
        var pngPath = Path.Combine(AppPaths.IconsDir, $"{appId}.png");

        using var sourceBitmap = TryDecodeBitmap(imageBytes) ?? GenerateMonogramBitmap(displayName);
        SaveAsMultiSizeIco(sourceBitmap, icoPath);

        using var preview = ResizeBitmap(sourceBitmap, 128);
        preview.Save(pngPath, ImageFormat.Png);

        return icoPath;
    }

    public static bool TrySaveCustomIcon(byte[] imageBytes, string fileBaseName, out string icoPath)
    {
        AppPaths.EnsureDirectories();
        icoPath = Path.Combine(AppPaths.IconsDir, $"{fileBaseName}.ico");
        var pngPath = Path.Combine(AppPaths.IconsDir, $"{fileBaseName}.png");

        using var sourceBitmap = TryDecodeBitmap(imageBytes);
        if (sourceBitmap is null)
        {
            icoPath = string.Empty;
            return false;
        }

        SaveAsMultiSizeIco(sourceBitmap, icoPath);

        using var preview = ResizeBitmap(sourceBitmap, 128);
        preview.Save(pngPath, ImageFormat.Png);
        return true;
    }

    public static string GetPreviewPngPath(string icoPath)
    {
        if (string.IsNullOrWhiteSpace(icoPath))
        {
            return string.Empty;
        }
        var png = Path.ChangeExtension(icoPath, ".png");
        return File.Exists(png) ? png : icoPath;
    }

    private static Bitmap? TryDecodeBitmap(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 16)
        {
            return null;
        }

        // Handle .ico explicitly by extracting largest frame
        if (bytes.Length >= 6 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0)
        {
            try
            {
                using var ms = new MemoryStream(bytes);
                using var icon = new Icon(ms, 256, 256);
                return icon.ToBitmap();
            }
            catch
            {
                // Fall through to standard Image decoder
            }
        }

        try
        {
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms, useEmbeddedColorManagement: true, validateImageData: true);
            return new Bitmap(img);
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap GenerateMonogramBitmap(string displayName)
    {
        const int size = 256;
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var trimmed = string.IsNullOrWhiteSpace(displayName) ? "W" : displayName.Trim();
        var letter = trimmed[..1].ToUpperInvariant();
        var hash = Math.Abs(trimmed.GetHashCode(StringComparison.OrdinalIgnoreCase));
        var accent = AccentPalette[hash % AccentPalette.Length];

        using var path = CreateRoundedRect(new Rectangle(12, 12, size - 24, size - 24), 48);
        using var bgBrush = new LinearGradientBrush(
            new Point(0, 0),
            new Point(size, size),
            ControlPaintLight(accent, 0.14f),
            accent);
        g.FillPath(bgBrush, path);

        using var font = new Font("Segoe UI Semibold", 118, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(letter, font, textBrush, new RectangleF(0, 4, size, size), sf);

        return bmp;
    }

    private static Color ControlPaintLight(Color c, float factor)
    {
        int r = Math.Min(255, (int)(c.R + (255 - c.R) * factor));
        int g = Math.Min(255, (int)(c.G + (255 - c.G) * factor));
        int b = Math.Min(255, (int)(c.B + (255 - c.B) * factor));
        return Color.FromArgb(255, r, g, b);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Bitmap ResizeBitmap(Bitmap source, int size)
    {
        var dest = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dest);
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        // Preserve aspect ratio centered inside square canvas
        float ratio = Math.Min((float)size / source.Width, (float)size / source.Height);
        int drawW = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int drawH = Math.Max(1, (int)Math.Round(source.Height * ratio));
        int x = (size - drawW) / 2;
        int y = (size - drawH) / 2;

        g.DrawImage(source, x, y, drawW, drawH);
        return dest;
    }

    private static void SaveAsMultiSizeIco(Bitmap source, string outputPath)
    {
        var pngFrames = new List<(int Size, byte[] Bytes)>(IconSizes.Length);
        foreach (var s in IconSizes)
        {
            using var resized = ResizeBitmap(source, s);
            using var ms = new MemoryStream();
            resized.Save(ms, ImageFormat.Png);
            pngFrames.Add((s, ms.ToArray()));
        }

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        // ICONDIR header
        bw.Write((ushort)0);                  // Reserved
        bw.Write((ushort)1);                  // Type: 1 = ICO
        bw.Write((ushort)pngFrames.Count);    // Image count

        int offset = 6 + (16 * pngFrames.Count);
        foreach (var (size, data) in pngFrames)
        {
            byte dim = size >= 256 ? (byte)0 : (byte)size;
            bw.Write(dim);                    // Width (0 means 256)
            bw.Write(dim);                    // Height (0 means 256)
            bw.Write((byte)0);                // Color palette
            bw.Write((byte)0);                // Reserved
            bw.Write((ushort)1);              // Color planes
            bw.Write((ushort)32);             // Bits per pixel
            bw.Write((uint)data.Length);      // Byte size
            bw.Write((uint)offset);           // Data offset
            offset += data.Length;
        }

        foreach (var (_, data) in pngFrames)
        {
            bw.Write(data);
        }
    }
}
