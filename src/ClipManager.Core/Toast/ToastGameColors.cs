namespace ClipManager.Core.Toast;

/// <summary>
/// Hintergrund in den Farben des Spiels: das Icon, so unscharf gerechnet, dass nur noch seine Farben übrig sind (Kev, 31.12.2026,
/// Vorschau https://claude.ai/artifact/QRB7xu5464Gobf9BXXT9ht). Wird einmal gerechnet und danach nur noch gezeichnet.
/// </summary>
public sealed class ToastGameColors : IDisposable
{
    /// <summary>Unschärfe als Anteil der Icon-Breite. Kev hat 15, 30 und 60 % weniger verglichen und ist hierbei geblieben.</summary>
    internal const double Blur = 0.14;

    /// <summary>Heller wird der Hintergrund nie, sonst kann man weiße Schrift darauf nicht lesen.</summary>
    internal const double Brightest = 0.44;

    internal const int Width = 96, Height = 48;

    /// <summary>Das Bild ist so viel höher als das Banner; oben und unten steht es über.</summary>
    internal const double Overlap = 1.8;

    private const int Side = 32;

    private ToastGameColors(ToastImage image, uint bright) => (Image, Bright) = (image, bright);

    public ToastImage Image { get; }

    /// <summary>Kräftigste Farbe des Icons, hell (für Streifen und Kante).</summary>
    public uint Bright { get; }

    public static ToastGameColors From(ToastImage icon)
    {
        using var canvas = new ToastCanvas(Side, Side);
        canvas.Image(icon, Side / 2.0, Side / 2.0, Side);
        canvas.Flush();
        var pixels = new byte[Side * Side * 4];
        System.Runtime.InteropServices.Marshal.Copy(canvas.Pixels, pixels, 0, pixels.Length);
        var (image, bright) = Compute(pixels, Side);
        return new ToastGameColors(new ToastImage(image, Width, Height), bright);
    }

    /// <param name="icon">Pixel B, G, R, A mit vormultiplizierter Deckkraft: Durchsichtiges zählt dadurch von selbst nicht mit.</param>
    internal static (byte[] Pixels, uint Bright) Compute(byte[] icon, int side)
    {
        // Bunte Stellen zählen mehr, sonst wird aus einem Icon mit viel Schwarz oder Weiß nur Grau
        var source = new double[side * side * 4];
        for (var i = 0; i < side * side; i++)
        {
            var (b, g, r, a) = (icon[i * 4], icon[i * 4 + 1], icon[i * 4 + 2], icon[i * 4 + 3]);
            var weight = 0.25 + (Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r))) / 255.0;
            (source[i * 4], source[i * 4 + 1], source[i * 4 + 2], source[i * 4 + 3]) = (b * weight, g * weight, r * weight, a / 255.0 * weight);
        }

        // Erst waagerecht, dann senkrecht weichzeichnen
        var rows = new double[Width * side * 4];
        for (var x = 0; x < Width; x++)
        for (var q = 0; q < side; q++)
        {
            var near = Near((x + 0.5) / Width, (q + 0.5) / side);
            for (var y = 0; y < side; y++)
            for (var k = 0; k < 4; k++)
            {
                rows[(y * Width + x) * 4 + k] += source[(y * side + q) * 4 + k] * near;
            }
        }

        var result = new byte[Width * Height * 4];
        var (bright, most) = (new[] { 255.0, 255, 255 }, -1.0);
        var color = new double[4];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            Array.Clear(color);
            for (var q = 0; q < side; q++)
            {
                var near = Near((y + 0.5) / Height, (q + 0.5) / side);
                for (var k = 0; k < 4; k++)
                {
                    color[k] += rows[(q * Width + x) * 4 + k] * near;
                }
            }

            // Kräftiger, dann Helligkeit in den lesbaren Bereich holen
            var sum = Math.Max(color[3], 1e-300);
            var gray = (color[0] + color[1] + color[2]) / 3 / sum;
            for (var k = 0; k < 3; k++)
            {
                color[k] = Math.Clamp(gray + (color[k] / sum - gray) * 1.45, 0, 255);
            }

            var light = (0.114 * color[0] + 0.587 * color[1] + 0.299 * color[2]) / 255;
            if (light < 0.02)
            {
                // Schwarzes Icon: dunkles Grau statt einem Loch
                color[0] = color[1] = color[2] = 255 * 0.02;
                light = 0.02;
            }

            var want = Math.Clamp(light, Brightest * 0.42, Brightest);
            for (var k = 0; k < 3; k++)
            {
                color[k] = Math.Clamp(color[k] * want / light, 0, 255);
            }

            var colorful = Math.Max(color[0], Math.Max(color[1], color[2])) - Math.Min(color[0], Math.Min(color[1], color[2]));
            if (colorful > most)
            {
                (most, bright) = (colorful, [color[0], color[1], color[2]]);
            }

            // Oben ein Hauch heller, unten dunkler, gerechnet auf die Höhe des Banners
            var v = (y + 0.5) / Height * Overlap - (Overlap - 1) / 2;
            var (shine, shade) = (0.16 * Math.Clamp(1 - v / 0.25, 0, 1), 0.18 * Math.Clamp((v - 0.25) / 0.75, 0, 1));
            for (var k = 0; k < 3; k++)
            {
                result[(y * Width + x) * 4 + k] = (byte)Math.Round((color[k] + (255 - color[k]) * shine) * (1 - shade));
            }

            result[(y * Width + x) * 4 + 3] = 255;
        }

        var up = 255 / Math.Max(1, bright.Max());
        uint Part(int k) => (uint)Math.Round(Math.Clamp(bright[k] * up * 0.9 + 24, 0, 255));
        return (result, 0xFF000000 | Part(2) << 16 | Part(1) << 8 | Part(0));
    }

    private static double Near(double a, double b) => Math.Exp(-(a - b) * (a - b) / (2 * Blur * Blur));

    public void Dispose() => Image.Dispose();
}
