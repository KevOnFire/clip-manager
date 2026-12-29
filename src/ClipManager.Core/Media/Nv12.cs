using System.Runtime.CompilerServices;

namespace ClipManager.Core.Media;

/// <summary>
/// NV12 (Helligkeit voll, Farbe viertel so groß, BT.709, 16–235) in Bildpunkte fürs Fenster umrechnen. FFmpeg könnte das auch, muss dann
/// aber fast dreimal so viel zu uns herüberschieben und schaffte in Full HD oft keine 60 Bilder/s (unter Windows gemessen, 29.12.2026).
/// </summary>
public static unsafe class Nv12
{
    public static int Size(int width, int height) => width * height * 3 / 2;

    /// <summary>Breite und Höhe müssen gerade sein. <paramref name="target"/> = Bgr32, <paramref name="stride"/> Bytes pro Zeile.</summary>
    public static void ToBgr32(byte[] source, int width, int height, nint target, int stride)
    {
        if (source.Length < Size(width, height) || stride < width * 4 || ((width | height) & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(source));
        }

        const int Rows = 32;
        Parallel.For(0, (height + Rows - 1) / Rows, block =>
        {
            fixed (byte* s = source)
            {
                for (var y = block * Rows; y < Math.Min(height, (block + 1) * Rows); y++)
                {
                    Row(s + y * width, s + (height + y / 2) * width, (uint*)(target + (nint)y * stride), width);
                }
            }
        });
    }

    // Festkomma mit 13 Bit: 255/219 · Y, dazu die Farbanteile aus BT.709 mal 255/224
    private const int Shift = 13, Half = 1 << (Shift - 1);
    private const int Luma = 9539, RedV = 14686, GreenU = -1747, GreenV = -4366, BlueU = 17305;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Row(byte* luma, byte* chroma, uint* to, int width)
    {
        for (var x = 0; x < width; x += 2)
        {
            int u = chroma[x] - 128, v = chroma[x + 1] - 128;
            int r = RedV * v + Half, g = GreenU * u + GreenV * v + Half, b = BlueU * u + Half;
            var y0 = Luma * (luma[x] - 16);
            var y1 = Luma * (luma[x + 1] - 16);
            to[x] = Pixel(y0 + r, y0 + g, y0 + b);
            to[x + 1] = Pixel(y1 + r, y1 + g, y1 + b);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Pixel(int r, int g, int b) =>
        0xFF000000 | (uint)Math.Clamp(r >> Shift, 0, 255) << 16 | (uint)Math.Clamp(g >> Shift, 0, 255) << 8 | (uint)Math.Clamp(b >> Shift, 0, 255);
}
