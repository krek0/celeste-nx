using System.Buffers.Binary;
using SkiaSharp;

namespace CelesteNX.App;

/// <summary>Puts the icon and the name that the console shows at the end of the program.</summary>
internal static class Nro {
    public static byte[] Finish(byte[] program, byte[] title, byte[] icon) {
        int size = BinaryPrimitives.ReadInt32LittleEndian(program.AsSpan(0x18));
        const int header = 56;
        var result = new byte[size + header + icon.Length + title.Length];
        program.AsSpan(0, size).CopyTo(result);
        Span<byte> end = result.AsSpan(size);
        "ASET"u8.CopyTo(end);
        long at = header;
        void Part(Span<byte> all, int place, byte[] data) {
            BinaryPrimitives.WriteInt64LittleEndian(all[place..], at);
            BinaryPrimitives.WriteInt64LittleEndian(all[(place + 8)..], data.Length);
            data.CopyTo(all[(int) at..]);
            at += data.Length;
        }
        Part(end, 8, icon);
        Part(end, 24, title);
        Part(end, 40, []); // no files inside
        return result;
    }

    /// <summary>The kind of image that the console wants for an icon.</summary>
    public static byte[] Jpeg(Picture picture) {
        using SKImage image = SKImage.FromPixelCopy(new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque), picture.Pixels);
        return image.Encode(SKEncodedImageFormat.Jpeg, 92).ToArray();
    }

    /// <summary>Draws bold red MANAGER text above the logo on a 256x256 JPEG icon.</summary>
    public static byte[] ManagerIcon(byte[] baseIcon) {
        using SKImage? src = SKImage.FromEncodedData(baseIcon);
        if (src == null) return baseIcon;
        using var surface = SKSurface.Create(new SKImageInfo(256, 256, SKColorType.Rgba8888, SKAlphaType.Premul));
        SKCanvas canvas = surface.Canvas;
        canvas.DrawImage(src, new SKRect(0, 0, 256, 256), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        using var typeface = SKTypeface.FromFamilyName("DejaVu Sans", SKFontStyle.Bold)
                          ?? SKTypeface.FromFamilyName("Liberation Sans", SKFontStyle.Bold)
                          ?? SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold)
                          ?? SKTypeface.Default;
        using var font = new SKFont(typeface, 36);
        const string label = "MANAGER";
        float tw = font.MeasureText(label);
        float tx = (256f - tw) * 0.5f;
        float ty = 198f;

        using var outline = new SKPaint {
            Color = new SKColor(20, 10, 28),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 7f,
            StrokeJoin = SKStrokeJoin.Round
        };
        using var fill = new SKPaint {
            Color = new SKColor(235, 38, 52),
            IsAntialias = true,
            Style = SKPaintStyle.Fill
        };
        canvas.DrawText(label, tx, ty, SKTextAlign.Left, font, outline);
        canvas.DrawText(label, tx, ty, SKTextAlign.Left, font, fill);

        using SKImage snap = surface.Snapshot();
        return snap.Encode(SKEncodedImageFormat.Jpeg, 92).ToArray();
    }
}
