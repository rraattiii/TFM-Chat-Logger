using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TFMChatLogger.Core;

namespace TFMChatLogger.App;

// The caller supplies the verified message-list crop in its original colors.
internal static class ChatInkBands
{
    private const ulong Seed = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    internal static ChatInkFrame Read(Bitmap crop, CancellationToken cancellationToken)
    {
        var bands = new List<ChatInkBand>();
        int? tailTop = null;
        var bytes = new byte[crop.Width * 4];
        var pixels = crop.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppArgb);
        try
        {
            var first = -1;
            var last = -1;
            var marks = 0;
            var digest = Seed;
            // End an occupied band at the first blank scanline. Tight chat
            // leading can leave exactly one blank row between lines.
            for (var y = 0; y < crop.Height; y++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.Copy(pixels.Scan0 + y * pixels.Stride, bytes, 0, bytes.Length);
                var row = Seed;
                var count = 0;
                for (var x = 0; x < bytes.Length; x += 4)
                {
                    if (!LooksLikeInk(bytes[x + 2], bytes[x + 1], bytes[x])) continue;
                    row = unchecked((row ^ (uint)x) * Prime);
                    count++;
                }
                if (count < 2)
                {
                    if (first >= 0) Finish();
                    continue;
                }
                if (first < 0) first = y;
                last = y;
                marks += count;
                digest = unchecked((digest ^ row ^ (uint)(y - first)) * Prime);
            }
            if (first >= 0) Finish();

            void Finish()
            {
                var height = last - first + 1;
                if (height >= 3 && marks >= 14) tailTop = first;
                // Clipped rows, single strokes and tall border art make poor anchors.
                if (first > 1 && last < crop.Height - 2 && height is >= 5 and <= 44 && marks >= 14)
                    bands.Add(new(first, height, digest));
                first = -1;
                marks = 0;
                digest = Seed;
            }
        }
        finally { crop.UnlockBits(pixels); }
        return new(crop.Width, crop.Height, bands, tailTop);
    }

    // These broad thresholds detect occupied rows. Channel identification
    // continues to use the existing independent parser and visual checks.
    private static bool LooksLikeInk(int r, int g, int b) =>
        g >= 105 && (b >= 121 && b >= r + 9 ||
            g >= 128 && g >= r + 18 ||
            r >= 164 && (r - g >= 19 || Math.Max(g, b) >= 160));
}
