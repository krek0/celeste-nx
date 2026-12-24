using System.Buffers.Binary;

namespace CelesteNX.App;

/// <summary>A small RGBA image, with the few operations the loading screen needs.</summary>
internal sealed class Picture(int width, int height) {
    public readonly int Width = width, Height = height;
    public readonly byte[] Pixels = new byte[width * height * 4];

    /// <summary>The format of the images of the game: runs of one colour.</summary>
    public static Picture Read(byte[] data) {
        var picture = new Picture(BinaryPrimitives.ReadInt32LittleEndian(data), BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)));
        bool transparent = data[8] != 0;
        byte[] to = picture.Pixels;
        for (int from = 9, at = 0; at < to.Length;) {
            int run = data[from];
            byte alpha = transparent ? data[from + 1] : (byte) 255;
            int color = from + (transparent ? 2 : 1);
            from = color + (alpha > 0 ? 3 : 0);
            for (; run > 0 && at < to.Length; run--, at += 4) {
                if (alpha == 0) continue;
                to[at] = data[color + 2]; to[at + 1] = data[color + 1]; to[at + 2] = data[color]; to[at + 3] = alpha;
            }
        }
        return picture;
    }

    public Picture Crop(int x, int y, int width, int height) {
        var result = new Picture(width, height);
        for (int row = Math.Max(0, -y); row < height && y + row < Height; row++) {
            int left = Math.Max(0, -x), length = Math.Min(width, Width - x) - left;
            if (length > 0) Pixels.AsSpan(((y + row) * Width + x + left) * 4, length * 4).CopyTo(result.Pixels.AsSpan((row * width + left) * 4));
        }
        return result;
    }

    public Picture Mirror() {
        var result = new Picture(Width, Height);
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) Pixels.AsSpan((y * Width + x) * 4, 4).CopyTo(result.Pixels.AsSpan((y * Width + Width - 1 - x) * 4));
        return result;
    }

    public Picture Fit(int width) => Resize(width, (int) Math.Round(Height * (double) width / Width));

    /// <summary>Lanczos, on colours that are multiplied by their opacity.</summary>
    public Picture Resize(int width, int height) {
        var source = new float[Pixels.Length];
        for (int i = 0; i < source.Length; i += 4) {
            float alpha = Pixels[i + 3];
            for (int k = 0; k < 3; k++) source[i + k] = Pixels[i + k] * alpha / 255;
            source[i + 3] = alpha;
        }
        var wide = new float[width * Height * 4];
        foreach (var (to, first, weights) in Weights(Width, width))
            for (int y = 0; y < Height; y++) Sum(source, (y * Width + first) * 4, 4, weights, wide, (y * width + to) * 4);
        var all = new float[width * height * 4];
        foreach (var (to, first, weights) in Weights(Height, height))
            for (int x = 0; x < width; x++) Sum(wide, (first * width + x) * 4, width * 4, weights, all, (to * width + x) * 4);
        var result = new Picture(width, height);
        for (int i = 0; i < all.Length; i += 4) {
            float alpha = Math.Clamp(all[i + 3], 0, 255);
            for (int k = 0; k < 3; k++) result.Pixels[i + k] = alpha < 0.5f ? (byte) 0 : (byte) Math.Clamp(all[i + k] * 255 / alpha + 0.5f, 0, 255);
            result.Pixels[i + 3] = (byte) (alpha + 0.5f);
        }
        return result;
    }

    private static void Sum(float[] from, int at, int step, float[] weights, float[] to, int target) {
        float r = 0, g = 0, b = 0, a = 0;
        foreach (float weight in weights) {
            r += from[at] * weight; g += from[at + 1] * weight; b += from[at + 2] * weight; a += from[at + 3] * weight;
            at += step;
        }
        to[target] = r; to[target + 1] = g; to[target + 2] = b; to[target + 3] = a;
    }

    private static IEnumerable<(int To, int First, float[] Weights)> Weights(int from, int to) {
        double scale = (double) from / to, wider = Math.Max(1, scale), reach = 3 * wider;
        for (int i = 0; i < to; i++) {
            double center = (i + 0.5) * scale;
            int first = Math.Max(0, (int) (center - reach + 0.5)), last = Math.Min(from, (int) (center + reach + 0.5));
            var weights = new double[last - first];
            for (int k = 0; k < weights.Length; k++) {
                double x = (first + k - center + 0.5) / wider;
                weights[k] = Math.Abs(x) < 3 ? Sinc(x) * Sinc(x / 3) : 0;
            }
            double total = weights.Sum();
            yield return (i, first, weights.Select(w => (float) (w / total)).ToArray());
        }
    }
    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(x * Math.PI) / (x * Math.PI);

    public void Put(Picture other, int left, int top) {
        for (int y = Math.Max(0, -top); y < other.Height && top + y < Height; y++)
            for (int x = Math.Max(0, -left); x < other.Width && left + x < Width; x++) {
                Span<byte> to = Pixels.AsSpan(((top + y) * Width + left + x) * 4, 4), from = other.Pixels.AsSpan((y * other.Width + x) * 4, 4);
                if (from[3] == 0) continue;
                double over = from[3] / 255.0, under = to[3] / 255.0 * (1 - over), sum = over + under;
                for (int k = 0; k < 3; k++) to[k] = (byte) Math.Round((from[k] * over + to[k] * under) / sum);
                to[3] = (byte) Math.Round(sum * 255);
            }
    }
}
