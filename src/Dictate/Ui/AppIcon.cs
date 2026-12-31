using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dictate.Ui;

/// <summary>
/// Procedurally builds the app .ico (32x32, 32-bit): a dark rounded square with a
/// white speech-waveform glyph. No external resources needed.
/// </summary>
public static class AppIcon
{
    public static byte[] BuildIcoBytes(bool recording = false)
    {
        const int size = 32;
        var xor = new byte[size * size * 4]; // bottom-up BGRA
        var andMask = new byte[(size / 8) * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = (y * size + x) * 4;
                byte r = 0, g = 0, b = 0, a = 255;

                if (InRoundedSquare(x, y, size, corner: 7))
                {
                    (r, g, b) = (24, 34, 64); // dark blue background
                    if (InWaveform(x, y, size))
                        (r, g, b) = (245, 245, 245); // white glyph
                    if (recording && InRecordDot(x, y))
                        (r, g, b) = (230, 32, 32); // red "recording" badge
                }
                else
                {
                    a = 0;
                }

                xor[i + 0] = b;
                xor[i + 1] = g;
                xor[i + 2] = r;
                xor[i + 3] = a;
            }
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // ICONDIR
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)1);
        // ICONDIRENTRY: field order is width, height, colorCount, reserved,
        // planes, bitCount, bytesInRes, offset. The image data starts after
        // ICONDIR(6) + ICONDIRENTRY(16); bytesInRes covers only
        // BITMAPINFOHEADER + XOR + AND (not the directories).
        bw.Write((byte)size);
        bw.Write((byte)size);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((short)1);
        bw.Write((short)32);
        bw.Write((uint)(40 + xor.Length + andMask.Length));
        bw.Write((uint)22);
        // BITMAPINFOHEADER (height doubled for the AND mask)
        bw.Write(40);
        bw.Write(size);
        bw.Write(size * 2);
        bw.Write((short)1);
        bw.Write((short)32);
        bw.Write(0);
        bw.Write((uint)(xor.Length + andMask.Length));
        bw.Write(0);
        bw.Write(0);
        bw.Write(0);
        bw.Write(0);
        // rows must be bottom-up: we filled y=0..size top-down, so write in reverse
        for (int y = size - 1; y >= 0; y--)
        {
            var row = new byte[size * 4];
            Buffer.BlockCopy(xor, y * size * 4, row, 0, row.Length);
            bw.Write(row);
        }
        bw.Write(andMask);
        bw.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Creates a System.Drawing.Icon from the generated .ico bytes via the GDI+
    /// codec (CreateIconFromResourceEx rejects standard .ico files on recent
    /// Windows builds). The returned Icon owns its handle — dispose it.
    /// </summary>
    public static Icon CreateIcon(bool recording = false)
    {
        var bytes = BuildIcoBytes(recording);
        using var ms = new MemoryStream(bytes);
        return new Icon(ms);
    }

    /// <summary>Icon for WPF controls (BitmapImage).</summary>
    public static BitmapImage CreateImageSource()
    {
        var bytes = BuildIcoBytes();
        var img = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static bool InRoundedSquare(int x, int y, int size, int corner)
    {
        if (x < 0 || y < 0 || x >= size || y >= size)
            return false;
        bool inCornerZone = (x < corner && y < corner)
                            || (x >= size - corner && y < corner)
                            || (x < corner && y >= size - corner)
                            || (x >= size - corner && y >= size - corner);
        if (!inCornerZone)
            return true;
        int cx = x < corner ? x : size - 1 - x;
        int cy = y < corner ? y : size - 1 - y;
        return (cx - (corner - 1)) * (cx - (corner - 1)) + (cy - (corner - 1)) * (cy - (corner - 1))
               <= (corner - 1) * (corner - 1);
    }

    /// <summary>Red "recording" badge: filled circle in the top-right corner, drawn over the glyph.</summary>
    private static bool InRecordDot(int x, int y)
    {
        const int cx = 24, cy = 8, r = 5;
        int dx = x - cx, dy = y - cy;
        return dx * dx + dy * dy <= r * r;
    }

    /// <summary>Waveform glyph: vertical bars of varying heights in the center band.</summary>
    private static bool InWaveform(int x, int y, int size)
    {
        if (y < size / 2 - 8 || y >= size / 2 + 8)
            return false;
        if (x < 6 || x >= size - 6)
            return false;
        // bar centers at x = 10, 15, 20, 25; heights 4, 8, 6, 10 (half-heights 2,4,3,5)
        int[] centers = { 10, 15, 20, 25 };
        int[] halves = { 2, 4, 3, 5 };
        int mid = size / 2;
        for (int i = 0; i < centers.Length; i++)
        {
            int dx = Math.Abs(x - centers[i]);
            if (dx <= 1 && Math.Abs(y - mid) <= halves[i])
                return true;
        }
        return false;
    }
}
