using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

/// <summary>
/// The files a seeded claim carries: a picture for a photo, a page for everything else. They are
/// made here, from nothing but a number the seed drew, so a seeded database holds files that open
/// and the repository holds no binaries.
/// </summary>
/// <remarks>
/// A picture is one of a dozen, chosen by the number, and each is drawn once however many claims
/// carry it. The demo seed has thousands of photos and takes no longer for them.
/// </remarks>
static class SeedFiles
{
    const int variants = 12;
    const int width = 480;
    const int height = 320;
    const int thumbWidth = 96;
    const int thumbHeight = 64;

    static readonly (byte[] Content, byte[] Thumbnail)?[] photos = new (byte[], byte[])?[variants];

    /// <summary>A photo and its thumbnail, both PNG.</summary>
    public static (byte[] Content, byte[] Thumbnail) Photo(int drawn)
    {
        var variant = drawn % variants;
        return photos[variant] ??= (Png(variant, width, height), Png(variant, thumbWidth, thumbHeight));
    }

    /// <summary>A one-page PDF saying what it stands in for.</summary>
    public static byte[] Paper(string title, string fileName)
    {
        string[] lines =
        [
            "BT /F1 22 Tf 72 760 Td (Brindle Mutual) Tj ET",
            $"BT /F1 15 Tf 72 724 Td ({Escaped(title)}) Tj ET",
            $"BT /F1 10 Tf 72 696 Td ({Escaped(fileName)}) Tj ET",
            "BT /F1 10 Tf 72 664 Td (Seeded for demonstration. Nothing in this file is about a real person.) Tj ET"
        ];
        var page = string.Join('\n', lines);
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {page.Length} >>\nstream\n{page}\nendstream"
        ];

        // Every character written is ASCII, so a position in the text is a position in the file,
        // which is what the table at the end of a PDF is made of.
        var builder = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(builder.Length);
            builder.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var table = builder.Length;
        builder.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            builder.Append($"{offset:0000000000} 00000 n \n");
        }

        builder.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    static string Escaped(string text) =>
        text
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);

    // A house under a sky, with a dark patch where the damage is. Which sky, which wall and where
    // the patch falls come from the variant. Drawn in fractions of the picture, so the thumbnail is
    // the same scene at another size.
    static (byte Red, byte Green, byte Blue) Pixel(int variant, double across, double down)
    {
        var dusk = variant % 3;
        var wall = variant / 3 % 2;
        var patchAcross = 0.36 + variant % 4 * 0.09;
        var patchDown = 0.42 + variant / 4 * 0.14;

        var fromPatchAcross = (across - patchAcross) / 0.085;
        var fromPatchDown = (down - patchDown) / 0.075;
        var fromPatch = fromPatchAcross * fromPatchAcross + fromPatchDown * fromPatchDown;

        var inWall = across is > 0.26 and < 0.74 && down is > 0.38 and < 0.82;
        var inRoof = down is > 0.16 and <= 0.38 && Math.Abs(across - 0.5) < (down - 0.16) / 0.22 * 0.29;
        var inDoor = across is > 0.46 and < 0.54 && down is > 0.62 and < 0.82;

        if ((inWall || inRoof) && fromPatch < 1)
        {
            // Darker towards its middle.
            var depth = (byte)(34 + fromPatch * 44);
            return (depth, (byte)(depth - 6), (byte)(depth - 10));
        }

        if (inDoor)
        {
            return (72, 52, 40);
        }

        if (inRoof)
        {
            return wall == 0 ? ((byte)124, (byte)62, (byte)50) : ((byte)74, (byte)82, (byte)96);
        }

        if (inWall)
        {
            return wall == 0 ? ((byte)226, (byte)214, (byte)194) : ((byte)198, (byte)150, (byte)118);
        }

        if (down >= 0.82)
        {
            var shade = (byte)(108 - (down - 0.82) * 180);
            return ((byte)(shade - 34), shade, (byte)(shade - 46));
        }

        // The sky, lighter towards the ground.
        var lift = down / 0.82;
        return dusk switch
        {
            0 => ((byte)(110 + lift * 90), (byte)(160 + lift * 60), (byte)(220 + lift * 20)),
            1 => ((byte)(150 + lift * 60), (byte)(158 + lift * 50), (byte)(170 + lift * 40)),
            _ => ((byte)(196 + lift * 50), (byte)(140 + lift * 70), (byte)(120 + lift * 60))
        };
    }

    static byte[] Png(int variant, int pictureWidth, int pictureHeight)
    {
        // Each row is written as the difference from the pixel to its left, which is what makes a
        // picture of flat colour and slow gradients a few kilobytes.
        var rows = new MemoryStream();
        using (var packed = new ZLibStream(rows, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var row = new byte[1 + pictureWidth * 3];
            for (var y = 0; y < pictureHeight; y++)
            {
                row[0] = 1;
                (byte Red, byte Green, byte Blue) left = (0, 0, 0);
                for (var x = 0; x < pictureWidth; x++)
                {
                    var pixel = Pixel(variant, (x + 0.5) / pictureWidth, (y + 0.5) / pictureHeight);
                    row[1 + x * 3] = (byte)(pixel.Red - left.Red);
                    row[2 + x * 3] = (byte)(pixel.Green - left.Green);
                    row[3 + x * 3] = (byte)(pixel.Blue - left.Blue);
                    left = pixel;
                }

                packed.Write(row);
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, pictureWidth);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), pictureHeight);

        // Eight bits a channel, red green blue, and nothing interlaced.
        header[8] = 8;
        header[9] = 2;

        var file = new MemoryStream();
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", rows.ToArray());
        Chunk(file, "IEND", []);
        return file.ToArray();
    }

    static void Chunk(Stream file, string kind, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);

        var name = Encoding.ASCII.GetBytes(kind);
        file.Write(name);
        file.Write(data);

        BinaryPrimitives.WriteUInt32BigEndian(number, Checksum(Checksum(uint.MaxValue, name), data) ^ uint.MaxValue);
        file.Write(number);
    }

    // CRC-32 as PNG wants it, a bit at a time: the files are small and written once.
    static uint Checksum(uint running, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            running ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                running = (running & 1) == 1 ? (running >> 1) ^ 0xEDB88320 : running >> 1;
            }
        }

        return running;
    }
}
