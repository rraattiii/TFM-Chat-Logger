using System.Text.Json;
using Microsoft.Data.Sqlite;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using Wpf = System.Windows;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static Task AuditTrayExitAsync(string outputPath)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { AuditTrayExit(outputPath); completed.SetResult(); }
            catch (Exception ex) { completed.SetException(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task;
    }

    private static void AuditTrayExit(string outputPath)
    {
        const int reconnects = 8;
        var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };
        foreach (var dictionary in new[] { "WoodenPalette", "Controls" })
            app.Resources.MergedDictionaries.Add(new Wpf.ResourceDictionary
            {
                Source = new Uri($"/TFMChatLogger.App;component/Themes/{dictionary}.xaml", UriKind.Relative)
            });
        JournalTheme.Apply();
        var fixture = new QaRecorderFixture();
        try
        {
            var controller = new AutomaticJournalController(fixture.Settings, fixture.Monitor, fixture.Sessions,
                fixture.Capture, fixture.Recognition, fixture.Recorder, fixture.Store);
            var vm = new MainViewModel(fixture.Settings, fixture.Monitor, fixture.Sessions, new FakeStartup(),
                fixture.Recognition, fixture.Recorder, fixture.Store, new ConversationBrowserViewModel(fixture.Store),
                fixture.Store.DatabasePath, capture: fixture.Capture, canChangeStartup: false);
            var approval = new ControlledGameplayApproval(() => { });
            vm.ConfigureLiveTest(approval);
            var ocr = new OcrTestViewModel(fixture.Settings, fixture.Monitor, fixture.Sessions, fixture.Capture,
                new FakeOcr(), fixture.Recognition, fixture.Recorder);
            var window = new MainWindow(vm, ocr, new JournalViewModel(fixture.Store, loadImmediately: false),
                fixture.Recorder, controller)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowState = Wpf.WindowState.Minimized
            };
            app.MainWindow = window;
            var observed = new List<string>();
            var passedReconnects = 0;
            var rowsBeforeExit = 0;
            var requestedExit = false;
            int? exitCode = null;
            Exception? error = null;
            window.Closing += (_, args) => observed.Add($"Window closing, cancelled={args.Cancel}");
            app.SessionEnding += (_, args) => observed.Add($"Windows session ending: {args.ReasonSessionEnding}");
            app.Exit += (_, args) => { exitCode = args.ApplicationExitCode; observed.Add($"Application exit: {exitCode}"); };
            app.Dispatcher.ShutdownStarted += (_, _) => observed.Add("Dispatcher shutdown started");
            app.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    window.Show();
                    window.Close();
                    Require(window.IsTrayVisible && !window.ShowInTaskbar, "Initial close did not leave the tray alive.");
                    vm.AuthorizeLiveTest();
                    Require(approval.CaptureAllowed, "The controlled fixture could not authorize capture.");
                    for (var cycle = 0; cycle <= reconnects; cycle++)
                    {
                        await controller.CheckOnceAsync();
                        Require(fixture.Recorder.IsRecording && fixture.Sessions.CurrentSession is not null,
                            $"Recording failed to start for cycle {cycle}.");
                        fixture.Emit("anchor one", "anchor two");
                        fixture.Emit("anchor one", "anchor two", $"before disconnect {cycle}");
                        Require(fixture.Store.GetAll().Count == cycle + 1, $"Cycle {cycle} missed its new row.");
                        if (cycle == reconnects) break;
                        fixture.Monitor.SetRunning(false);
                        await WaitForOfflineAsync(() => !fixture.Recognition.IsRecording &&
                            fixture.Recorder.State == JournalRunState.WaitingForGame, TimeSpan.FromSeconds(3));
                        Require(fixture.Sessions.CurrentSession is null && !app.Dispatcher.HasShutdownStarted && window.IsTrayVisible,
                            $"Game disconnect {cycle} left an active session or closed the tray.");
                        fixture.Monitor.SetRunning(true);
                        passedReconnects++;
                    }
                    rowsBeforeExit = fixture.Store.GetAll().Count;
                    requestedExit = true;
                    observed.Add("Fixture requested the same Exit path as the tray command");
                    window.RequestExit();
                }
                catch (Exception ex)
                {
                    error = ex;
                    app.Shutdown(1);
                }
            });
            app.Run();
            var rowsAfterExit = fixture.Store.GetAll().Count;
            using var read = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = fixture.Store.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            read.Open();
            using var command = read.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM GameSessions WHERE EndedAt IS NULL";
            var openFixtureSessions = (long)command.ExecuteScalar()!;
            command.CommandText = "PRAGMA integrity_check";
            var integrity = (string?)command.ExecuteScalar();
            var recoveryPath = Path.Combine(Path.GetDirectoryName(fixture.Store.DatabasePath)!, "recovery-copy.db");
            File.Copy(fixture.Store.DatabasePath, recoveryPath);
            using var recovered = new SqliteDatabase(recoveryPath);
            var rowsAfterRecovery = new SqliteJournalStore(recovered).GetAll().Count;
            var openSessionsAfterRecovery = new SqliteGameSessionStore(recovered).GetAll().Count(session => session.EndedAt is null);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllText(outputPath, JsonSerializer.Serialize(new
            {
                reconnects, passedReconnects, rowsBeforeExit, rowsAfterExit, requestedExit, exitCode,
                approvalStillActive = approval.CaptureAllowed, recorderStopped = !fixture.Recorder.IsRecording,
                openFixtureSessions, rowsAfterRecovery, openSessionsAfterRecovery, integrity, observed, error = error?.Message
            }, new JsonSerializerOptions { WriteIndented = true }));
            Check(error is null && passedReconnects == reconnects && rowsBeforeExit == reconnects + 1 &&
                rowsBeforeExit == rowsAfterExit && requestedExit && exitCode == 0 && approval.CaptureAllowed &&
                !fixture.Recorder.IsRecording && integrity == "ok" && openFixtureSessions == 1 &&
                rowsAfterRecovery == rowsAfterExit && openSessionsAfterRecovery == 0,
                "Repeated fictional reconnects preserve the tray, and an explicit Exit drains the recorder without dropping persisted rows");
            Console.WriteLine($"Tray audit: {passedReconnects}/{reconnects} reconnects, {rowsAfterExit} rows, explicit Exit code {exitCode}.");
        }
        finally { fixture.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
