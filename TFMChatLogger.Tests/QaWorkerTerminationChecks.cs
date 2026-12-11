using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TFMChatLogger.App;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static async Task VerifyQaWorkerTerminationAsync(string ocrFolder, string output)
    {
        using var dense = new Bitmap(1200, 2600, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(dense))
        using (var font = new Font("Tahoma", 20, GraphicsUnit.Pixel))
        {
            graphics.Clear(Color.White);
            for (int line = 0; line < 90; line++)
                graphics.DrawString($"[Room] [Fiction] Long fictional OCR termination fixture, line {line:D2}.",
                    font, Brushes.Black, 6, 8 + 27 * line);
        }
        using var png = new MemoryStream();
        dense.Save(png, ImageFormat.Png);
        var outcomes = new List<bool>();
        var ocr = new TesseractOcrEngine(ocrFolder, (_, success) => outcomes.Add(success));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var started = Stopwatch.StartNew();
        var work = ocr.RecognizeAsync(png.ToArray(), deadline.Token);
        var terminated = false;
        var executable = Path.Combine(ocrFolder, "tesseract.exe");
        while (!work.IsCompleted && !terminated)
        {
            foreach (var child in Process.GetProcessesByName("tesseract"))
            {
                using (child)
                {
                    if (terminated || !IsOwnedOcrWorker(child, executable)) continue;
                    try { child.Kill(); await child.WaitForExitAsync(deadline.Token); terminated = true; }
                    catch (InvalidOperationException) when (child.HasExited) { }
                }
            }
            if (!terminated) await Task.Delay(20, deadline.Token);
        }
        string? failure = null;
        try { await work; }
        catch (Exception ex) { failure = ex.GetType().Name; }
        var failureMs = started.Elapsed.TotalMilliseconds;
        var next = await ocr.RecognizeAsync(RenderGameplayText("[Room] [Fixture] recovery check", false), deadline.Token);
        var recovered = next.Contains("recovery check", StringComparison.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
        {
            terminatedOwnedWorker = terminated, reportedFailure = failure, failureMs,
            freshWorkerSucceeded = recovered, completedOcr = outcomes
        }, new JsonSerializerOptions { WriteIndented = true }));
        Check(terminated && failure is not null && recovered && outcomes.SequenceEqual([false, true]),
            "a terminated, test-owned Tesseract child reports failure and the next fresh child reads the fixture");
        Console.WriteLine($"PASS: owned OCR worker termination and subsequent recovery ({failure}, {failureMs:F0} ms).");
    }

    private static bool IsOwnedOcrWorker(Process child, string executable)
    {
        try
        {
            return QueryProcessInformation(child.SafeHandle, 0, out var info,
                Marshal.SizeOf<ProcessInformation>(), out _) == 0 &&
                info.ParentId == (nuint)Environment.ProcessId &&
                string.Equals(child.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint ExitStatus, PebAddress, Affinity, Priority;
        public nuint ProcessId, ParentId;
    }

    [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationProcess")]
    private static extern int QueryProcessInformation(SafeProcessHandle process, int informationClass,
        out ProcessInformation information, int informationLength, out int returnedLength);
}
