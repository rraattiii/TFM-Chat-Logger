using System.Drawing;
using System.Text.Json;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using Forms = System.Windows.Forms;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed record GeometryResult(string Id, string Scenario, string Expected, string Actual, bool Passed);

    private static Task RunQaNativeGeometryAsync(string path)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var fixture = new OfflineChatWindow { Text = "TFM QA window geometry — fictional data" };
                using var cover = new Forms.Form
                {
                    Text = "TFM QA cover — fictional data", StartPosition = Forms.FormStartPosition.Manual,
                    ShowInTaskbar = false, TopMost = true
                };
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                fixture.Show();
                dispatcher.BeginInvoke(async () =>
                {
                    try { await ExerciseQaNativeGeometryAsync(fixture, cover, path); completed.TrySetResult(); }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { dispatcher.InvokeShutdown(); }
                });
                System.Windows.Threading.Dispatcher.Run();
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }

    private static async Task ExerciseQaNativeGeometryAsync(OfflineChatWindow fixture, Forms.Form cover, string path)
    {
        var admitted = fixture.Handle;
        var results = new List<GeometryResult>();
        var leakedDraft = false;
        var capture = new GameChatCapture(null, (stage, client, selected) =>
        {
            if (stage == "automatic-ocr-crop" && selected is { } region)
                leakedDraft |= region.Contains(OfflineChatWindow.DraftPoint(client.Size));
        }, (window, pid) => window == admitted && pid == Environment.ProcessId);
        capture.ApplySettings(AuthorizedSettings() with { RecordInBackground = true });
        await Run("WIN-031", "Restored native fixture at 1000×590", ChatCaptureOutcome.Accepted, () =>
            fixture.ClientSize = new Size(1000, 590));
        await Run("WIN-032", "Partially covered native fixture at 1000×590", ChatCaptureOutcome.Accepted, () =>
        {
            cover.Bounds = new(fixture.Left + 25, fixture.Top + 25, fixture.Width / 2, fixture.Height / 2);
            cover.Show(fixture);
        });
        await Run("WIN-033", "Fully covered native fixture at 1000×590", ChatCaptureOutcome.Accepted, () =>
            cover.Bounds = fixture.Bounds);
        await Run("WIN-034", "Native window maximized on the active monitor", ChatCaptureOutcome.Accepted, () =>
        {
            cover.Hide();
            fixture.WindowState = Forms.FormWindowState.Maximized;
        });
        await Run("WIN-035", "Borderless native fixture covering the active screen", ChatCaptureOutcome.Accepted, () =>
        {
            fixture.WindowState = Forms.FormWindowState.Normal;
            fixture.FormBorderStyle = Forms.FormBorderStyle.None;
            fixture.Bounds = Forms.Screen.FromHandle(admitted).Bounds;
        });
        await Run("WIN-036", "Small native fixture after restoring from borderless", ChatCaptureOutcome.Accepted, () =>
        {
            fixture.FormBorderStyle = Forms.FormBorderStyle.Sizable;
            fixture.ClientSize = new Size(860, 560);
        });
        await Run("WIN-037", "Native window minimized", ChatCaptureOutcome.WindowUnavailable, () =>
            fixture.WindowState = Forms.FormWindowState.Minimized);
        await Run("WIN-038", "Restored native fixture with chat hidden", ChatCaptureOutcome.RegionUnverified, () =>
        {
            fixture.WindowState = Forms.FormWindowState.Normal;
            fixture.SetNoChatScene();
        }, paintChat: false);
        await Run("WIN-039", "Chat restored without restarting the window", ChatCaptureOutcome.Accepted, () => { });
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Require(results.All(result => result.Passed), "At least one native geometry case failed; see the saved results.");
        Console.WriteLine($"PASS: {results.Count} native geometry scenarios");

        async Task Run(string id, string scenario, ChatCaptureOutcome expected, Action setup, bool paintChat = true)
        {
            setup();
            if (paintChat && fixture.WindowState != Forms.FormWindowState.Minimized)
                fixture.SetScene("[Room] [Fiction] QA window", "[Room] [Fiction] second line");
            await Task.Delay(100);
            leakedDraft = false;
            var result = await capture.CaptureJournalFrameAsync(CancellationToken.None);
            var passed = result.Outcome == expected && (result.Image is not null) == (expected == ChatCaptureOutcome.Accepted) && !leakedDraft;
            results.Add(new(id, scenario, expected.ToString(),
                $"{result.Outcome}, {fixture.ClientSize.Width}×{fixture.ClientSize.Height}, composer marker in crop={leakedDraft}", passed));
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {id}: {result.Outcome}");
        }
    }
}
