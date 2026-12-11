using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private enum BenchmarkTechnique
    {
        Production, Gray2X, TealLift, InkMask, SparseBlocks, RowBands, PaddedBlock,
        NoDictionaries, Color2X, Color2XNoDictionaries, HeaderLift, Sauvola
    }
    private const string BenchmarkTsvHeader = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";
    private sealed record BenchmarkReading(string RawText, JournalOcrResult Classified, int Calls, int DetectedBands);
    private sealed record MeasuredReading(BenchmarkReading? Reading, string? Error, double Milliseconds,
        double PeakHostMiB, double? PeakOcrMiB, double HostCpuMs, double? SampledWorkerCpuMs);

    private static Task<MeasuredReading> MeasureRecognitionAsync(Bitmap original, string ocrFolder, BenchmarkTechnique method) =>
        MeasureBenchmarkAsync(ocrFolder, () => ReadBenchmarkCropAsync(original, ocrFolder, method));

    private static async Task<MeasuredReading> MeasureBenchmarkAsync(string ocrFolder, Func<Task<BenchmarkReading>> read)
    {
        using var main = Process.GetCurrentProcess();
        using var stop = new CancellationTokenSource();
        var ocrExecutable = Path.Combine(ocrFolder, "tesseract.exe");
        long peakMain = main.WorkingSet64;
        long peakOcr = 0;
        var startCpu = main.TotalProcessorTime;
        var workerCpuSamples = new Dictionary<int, double>();
        var observer = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    main.Refresh();
                    peakMain = Math.Max(peakMain, main.WorkingSet64);
                    foreach (var child in Process.GetProcessesByName("tesseract"))
                    {
                        using (child)
                        {
                            try
                            {
                                if (string.Equals(child.MainModule?.FileName, ocrExecutable, StringComparison.OrdinalIgnoreCase))
                                {
                                    peakOcr = Math.Max(peakOcr, child.PeakWorkingSet64);
                                    workerCpuSamples[child.Id] = child.TotalProcessorTime.TotalMilliseconds;
                                }
                            }
                            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                        }
                    }
                    await Task.Delay(25, stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        });
        var watch = Stopwatch.StartNew();
        BenchmarkReading? result = null;
        string? error = null;
        try { result = await read().ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            // Output the error category only. Child output or a filesystem path can contain private information.
            error = ex.GetType().Name;
        }
        finally
        {
            watch.Stop();
            await stop.CancelAsync();
            await observer.ConfigureAwait(false);
        }
        main.Refresh();
        peakMain = Math.Max(peakMain, main.WorkingSet64);
        return new(result, error, watch.Elapsed.TotalMilliseconds, peakMain / 1048576d,
            peakOcr > 0 ? peakOcr / 1048576d : null, (main.TotalProcessorTime - startCpu).TotalMilliseconds,
            workerCpuSamples.Count == 0 ? null : workerCpuSamples.Values.Sum());
    }

    private static async Task<BenchmarkReading> ReadBenchmarkCropAsync(Bitmap original, string ocrFolder, BenchmarkTechnique method)
    {
        if ((long)original.Width * original.Height > 2_125_000 || original.Width > 2048 || original.Height > 1536)
            throw new InvalidDataException("Benchmark crop exceeds the bound for the two-times scale comparison.");

        string layout;
        var calls = 1;
        var bands = 0;
        switch (method)
        {
            case BenchmarkTechnique.Color2X:
            case BenchmarkTechnique.Color2XNoDictionaries:
                using (var scaled = new Bitmap(original.Width * 2, original.Height * 2, PixelFormat.Format32bppRgb))
                {
                    using var graphics = Graphics.FromImage(scaled);
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(original, new Rectangle(Point.Empty, scaled.Size));
                    var enlarged = Png(scaled);
                    layout = RemapLayout(await ReadBenchmarkTsvAsync(enlarged, ocrFolder, 6,
                        method == BenchmarkTechnique.Color2XNoDictionaries), original.Size, 2, Point.Empty);
                }
                break;
            case BenchmarkTechnique.Gray2X:
                var gray = TesseractOcrEngine.Preprocess(Png(original));
                layout = RemapLayout(await ReadBenchmarkTsvAsync(gray, ocrFolder, 6), original.Size, 2, Point.Empty);
                break;
            case BenchmarkTechnique.TealLift:
            case BenchmarkTechnique.HeaderLift:
            case BenchmarkTechnique.InkMask:
                using (var mapped = TransformBenchmarkInk(original, method == BenchmarkTechnique.InkMask,
                    method == BenchmarkTechnique.HeaderLift ? original.Width / 3 : original.Width))
                    layout = await ReadBenchmarkTsvAsync(Png(mapped), ocrFolder, 6);
                break;
            case BenchmarkTechnique.RowBands:
                var rows = DetectInkBands(original);
                var combined = new List<string> { BenchmarkTsvHeader };
                calls = bands = rows.Count;
                for (var i = 0; i < rows.Count; i++)
                {
                    using var row = original.Clone(rows[i], PixelFormat.Format32bppRgb);
                    var isolated = await ReadBenchmarkTsvAsync(Png(row), ocrFolder, 7);
                    combined.AddRange(RemapLayout(isolated, original.Size, 1, rows[i].Location, i + 1).Split('\n').Skip(1));
                }
                layout = string.Join('\n', combined);
                break;
            case BenchmarkTechnique.PaddedBlock:
                const int padding = 8;
                using (var padded = new Bitmap(original.Width + 2 * padding, original.Height + 2 * padding, PixelFormat.Format32bppRgb))
                {
                    using (var graphics = Graphics.FromImage(padded))
                    {
                        graphics.Clear(Color.FromArgb(58, 40, 27));
                        graphics.DrawImageUnscaled(original, padding, padding);
                    }
                    layout = RemapLayout(await ReadBenchmarkTsvAsync(Png(padded), ocrFolder, 6), original.Size,
                        1, new Point(-padding, -padding));
                }
                break;
            default:
                layout = await ReadBenchmarkTsvAsync(Png(original), ocrFolder, method == BenchmarkTechnique.SparseBlocks ? 11 : 6,
                    method == BenchmarkTechnique.NoDictionaries, method == BenchmarkTechnique.Sauvola);
                break;
        }
        var raw = RawTsvTranscript(layout);
        var classified = RoomOcrLayout.Read(layout, original, CancellationToken.None);
        return new(raw, classified, calls, bands);
    }

    private static async Task<string> ReadBenchmarkTsvAsync(byte[] image, string ocrFolder, int pageSegmentation,
        bool disableDictionaries = false, bool sauvola = false)
    {
        using var lease = TrustedOcrPackage.Verify(ocrFolder);
        var start = TrustedOcrPackage.CreateStartInfo(ocrFolder);
        var segmentation = start.ArgumentList.IndexOf("--psm");
        start.ArgumentList[segmentation + 1] = pageSegmentation.ToString(CultureInfo.InvariantCulture);
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("tessedit_create_tsv=1");
        if (disableDictionaries)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("load_system_dawg=0");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("load_freq_dawg=0");
        }
        if (sauvola)
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("thresholding_method=2");
        }
        return Encoding.UTF8.GetString(await BoundedChildProcess.RunAsync(start, image, 64 * 1024,
            TimeSpan.FromSeconds(8), CancellationToken.None)).Trim();
    }

    private static string RawTsvTranscript(string layout) =>
        string.Join('\n', BenchmarkWordFields(layout).GroupBy(f => string.Join("/", f[1..5]))
            .Select(line => string.Join(' ', line.Select(f => f[11].Trim()).Where(word => word.Length != 0))));

    private static IEnumerable<string[]> BenchmarkWordFields(string layout)
    {
        var lines = layout.Split('\n');
        if (lines[0].TrimEnd('\r') != BenchmarkTsvHeader)
            throw new InvalidDataException("The pinned engine did not return TSV.");
        return lines.Skip(1).Select(line => line.TrimEnd('\r').Split('\t', 12))
            .Where(fields => fields.Length == 12 && fields[0] == "5");
    }

    private static string RemapLayout(string layout, Size original, int scale, Point offset, int? isolatedLine = null)
    {
        var rows = new List<string> { BenchmarkTsvHeader };
        foreach (var fields in BenchmarkWordFields(layout))
        {
            if (!TryNumber(6, out var x) || !TryNumber(7, out var y) ||
                !TryNumber(8, out var width) || !TryNumber(9, out var height)) continue;
            var left = Math.Max(0, offset.X + x / scale);
            var top = Math.Max(0, offset.Y + y / scale);
            var right = Math.Min(original.Width, offset.X + (x + width + scale - 1) / scale);
            var bottom = Math.Min(original.Height, offset.Y + (y + height + scale - 1) / scale);
            if (right <= left || bottom <= top) continue;
            if (isolatedLine is { } row)
            {
                fields[1] = fields[2] = fields[3] = "1";
                fields[4] = row.ToString(CultureInfo.InvariantCulture);
            }
            fields[6] = left.ToString(CultureInfo.InvariantCulture);
            fields[7] = top.ToString(CultureInfo.InvariantCulture);
            fields[8] = (right - left).ToString(CultureInfo.InvariantCulture);
            fields[9] = (bottom - top).ToString(CultureInfo.InvariantCulture);
            rows.Add(string.Join('\t', fields));

            bool TryNumber(int index, out int number) =>
                int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out number);
        }
        return string.Join('\n', rows);
    }

    private static Bitmap TransformBenchmarkInk(Bitmap crop, bool mask, int limit)
    {
        var transformed = new Bitmap(crop);
        for (var y = 0; y < crop.Height; y++)
            for (var x = 0; x < limit; x++)
            {
                var color = crop.GetPixel(x, y);
                if (mask)
                    transformed.SetPixel(x, y, IsBenchmarkTextInk(color) ? Color.White : Color.FromArgb(48, 35, 24));
                else if (color.R <= 43 && color.G >= 83 && Math.Abs(color.B - color.G) <= 10 && color.G - color.R >= 48)
                {
                    var gray = Math.Min(234, color.G + 100);
                    transformed.SetPixel(x, y, Color.FromArgb(gray, gray, gray + 5));
                }
            }
        return transformed;
    }

    private static bool IsBenchmarkTextInk(Color c) =>
        c.R >= 115 && c.G >= 98 && (c.B >= 102 || c.G >= 146) ||
        c.R >= 91 && c.G >= 97 && c.B >= 145 ||
        c.G >= 97 && c.G - c.R >= 32 && c.B >= 57;

    private static List<Rectangle> DetectInkBands(Bitmap image)
    {
        var bands = new List<Rectangle>();
        var min = Math.Max(4, image.Width / 150);
        var top = -1;
        var lastInk = -1;
        var left = image.Width;
        var right = 0;
        for (var y = 0; y <= image.Height + 2; y++)
        {
            int count = 0, rowLeft = image.Width, rowRight = 0;
            if (y < image.Height)
                for (var x = 0; x < image.Width; x++)
                    if (IsBenchmarkTextInk(image.GetPixel(x, y)))
                    {
                        count++;
                        rowLeft = Math.Min(rowLeft, x);
                        rowRight = x + 1;
                    }
            if (count >= min)
            {
                if (top < 0) top = y;
                lastInk = y;
                left = Math.Min(left, rowLeft);
                right = Math.Max(right, rowRight);
            }
            else if (top >= 0 && y - lastInk > 2)
            {
                if (lastInk - top >= 5 && right - left >= 20)
                    bands.Add(Rectangle.FromLTRB(Math.Max(0, left - 4), Math.Max(0, top - 1),
                        Math.Min(image.Width, right + 4), Math.Min(image.Height, lastInk + 2)));
                top = -1;
                left = image.Width;
                right = 0;
            }
        }
        return bands;
    }

    private static byte[] Png(Bitmap crop)
    {
        using var output = new MemoryStream();
        crop.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
