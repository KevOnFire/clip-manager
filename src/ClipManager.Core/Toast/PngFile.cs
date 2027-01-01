using System.Buffers.Binary;
using System.IO.Compression;

namespace ClipManager.Core.Toast;

/// <summary>Schreibt rohe Pixel als PNG, damit das Mini-Programm ein Icon ablegen kann, ohne eine Bild-Bibliothek mitzubringen.</summary>
public static class PngFile
{
    /// <param name="bgra">Blau, Grün, Rot, Deckkraft je Punkt, ohne Lücken zwischen den Zeilen.</param>
    public static byte[] Encode(byte[] bgra, int width, int height)
    {
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), height);
        (head[8], head[9]) = (8, 6); // 8 Bit, Farbe mit Deckkraft

        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var line = new byte[1 + width * 4]; // vorne die Art der Zeile, 0 = unverändert
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var (from, to) = ((y * width + x) * 4, 1 + x * 4);
                    (line[to], line[to + 1], line[to + 2], line[to + 3]) = (bgra[from + 2], bgra[from + 1], bgra[from], bgra[from + 3]);
                }

                zip.Write(line);
            }
        }

        using var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR"u8, head);
        Chunk(file, "IDAT"u8, packed.ToArray());
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    private static void Chunk(Stream file, ReadOnlySpan<byte> name, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(name);
        file.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(uint.MaxValue, name), data));
        file.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        return crc;
    }
}
