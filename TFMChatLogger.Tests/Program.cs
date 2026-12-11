using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using TFMChatLogger.App;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Color = System.Drawing.Color;
using Brushes = System.Drawing.Brushes;
using Pen = System.Drawing.Pen;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace TFMChatLogger.Tests;

public sealed class FakeSessionStore : IGameSessionStore
{
    public readonly List<GameSession> Items = [];
    public long Add(GameSession session) { Items.Add(session); return session.Id; }
    public void End(long id, DateTimeOffset endedAt) { var i=Items.FindIndex(x=>x.Id==id); Items[i]=Items[i] with { EndedAt=endedAt }; }
    public IReadOnlyList<GameSession> GetAll()=>Items;
}

public static partial class Program
{
    private static int _passed;
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--automatic-recovery-fixtures", var recoveryOutput, ..] && args.Length is 2 or 3)
            {
                await MeasureAutomaticRecoveryAsync(Path.GetFullPath(recoveryOutput), args.Length == 3 ? args[2] : null);
                Console.WriteLine($"PASS: {_passed} automatic recovery fixture assertions");
                return 0;
            }
            if (args is ["--compact-viewport-fixtures", var compactOcr, var compactOutput])
            {
                await VerifyCompactNativeViewportsAsync(Path.GetFullPath(compactOcr), Path.GetFullPath(compactOutput));
                Console.WriteLine($"PASS: {_passed} compact viewport fixture assertions");
                return 0;
            }
            if (args.Length == 3 && (args[0] is "--offline-window-suite" or "--offline-window-suite-review" or
                "--private-beta-window-suite" or "--controlled-live-test-window-suite"))
            {
                await RunOfflineWindowSuiteAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]),
                    reviewUi: args[0] == "--offline-window-suite-review",
                    privateBeta: args[0] is "--private-beta-window-suite" or "--controlled-live-test-window-suite",
                    controlledLiveTest: args[0] == "--controlled-live-test-window-suite");
                return 0;
            }
            if (args is ["--gameplay-fixtures", var folder, var output])
            {
                await MeasureGameplayFixturesAsync(Path.GetFullPath(folder), Path.GetFullPath(output));
                return 0;
            }
            if (args.Length == 3 && args[0] is "--room-format-fixtures" or "--shaman-format-fixtures")
            {
                await VerifyRoomBatchAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), shaman: args[0] == "--shaman-format-fixtures");
                Console.WriteLine($"PASS: {_passed} room-format batch assertions");
                return 0;
            }
            if (args is ["--gameplay-sustained", var sustainFolder, var sustainOutput])
            {
                await MeasureSustainedFixtureAsync(Path.GetFullPath(sustainFolder), Path.GetFullPath(sustainOutput));
                return 0;
            }
            if (args is ["--qa-sustained", var qaOcr, var qaOutput, var duration] &&
                int.TryParse(duration, out var seconds) && seconds is >= 60 and <= 86400)
            {
                await MeasureSustainedFixtureAsync(Path.GetFullPath(qaOcr), Path.GetFullPath(qaOutput), seconds);
                return 0;
            }
            if (args is ["--qa-label-audit", var labelOcr, var labelOutput])
            {
                await AuditSustainedLabelsAsync(Path.GetFullPath(labelOcr), Path.GetFullPath(labelOutput));
                return 0;
            }
            if (args is ["--qa-tray-exit-audit", var trayOutput])
            {
                await AuditTrayExitAsync(Path.GetFullPath(trayOutput));
                return 0;
            }
            if (args is ["--qa-transitions", var qaTransitions])
                return await RunQaTransitionsAsync(Path.GetFullPath(qaTransitions));
            if (args is ["--qa-native-geometry", var qaGeometry])
            {
                await RunQaNativeGeometryAsync(Path.GetFullPath(qaGeometry));
                return 0;
            }
            if (args is ["--qa-worker-termination", var workerOcr, var workerOutput])
            {
                await VerifyQaWorkerTerminationAsync(Path.GetFullPath(workerOcr), Path.GetFullPath(workerOutput));
                return 0;
            }
            if (args is ["--gameplay-endurance", var enduranceFolder, var enduranceOutput])
            {
                await RunOfflineWindowSuiteAsync(Path.GetFullPath(enduranceFolder), Path.GetFullPath(enduranceOutput),
                    reviewUi: false, endurance: true);
                Console.WriteLine($"PASS: {_passed} gameplay endurance assertions");
                return 0;
            }
            if (args.Length is 3 or 4 && args[0] is "--recognition-benchmark" or "--text-accuracy-refinement" or "--text-accuracy-local")
            {
                await RunRecognitionBenchmarkAsync(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]),
                    args.Length == 4 ? Path.GetFullPath(args[3]) : null, args[0] != "--recognition-benchmark",
                    args[0] == "--text-accuracy-local");
                return 0;
            }
            if (args is ["--verify-review", var executable])
            {
                await VerifyReviewAsync(Path.GetFullPath(executable));
                Console.WriteLine($"PASS: {_passed} published review checks");
                return 0;
            }
            if (args is ["--popup-regression"])
            {
                RunPopupRegression();
                Console.WriteLine($"PASS: {_passed} popup assertions");
                return 0;
            }
            if (args is ["--live-viewport-fixtures"])
            {
                await HistoricalScrollAsync();
                await LiveViewportRecoveryAsync();
                await HistoryResumeAsync();
                await ResumeFrameInvalidationAsync();
                Console.WriteLine($"PASS: {_passed} history and live viewport assertions");
                return 0;
            }
            SessionLifecycle(); await ProcessMonitorStops(); SqliteRoundTrip(); RecoveryClosesInterruptedSessions();
            StartupRegistration(); LaunchPolicy(); SingleInstance(); ShutdownDiagnosticsChecks(); await BackgroundOperationSmoke();
            await GameVisibilityStart(); await RecognitionGates(); await RecognitionError(); SyntheticFixtures();
            CalibrationGeometryChecks(); AutomaticLayoutChecks(); StructuredParsing(); SnapshotDeduplication();
            JournalMigrationAndStore(); JournalBrowserStorage(); VersionTwoMigration(); await JournalRecording();
            await AutomaticRecording(); await AutomaticCapturePipeline(); await FullPipelineIntegration();
            var diagnosticPrivacy = OcrWindowBindings(out var consentRecovery);
            var previous = _passed - consentRecovery;
            await RunHardeningChecksAsync(diagnosticPrivacy);
            var hardening = _passed - previous - consentRecovery;
            var beforeRoom = _passed;
            RoomLayoutPrivacy();
            var room = _passed - beforeRoom;
            var beforeBeta = _passed;
            await PrivateBetaRecoveryAsync();
            PositionedRoomDeduplication();
            WrappedRoomBoundaries();
            await SenderCorrectionsAsync();
            await HistoricalScrollAsync();
            await LiveViewportRecoveryAsync();
            await HistoryResumeAsync();
            await ResumeFrameInvalidationAsync();
            ControlledLiveTestAuthorization();
            Console.WriteLine($"PASS: {_passed} assertions ({previous} existing, {hardening} foundation hardening, {consentRecovery} consent recovery, {room} room format, {_passed - beforeBeta} private beta)");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine($"FAIL: {ex}"); return 1; }
    }
    private static void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);_passed++;}
    private static void SessionLifecycle(){var store=new FakeSessionStore();var service=new GameSessionService(store);var start=new DateTimeOffset(2026,1,1,10,0,0,TimeSpan.Zero);var first=service.StartSession(start);var same=service.StartSession(start.AddMinutes(1));var ended=service.EndSession(start.AddMinutes(5));Check(first.Id==same.Id,"session is single active instance");Check(ended?.Duration==TimeSpan.FromMinutes(5),"session duration");Check(service.CurrentSession is null,"session clears on end");}
    private static async Task ProcessMonitorStops(){var monitor=new ProcessMonitor();using var cts=new CancellationTokenSource();var loop=monitor.StartAsync(cts.Token);await Task.Delay(25);await monitor.StopAsync();await loop;Check(loop.IsCompletedSuccessfully,"monitor stops cleanly regardless of live game state");}
    private static void SqliteRoundTrip(){var path=Path.Combine(Path.GetTempPath(),$"tfm-{Guid.NewGuid():N}.db");using var db=new SqliteDatabase(path);var settings=new SqliteSettingsStore(db);settings.Save(new AppSettings(true,false,true,true));Check(settings.Load()==new AppSettings(true,false,true,true),"settings round trip");var sessions=new SqliteGameSessionStore(db);var sessionId=sessions.Add(new GameSession(1,DateTimeOffset.UtcNow,null));sessions.End(sessionId,DateTimeOffset.UtcNow);var messages=new SqliteChatMessageStore(db);var id=messages.Add(new ChatMessage(0,sessionId,"Alice","hello",DateTimeOffset.UtcNow,ChatChannel.General,ChatDirection.Incoming));Check(id>0,"message insert");Check(messages.GetForSession(sessionId).Count==1,"message query");Check(sessions.GetAll().Count==1,"session query");Check(sessions.Add(new GameSession(1,DateTimeOffset.UtcNow,null))>sessionId,"session IDs survive new service instances");}
    private static void RecoveryClosesInterruptedSessions()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-recovery-{Guid.NewGuid():N}.db");
        using(var first=new SqliteDatabase(path)) new SqliteGameSessionStore(first).Add(new GameSession(0,DateTimeOffset.UtcNow,null));
        using var recovered=new SqliteDatabase(path);
        Check(new SqliteGameSessionStore(recovered).GetAll() is [{ EndedAt: not null }],"app restart closes interrupted session without deleting data");
    }
    private static void StartupRegistration()
    {
        var name="TFMChatLogger.Test."+Guid.NewGuid().ToString("N");
        var path=Path.Combine(Path.GetTempPath(),"TFM Chat Logger Test.exe");
        var manager=new WindowsStartupManager(name,path);
        const string keyPath="Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        try
        {
            manager.SetEnabled(true);
            using var key=Registry.CurrentUser.OpenSubKey(keyPath);
            Check((string?)key?.GetValue(name)==$"\"{path}\" --tray","Windows startup launches quoted executable into tray");
        }
        finally { manager.SetEnabled(false); }
        using var removed=Registry.CurrentUser.OpenSubKey(keyPath);
        Check(removed?.GetValue(name) is null,"startup setting removes only its registry entry");
        var development=Path.Combine(Path.GetTempPath(),"TFMChatLogger","bin","Debug","net10.0-windows","TFMChatLogger.App.exe");
        Check(WindowsStartupManager.IsDevelopmentBuildPath(development),"development build path is identified");
        Check(!WindowsStartupManager.IsDevelopmentBuildPath(path),"published-style executable path is allowed");
        var developmentManager=new WindowsStartupManager(name,development);
        try
        {
            developmentManager.SetEnabled(true);
            throw new InvalidOperationException("development executable was registered for startup");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("published executable",StringComparison.OrdinalIgnoreCase)) { Check(true,"development executable cannot replace startup target"); }
        using var unchanged=Registry.CurrentUser.OpenSubKey(keyPath);
        Check(unchanged?.GetValue(name) is null,"rejected development registration leaves Run key unchanged");
    }
    private static void LaunchPolicy()
    {
        Check(AppLaunchPolicy.ShouldOpenWindow([]),"normal shortcut launch opens the main window");
        Check(!AppLaunchPolicy.ShouldOpenWindow(["--TRAY"]),"Windows login launch stays in tray");
        Check(!AppLaunchPolicy.ShouldOpenWindow(["--tray","--release-smoke-test"]),"duplicate tray launch does not request the main window");
    }
    private static async Task BackgroundOperationSmoke()
    {
        var executable=Path.ChangeExtension(typeof(TFMChatLogger.App.App).Assembly.Location,".exe");
        using var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(executable,"--tray --background-smoke-test")
        { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true }) ?? throw new InvalidOperationException("Could not start background smoke test.");
        var output = process.StandardOutput.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree:true);
            throw new InvalidOperationException("Background smoke test did not exit.");
        }
        Check(process.ExitCode==0,"real WPF message loop closes to tray, keeps monitoring, reopens, and exits");
        const string prefix = "Lifecycle log: ";
        var path = (await output).Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..].Trim();
        try
        {
            var events = File.ReadLines(path).Select(line =>
            {
                using var entry = System.Text.Json.JsonDocument.Parse(line);
                return entry.RootElement.GetProperty("event").GetString();
            });
            Check(events.SequenceEqual(["startup", "startup-complete", "window-hidden-to-tray", "exit-requested",
                "shutdown-started", "shutdown-complete"]), "background smoke records the complete lifecycle in order");
        }
        finally { File.Delete(path); }
    }
    private static void ShutdownDiagnosticsChecks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tfm-lifecycle-test-{Guid.NewGuid():N}.jsonl");
        var previous = Path.ChangeExtension(path, ".previous.jsonl");
        try
        {
            var diagnostics = new ShutdownDiagnostics(path, maxBytes: 1);
            diagnostics.Record("startup");
            diagnostics.Record("shutdown-failed", "database", 1, new IOException("FICTIONAL_CHAT_MUST_STAY_PRIVATE"));
            using var start = System.Text.Json.JsonDocument.Parse(File.ReadAllText(previous));
            var failureLine = File.ReadAllText(path);
            using var failure = System.Text.Json.JsonDocument.Parse(failureLine);
            Check(start.RootElement.GetProperty("runId").GetGuid() == failure.RootElement.GetProperty("runId").GetGuid(),
                "lifecycle rotation keeps both records associated with the same run");
            Check(failure.RootElement.GetProperty("exceptionType").GetString() == typeof(IOException).FullName &&
                failure.RootElement.GetProperty("exitCode").GetInt32() == 1 && !failureLine.Contains("FICTIONAL_CHAT_MUST_STAY_PRIVATE"),
                "shutdown diagnostics include failure metadata and exclude exception message text");
            diagnostics.Record("shutdown-complete");
            Check(File.ReadAllText(previous) == failureLine, "lifecycle rotation retains only the most recent previous segment");
            new ShutdownDiagnostics(Path.Combine(path, "unwritable.jsonl")).Record("startup");
            Check(File.Exists(path), "diagnostics tolerate an unavailable log directory");
        }
        finally
        {
            File.Delete(path);
            File.Delete(previous);
        }
    }
    private static void SingleInstance()
    {
        var id="test-"+Guid.NewGuid().ToString("N");
        using var first=new SingleInstanceGuard(id);
        using var second=new SingleInstanceGuard(id);
        Check(first.IsPrimary && !second.IsPrimary,"second instance cannot acquire application mutex");
        using var opened=new ManualResetEventSlim();
        first.Listen(() => opened.Set());
        SingleInstanceGuard.SignalExisting(id);
        Check(opened.Wait(TimeSpan.FromSeconds(2)),"second instance signals the running application to open");
    }
    private static void JournalMigrationAndStore()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-journal-{Guid.NewGuid():N}.db");
        using(var old=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString()))
        {
            old.Open();using var command=old.CreateCommand();
            command.CommandText="CREATE TABLE GameSessions(Id INTEGER PRIMARY KEY,StartedAt TEXT NOT NULL,EndedAt TEXT NULL); CREATE TABLE ChatMessages(Id INTEGER PRIMARY KEY,SessionId INTEGER NOT NULL,Username TEXT NOT NULL,Message TEXT NOT NULL,Timestamp TEXT NOT NULL,Channel INTEGER NOT NULL,Direction INTEGER NOT NULL); INSERT INTO GameSessions VALUES(1,'2026-11-18T10:00:00+00:00',NULL); INSERT INTO ChatMessages VALUES(7,1,'Legacy','retained','2026-11-18T10:01:00+00:00',4,0);";
            command.ExecuteNonQuery();
        }
        using(var db=new SqliteDatabase(path))
        {
            var store=new SqliteJournalStore(db);
            Check(store.GetAll() is [{ Id:7, Sender:"Legacy", Message:"retained" }],"migration preserves legacy message and ID");
            var settings=new SqliteSettingsStore(db);
            Check(!settings.Load().RecordingRegionConfirmed,"existing databases require chat-only crop confirmation without deleting data");
            Check(!new AppSettings().RecordPrivate && !settings.Load().RecordPrivate,"private recording is disabled when no preference has been saved");
            var preferred=new AppSettings(true,false,false,false,new ChatRegion(0,0,.5,.5),true,false,true,false,30,true,true)
                with { UseLightTheme=true, PrivateConsentAt=DateTimeOffset.UtcNow };
            settings.Save(preferred);
            Check(settings.Load()==preferred,"recording consent, channels and retention settings persist");
            var outgoing=new JournalMessage(0,1,"Me",null,"hello",new DateTimeOffset(2026,11,18,11,0,0,TimeSpan.Zero),ChatChannel.Whisper,ChatDirection.Outgoing,ParsingStatus.Parsed,null,RecipientSource.Unknown,"fixture-1");
            var inserted=store.AddWithOutcome(outgoing);
            var id=inserted.Id;
            var repeated=store.AddWithOutcome(outgoing);
            Check(id>7 && inserted.Inserted && repeated.Id==id && !repeated.Inserted && store.GetAll().Count==2,"transactional unique evidence reports inserted versus existing rows");
            Check(store.GetRecentForSession(1,1) is [{ Id:var recent }] && recent==id,"recent session history survives readback");
            store.AssociateRecipient(id,"Zoë");
            Check(store.GetAll().Single(x=>x.Id==id) is { Recipient:"Zoë", ConversationUsername:"Zoë", RecipientSource:RecipientSource.ManuallyAssociated },"manual whisper association persists with provenance");
            try { store.AssociateRecipient(7,"wrong"); throw new Exception("association gate"); }
            catch(InvalidOperationException) { Check(store.GetAll().Single(x=>x.Id==7).Recipient is null,"non-whisper cannot be assigned recipient"); }
            Check(store.DeleteBefore(new DateTimeOffset(2026,11,18,10,30,0,TimeSpan.Zero))==1 && store.GetAll().Count==1,"retention deletes only older journal rows");
        }
        using(var reopened=new SqliteDatabase(path))
        {
            var store=new SqliteJournalStore(reopened);
            Check(new SqliteSettingsStore(reopened).Load() is { RecordPrivate:true, UseLightTheme:true },"saved private opt-in and theme survive reopening the database");
            Check(store.GetAll() is [{ Recipient:"Zoë" }],"restart reopens migrated journal without reimporting deleted legacy data");
            Check(store.DeleteAll()==1 && store.GetAll().Count==0,"permanent deletion clears journal");
            using var command=reopened.Connection.CreateCommand();command.CommandText="SELECT count(*) FROM ChatMessages";
            Check((long)command.ExecuteScalar()! == 0,"permanent deletion also clears legacy chat rows");
        }
    }
    private static void VersionTwoMigration()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-v1-{Guid.NewGuid():N}.db");
        using(var old=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString()))
        {
            old.Open();using var command=old.CreateCommand();
            command.CommandText="""
                CREATE TABLE GameSessions(Id INTEGER PRIMARY KEY,StartedAt TEXT NOT NULL,EndedAt TEXT NULL);
                CREATE TABLE ChatMessages(Id INTEGER PRIMARY KEY,SessionId INTEGER NOT NULL,Username TEXT NOT NULL,Message TEXT NOT NULL,Timestamp TEXT NOT NULL,Channel INTEGER NOT NULL,Direction INTEGER NOT NULL);
                CREATE TABLE JournalMessages(Id INTEGER PRIMARY KEY AUTOINCREMENT,SessionId INTEGER NOT NULL,Sender TEXT NULL,Recipient TEXT NULL,Message TEXT NOT NULL,ObservedAt TEXT NOT NULL,Channel INTEGER NULL,Direction INTEGER NULL,RecognitionStatus INTEGER NOT NULL,ConversationUsername TEXT NULL,RecipientSource INTEGER NOT NULL DEFAULT 0,EvidenceKey TEXT NOT NULL,UNIQUE(SessionId,EvidenceKey));
                INSERT INTO GameSessions VALUES(1,'2026-11-18T10:00:00+00:00',NULL);
                INSERT INTO JournalMessages(SessionId,Sender,Message,ObservedAt,Channel,Direction,RecognitionStatus,RecipientSource,EvidenceKey) VALUES(1,'Alice','old OCR','2026-11-18T10:01:00+00:00',4,0,0,0,'v1-row');
                PRAGMA user_version=1;
                """;
            command.ExecuteNonQuery();
        }
        using(var upgraded=new SqliteDatabase(path))
        {
            var store=new SqliteJournalStore(upgraded);
            Check(store.GetAll() is [{ Message:"old OCR", OriginalRecognizedText:"old OCR", IsBookmarked:false, IsCorrected:false }],"v1 to v2 migration retains OCR text and rows");
            using var command=upgraded.Connection.CreateCommand();command.CommandText="PRAGMA user_version";
            Check((long)command.ExecuteScalar()! == 3,"migration updates the journal to the current schema version");
        }
        using(var reopened=new SqliteDatabase(path))
            Check(new SqliteJournalStore(reopened).GetAll().Count==1,"v2 migration is idempotent across restart");
    }
    private static void JournalBrowserStorage()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-browser-{Guid.NewGuid():N}.db");
        using var db=new SqliteDatabase(path);
        var store=new SqliteJournalStore(db, SqliteJournalStore.VerifyBackupSnapshot);
        var session=new SqliteGameSessionStore(db).Add(new GameSession(0,DateTimeOffset.UtcNow,null));
        var at=new DateTimeOffset(2026,11,18,10,0,0,TimeSpan.Zero);
        for(var i=0;i<125;i++) store.AddIfNew(new JournalMessage(0,session,"Alice",null,$"message {i}",at.AddMinutes(i),ChatChannel.Room,null,ParsingStatus.Parsed,null,RecipientSource.Unknown,$"room-{i}"));
        var privateId=store.AddIfNew(new JournalMessage(0,session,"Zoë","Me","private hello",at.AddHours(3),ChatChannel.Whisper,ChatDirection.Incoming,ParsingStatus.Parsed,"Zoë",RecipientSource.Visible,"private-1"));
        store.AddIfNew(new JournalMessage(0,session,"Me",null,"outgoing unknown",at.AddHours(4),ChatChannel.Whisper,ChatDirection.Outgoing,ParsingStatus.Parsed,null,RecipientSource.Unknown,"private-unknown"));
        store.AddIfNew(new JournalMessage(0,session,"Bob",null,"tribe note",at.AddHours(5),ChatChannel.Tribe,null,ParsingStatus.Parsed,null,RecipientSource.Unknown,"tribe-1"));
        var conversations=store.GetConversations();
        Check(conversations.Count==4 && conversations.Single(x=>x.Key=="room:Alice").MessageCount==125,"conversations grouped by channel and username");
        Check(conversations.Single(x=>x.Key=="unresolved:private").MessageCount==1,"unknown recipients have separate conversation");
        Check(conversations[0].Key=="tribe:Bob","conversations sort by latest activity");
        var first=store.Search(new JournalSearch(PageSize:100));var second=store.Search(new JournalSearch(Page:1,PageSize:100));
        Check(first.TotalCount==128 && first.Messages.Count==100 && second.Messages.Count==28 && first.Messages.Select(x=>x.Id).Intersect(second.Messages.Select(x=>x.Id)).Count()==0,"large history uses nonoverlapping pages");
        var browserFilters=new ConversationBrowserViewModel(store);
        Check(browserFilters.Conversations[0].LatestLabel=="","overview does not display the year 0001 as a date");
        browserFilters.SelectedChannel="Private";
        Check(browserFilters.Messages.Count==2,"channel selection immediately filters the journal");
        browserFilters.SelectedDirection="Incoming";
        Check(browserFilters.Messages.Count==1 && browserFilters.Messages[0].Record.Id==privateId,"direction selection immediately combines with channel filter");
        browserFilters.ClearSearch();
        Check(browserFilters.Messages.Count==100 && browserFilters.SelectedChannel=="All channels" && browserFilters.SelectedDirection=="All directions","Clear restores the full paged journal");
        Check(browserFilters.Messages.Select(x=>x.Record.ObservedAt).SequenceEqual(browserFilters.Messages.Select(x=>x.Record.ObservedAt).Order()),
            "journal displays each page in chronological order");
        var channelRows = browserFilters.Conversations.Where(row => row.Section == "Channels").ToArray();
        Check(channelRows.Select(row => (row.Label, row.Count)).SequenceEqual(
            [("All messages", 128), ("Room", 125), ("Tribe", 1), ("Whispers", 2)]),
            "sidebar shows the supported channels and saved counts");
        browserFilters.SelectedChannel = "Tribe";
        browserFilters.SelectedConversation = channelRows[1];
        Check(!browserFilters.HasConversation && !browserFilters.CanFilterChannel && browserFilters.SelectedChannel == "Room" &&
            browserFilters.TotalPages == 2 && browserFilters.Messages.All(row => row.Record.Channel == ChatChannel.Room),
            "room navigation pages through the full room channel without applying a previous filter");
        browserFilters.SearchText = "message 124";
        browserFilters.Search();
        Check(browserFilters.Messages is [{ Record.Message: "message 124" }], "text search works inside a channel");
        browserFilters.ClearSearch();
        browserFilters.SelectedConversation = channelRows[3];
        Check(browserFilters.Messages.Count == 2 && browserFilters.Messages.Any(row => row.Record.Recipient is null),
            "Whispers includes messages with unknown recipients");
        browserFilters.Refresh();
        Check(browserFilters.SelectedConversation?.Key == channelRows[3].Key, "a journal refresh keeps the channel selected");
        var channelExport = Path.Combine(Path.GetTempPath(), $"tfm-channel-{Guid.NewGuid():N}.txt");
        try
        {
            Check(browserFilters.ExportSelected(channelExport, "TXT") == 2 &&
                File.ReadAllText(channelExport).Contains("outgoing unknown"), "channel export is scoped to the selected channel");
        }
        finally { File.Delete(channelExport); }
        Check(store.Search(new JournalSearch(Text:"Zoë")).Messages.Single().Id==privateId,"search matches Unicode username");
        Check(store.Search(new JournalSearch(Text:"zoë")).Messages.Single().Id==privateId,"search folds Unicode username case");
        Check(store.Search(new JournalSearch(Text:"message 124",Channel:ChatChannel.Room)).TotalCount==1,"search combines content and channel");
        Check(store.Search(new JournalSearch(Direction:ChatDirection.Outgoing)).TotalCount==1,"direction filter isolates outgoing message");
        Check(store.Search(new JournalSearch(From:at.AddHours(3),ToExclusive:at.AddHours(5))).TotalCount==2,"date range filters observed timestamps");
        store.SetFavorite("private:Zoë",true);
        Check(store.GetConversations()[0] is { Key:"private:Zoë", IsFavorite:true },"favorite conversation sorts first");
        store.SetBookmarked(privateId,true);
        Check(store.Search(new JournalSearch(ConversationKey:"private:Zoë")).Messages.Single().IsBookmarked,"message bookmark persists");
        Check(store.Search(new JournalSearch(BookmarkedOnly:true)).TotalCount==1 && store.GetConversations().Single(x=>x.Key=="private:Zoë").BookmarkedCount==1,"bookmarked conversation count and filter");
        browserFilters.Refresh();
        Check(browserFilters.Conversations.Select(row => row.Section).Distinct().SequenceEqual(
            ["Channels", "Favorites", "Bookmarks", "Recent conversations", "Unknown recipients"]),
            "sidebar groups channel shortcuts, favorites, bookmarks, and recent or unresolved conversations in order");
        store.CorrectMessage(privateId,"corrected hello");store.CorrectMessage(privateId,"corrected again");
        Check(store.GetAll().Single(x=>x.Id==privateId) is { Message:"corrected again", OriginalRecognizedText:"private hello", IsCorrected:true },"manual correction preserves first recognized OCR text");
        var txt=Path.Combine(Path.GetTempPath(),$"tfm-export-{Guid.NewGuid():N}.txt");
        var csv=Path.ChangeExtension(txt,"csv");var json=Path.ChangeExtension(txt,"json");
        try { JournalExportService.Export(store,null,path,"TXT"); throw new Exception("export overwrite gate"); }
        catch(InvalidOperationException) { Check(File.Exists(path),"export cannot overwrite live database"); }
        Check(JournalExportService.Export(store,"private:Zoë",txt,"TXT")==1 && File.ReadAllText(txt).Contains("corrected again"),"TXT export contains selected conversation");
        Check(JournalExportService.Export(store,"private:Zoë",csv,"CSV")==1 && File.ReadAllText(csv).Contains("private hello"),"CSV export includes original recognized text");
        Check(JournalExportService.Export(store,"private:Zoë",json,"JSON")==1,"JSON export writes selected conversation");
        using(var document=JsonDocument.Parse(File.ReadAllText(json)))
            Check(document.RootElement.GetArrayLength()==1 && document.RootElement[0].GetProperty("IsBookmarked").GetBoolean(),"JSON export is valid and includes bookmark metadata");
        var backup=Path.Combine(Path.GetTempPath(),$"tfm-backup-{Guid.NewGuid():N}.tfmbackup");
        try { store.CreateEncryptedBackup(path,"fixture-password-123"); throw new Exception("live-db overwrite gate"); }
        catch(InvalidOperationException) { Check(File.Exists(path),"backup cannot replace live database"); }
        var priorPlaintextCopies=Directory.GetFiles(Path.GetTempPath(),"tfm-backup-*.db").ToHashSet(StringComparer.OrdinalIgnoreCase);
        store.CreateEncryptedBackup(backup,"fixture-password-123");
        Check(priorPlaintextCopies.SetEquals(Directory.GetFiles(Path.GetTempPath(),"tfm-backup-*.db")) && !File.Exists(backup+".partial"),"encrypted backup leaves no plaintext staging database");
        var bytes=File.ReadAllBytes(backup);
        Check(Encoding.ASCII.GetString(bytes,0,6)=="TFMCJ5" && !Encoding.UTF8.GetString(bytes).Contains("private hello"),"backup has encrypted format without visible chat plaintext");
        var key=Rfc2898DeriveBytes.Pbkdf2("fixture-password-123",bytes.AsSpan(6,16),300_000,HashAlgorithmName.SHA256,32);
        var plain=new byte[bytes.Length-50];using(var aes=new AesGcm(key,16)) aes.Decrypt(bytes.AsSpan(22,12),bytes.AsSpan(50),bytes.AsSpan(34,16),plain);
        Check(Encoding.ASCII.GetString(plain,0,15)=="SQLite format 3","encrypted backup decrypts to a SQLite database");
        var restored=Path.Combine(Path.GetTempPath(),$"tfm-restored-{Guid.NewGuid():N}.db");
        store.DecryptBackupToFile(backup,restored,"fixture-password-123");
        Check(!File.Exists(restored+".partial"),"backup recovery creates no unnecessary plaintext staging file");
        using(var restoredDb=new SqliteDatabase(restored))
            Check(new SqliteJournalStore(restoredDb).GetAll().Count==128,"encrypted backup restores complete journal to separate SQLite file");
        try { store.DecryptBackupToFile(backup,restored+".wrong","incorrect-password"); throw new Exception("wrong password gate"); }
        catch(InvalidDataException) { Check(!File.Exists(restored+".wrong"),"wrong password cannot produce restored database"); }
        try { store.DecryptBackupToFile(backup,path,"fixture-password-123"); throw new Exception("live database restore gate"); }
        catch(InvalidOperationException) { Check(File.Exists(path),"restore cannot overwrite active database"); }
        Check(new MessageBubble(new JournalMessage(0,session,null,null,"unclear",at,null,null,ParsingStatus.Unrecognized,null,RecipientSource.Unknown,"uncertain"),true,"Today").StatusLabel.Contains("Uncertain OCR"),"uncertain observations are never labeled verified");
        store.DeleteMessage(privateId);
        Check(store.GetConversations().All(x=>x.Key!="private:Zoë"),"single-message deletion updates conversation list");
        Check(store.DeleteConversation("room:Alice")==125 && store.Search(new JournalSearch(Channel:ChatChannel.Room)).TotalCount==0,"conversation deletion removes only selected group");
        Check(store.DeleteAll()==2 && store.GetAll().Count==0 && store.GetConversations().Count==0,"delete all counts only messages and removes conversation metadata");
        store.AddIfNew(new JournalMessage(0,session,"Alice",null,"=1+1",at,ChatChannel.Room,null,ParsingStatus.Parsed,null,RecipientSource.Unknown,"formula-fixture"));
        var formulaCsv = Path.ChangeExtension(csv, ".formula.csv");
        JournalExportService.Export(store,"room:Alice",formulaCsv,"CSV");
        Check(File.ReadAllText(formulaCsv).Contains("\"'=1+1\""),"CSV export neutralizes spreadsheet formula prefixes");
        store.DeleteAll();
    }
    private sealed class JournalMonitor : IProcessMonitor
    {
        public bool IsGameRunning { get; private set; } = true;
        public event EventHandler<bool>? GameRunningChanged;
        public Task StartAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task StopAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public void SetRunning(bool value){IsGameRunning=value;GameRunningChanged?.Invoke(this,value);}
    }
    private sealed class JournalRecognitionFake : IChatRecognitionService
    {
        private TaskCompletionSource _done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsRecording { get; private set; }
        public int Invalidations { get; private set; }
        public void InvalidateFrame() => Invalidations++;
        public event EventHandler<RecognitionDiagnostic>? DiagnosticUpdated;
        public Task StartAsync(long id,CancellationToken ct=default){if(IsRecording)throw new InvalidOperationException("busy");_done=new(TaskCreationOptions.RunContinuationsAsynchronously);IsRecording=true;return _done.Task;}
        public Task StopAsync(CancellationToken ct=default){IsRecording=false;_done.TrySetResult();return Task.CompletedTask;}
        public void Emit(string text,DateTimeOffset at,bool available=true,string? error=null,long captureStartTick=0,RoomRowEvidence? roomRows=null)=>DiagnosticUpdated?.Invoke(this,
            new RecognitionDiagnostic(text,TimeSpan.FromMilliseconds(5),error,null,at,available,available,available,captureStartTick,roomRows));
        public void Emit(RecognitionDiagnostic diagnostic) => DiagnosticUpdated?.Invoke(this, diagnostic);
    }
    private sealed class FailingJournalStore : IJournalStore
    {
        public long AddIfNew(JournalMessage m)=>throw new InvalidOperationException("disk failure fixture");
        public IReadOnlyList<JournalMessage> GetAll()=>[];
        public IReadOnlyList<JournalMessage> GetRecentForSession(long id,int limit)=>[];
        public void AssociateRecipient(long id,string recipient)=>throw new NotSupportedException();
        public int DeleteBefore(DateTimeOffset cutoff)=>0;
        public int DeleteAll()=>0;
    }
    private static async Task JournalRecording()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-recorder-{Guid.NewGuid():N}.db");
        using(var db=new SqliteDatabase(path))
        {
            var store=new SqliteJournalStore(db);var sessions=new GameSessionService(new SqliteGameSessionStore(db));
            var settings=new FakeSettings();var monitor=new JournalMonitor();var capture=new FakeCapture();var recognition=new JournalRecognitionFake();
            var recorder=new JournalRecorder(settings,monitor,sessions,capture,recognition,store);
            async Task Rejected(string label){try{await recorder.StartAsync();throw new Exception(label);}catch(InvalidOperationException){Check(!recorder.IsRecording,label);}}
            await Rejected("base consent gate");
            settings.Value=new AppSettings(true,Region:new ChatRegion(0,0,.5,.5),RecordingEnabled:true,RecordPrivate:true);
            await Rejected("journal consent gate");
            settings.Value=settings.Value with { JournalConsent=true, RecordingEnabled=false };
            await Rejected("recording preference gate");
            settings.Value=settings.Value with { RecordingEnabled=true, IsPaused=true };
            await Rejected("pause gate");
            settings.Value=settings.Value with { IsPaused=false, Region=new ChatRegion(-.1,0,.5,.5) };
            await Rejected("calibration gate");
            Check(recorder.Diagnostics.LastRecordingError?.Contains("chat-only region")==true,"failed recording start remains visible in diagnostics");
            settings.Value=settings.Value with { Region=new ChatRegion(0,0,.5,.5) };
            await Rejected("unconfirmed legacy calibration cannot start journal");
            settings.Value=settings.Value with { RecordingRegionConfirmed=true };capture.IsGameAvailable=false;
            await Rejected("visibility gate");
            capture.IsGameAvailable=true;
            await Rejected("session gate");
            var first=sessions.StartSession();
            var competing=recognition.StartAsync(first.Id);
            await Rejected("OCR test and journal cannot run concurrently");
            await recognition.StopAsync();await competing;
            await recorder.StartAsync();Check(recorder.IsRecording && recognition.IsRecording,"explicit start activates journal");
            var at=new DateTimeOffset(2026,11,18,12,0,0,TimeSpan.Zero);
            recognition.Emit("",at,error:"fixture engine error");
            Check(recorder.IsRecording && recorder.LastError=="fixture engine error","journal surfaces OCR engine failure without stopping controls");
            const string snapshot="[Alice] unclassified\n[Room] [Alice] hi\n[Tribe] [Bob] tribe\n< [Me] hello\n> [Bob] [Me] reply\nThanks to Me, we gathered 13 cheese!";
            recognition.Emit(snapshot,at);
            Check(recorder.LastError is null,"successful journal OCR clears engine error");
            Check(store.GetAll().Count==5 && store.GetAll().All(x=>x.SessionId==first.Id && x.RecognitionStatus==ParsingStatus.Parsed) && store.GetAll().Any(x=>x is { Sender:"Alice", Channel:null, Message:"unclassified" }),"unclassified player line persists without invented channel when all controls enabled");
            Check(recorder.Diagnostics is { CaptureCount:2, SuccessfulOcrCount:1, ParsedMessageCount:5, RejectedMessageCount:1, SavedMessageCount:5, LastRecordingError:"fixture engine error" },"recording diagnostics separate capture OCR parser rejection save and last error");
            recognition.Emit(snapshot,at.AddSeconds(1));
            Check(store.GetAll().Count==5 && recorder.Diagnostics.DuplicateCount==5,"repeated OCR snapshot does not duplicate database rows");
            recognition.Emit(snapshot.Replace("unclassified", "uncIassified", StringComparison.Ordinal), at.AddSeconds(1.25));
            Check(store.GetAll().Count==5 && recorder.Diagnostics.DuplicateCount==10 &&
                store.GetAll().Any(message => message.Message=="unclassified"),
                "a recognition variation does not create duplicate SQLite rows or rewrite the saved message");
            settings.Value=settings.Value with { RecordTribe=false };
            recognition.Emit(snapshot,at.AddSeconds(1.5));
            Check(store.GetAll().Count==5,"changing channel controls does not replay old visible messages");
            settings.Value=settings.Value with { RecordTribe=true };
            recognition.Emit("[Tribe] [Bob] tribe\n< [Me] hello\n> [Bob] [Me] reply\n> [Bob] [Me] reply",at.AddSeconds(2));
            Check(store.GetAll().Count==6,"new identical visible message is retained once");
            capture.IsGameAvailable=false;recognition.Emit("[Room] [Alice] hidden",at.AddSeconds(3),false);
            Check(store.GetAll().Count==6 && recorder.IsSuspended,"unavailable game suspends writes");
            capture.IsGameAvailable=true;settings.Value=settings.Value with { IsPaused=true };recognition.Emit("[Room] [Alice] paused",at.AddSeconds(4));
            Check(store.GetAll().Count==6 && recorder.IsSuspended,"pause blocks journal writes");
            settings.Value=settings.Value with { IsPaused=false, JournalConsent=false };recognition.Emit("[Room] [Alice] revoked",at.AddSeconds(5));
            Check(store.GetAll().Count==6,"revoked journal consent blocks writes");
            settings.Value=settings.Value with { JournalConsent=true };
            await recorder.StopAsync();Check(!recorder.IsRecording && !recognition.IsRecording,"explicit stop closes capture");
            await recorder.StartAsync();recognition.Emit("[Tribe] [Bob] tribe\n< [Me] hello\n> [Bob] [Me] reply\n> [Bob] [Me] reply",at.AddSeconds(6));
            Check(store.GetAll().Count==6,"recorder restart seeds duplicate history");
            settings.Value=settings.Value with { RecordTribe=false };recognition.Emit("[Tribe] [Bob] hidden\n[Alice] excluded unknown\n[Room] [Alice] new",at.AddSeconds(7));
            Check(store.GetAll().Count==7 && store.GetAll().Last().Channel==ChatChannel.Room && recorder.Diagnostics.RejectedMessageCount==2 && recorder.Diagnostics.LastRejectionReason?.Contains("Unclassified") == true,"disabled channel rejects unknown classification without inventing room label");
            monitor.SetRunning(false);Check(!recorder.IsRecording,"game termination stops recording");
            sessions.EndSession();var second=sessions.StartSession();monitor.SetRunning(true);
            await recorder.StartAsync();recognition.Emit("[Room] [Alice] new",at.AddSeconds(8));
            Check(store.GetAll().Count==8 && store.GetAll().Last().SessionId==second.Id,"new game session uses separate journal boundary");
            await recorder.StopAsync();
            var failingRecognition=new JournalRecognitionFake();var failing=new JournalRecorder(settings,monitor,sessions,capture,failingRecognition,new FailingJournalStore());
            await failing.StartAsync();failingRecognition.Emit("[Room] [Alice] stored?",at.AddSeconds(9));
            Check(!failing.IsRecording && failing.LastError?.Contains("disk failure fixture")==true,"database failure stops recording and reports error");
        }
        using(var reopened=new SqliteDatabase(path))
            Check(new SqliteJournalStore(reopened).GetAll().Count==8,"application restart preserves journal rows");
    }
    private sealed class SequenceCapture(byte[][] frames) : IChatRegionCapture
    {
        private int _next;
        public bool IsGameAvailable { get; set; } = true;
        public int Calls => _next;
        public Task<byte[]> CaptureAsync(ChatRegion region,CancellationToken ct)
        {
            var index=Interlocked.Increment(ref _next)-1;
            return Task.FromResult(frames[Math.Min(index,frames.Length-1)]);
        }
    }
    private sealed class FixtureEngine(byte[] first,byte[] second) : IOcrEngine
    {
        private readonly string _firstHash=Convert.ToHexString(SHA256.HashData(first));
        private readonly string _secondHash=Convert.ToHexString(SHA256.HashData(second));
        private int _active;
        public int Calls;
        public int MaxConcurrent;
        public string Status => "fixture OCR";
        public async Task<string> RecognizeAsync(byte[] png,CancellationToken ct)
        {
            var active=Interlocked.Increment(ref _active);
            MaxConcurrent=Math.Max(MaxConcurrent,active);
            Interlocked.Increment(ref Calls);
            try
            {
                await Task.Delay(30,ct);
                var hash=Convert.ToHexString(SHA256.HashData(png));
                return hash==_firstHash ? "[Room] [Alice] first\n> [FixtureFriend] [FixtureSelf=0000] hi" :
                    hash==_secondHash ? "[Room] [Alice] first\n> [FixtureFriend] [FixtureSelf=0000] hi\n[Tribe] [Bob] tribe" :
                    throw new InvalidOperationException("Unexpected fixture frame");
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }
    private static byte[] FixtureImage(string text,Color color)
    {
        using var bitmap=new Bitmap(300,90);
        using(var graphics=Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(25,28,35));
            using var brush=new SolidBrush(color);
            using var font=new Font("Arial",10f);
            graphics.DrawString(text,font,brush,2,2);
        }
        using var stream=new MemoryStream();
        bitmap.Save(stream,ImageFormat.Png);
        return stream.ToArray();
    }
    private static async Task FullPipelineIntegration()
    {
        var path=Path.Combine(Path.GetTempPath(),$"tfm-pipeline-{Guid.NewGuid():N}.db");
        var first=FixtureImage("[Room] [Alice] first",Color.White);
        var second=FixtureImage("[Tribe] [Bob] tribe",Color.Cyan);
        using(var database=new SqliteDatabase(path))
        {
            var store=new SqliteJournalStore(database);
            var sessions=new GameSessionService(new SqliteGameSessionStore(database));
            sessions.StartSession();
            var settings=new FakeSettings { Value=new AppSettings(true,Region:new ChatRegion(0,0,.5,.5),RecordingEnabled:true,JournalConsent:true,RecordingRegionConfirmed:true,RecordPrivate:true) };
            var capture=new SequenceCapture([first,first,second,second]);
            var engine=new FixtureEngine(first,second);
            var recognition=new ChatRecognitionService(settings,capture,engine);
            var recorder=new JournalRecorder(settings,new JournalMonitor(),sessions,capture,recognition,store);
            await recorder.StartAsync();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try
            {
                while(store.GetAll().Count<3) await Task.Delay(50,timeout.Token);
            }
            finally { await recorder.StopAsync(); }
            var saved=store.GetAll();
            Check(capture.Calls>=3 && engine.Calls==2 && engine.MaxConcurrent==1,"identical image frame skips OCR and recognition never overlaps");
            Check(recorder.Diagnostics is { CaptureCount: >= 3, SuccessfulOcrCount:2, DuplicateCount:2, SavedMessageCount:3 },"frame skip diagnostics distinguish captures OCR runs duplicates and saved rows");
            Check(saved.Count==3 && saved.Select(x=>x.Channel!.Value).Order().SequenceEqual(new[]{ChatChannel.Whisper,ChatChannel.Tribe,ChatChannel.Room}.Order()),"fixture OCR flows through parser and deduplication into SQLite");
            Check(saved.Single(x=>x.Channel==ChatChannel.Whisper) is { Sender:"FixtureFriend", Recipient:"FixtureSelf=0000", Direction:ChatDirection.Incoming },"whisper structure survives full pipeline");
            var browser=new ConversationBrowserViewModel(store);
            Check(browser.Conversations.Any(x=>x.Key=="private:FixtureFriend") && browser.Conversations.Any(x=>x.Key=="room:Alice") && browser.Conversations.Any(x=>x.Key=="tribe:Bob"),"conversation browser displays integrated fixture messages");
        }
        using var reopened=new SqliteDatabase(path);
        Check(new SqliteJournalStore(reopened).GetAll().Count==3,"integrated messages survive application restart");
    }
    private sealed class AutoCaptureFixture(byte[] acceptedCrop) : IAutomaticChatRegionCapture
    {
        private int _calls;
        public bool IsGameAvailable => true;
        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Interlocked.Increment(ref _calls) == 1 ? null : acceptedCrop);
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The automatic journal must never use the old manual crop.");
    }

    private static async Task AutomaticCapturePipeline()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tfm-auto-{Guid.NewGuid():N}.db");
        using var database = new SqliteDatabase(path);
        var store = new SqliteJournalStore(database);
        var sessions = new GameSessionService(new SqliteGameSessionStore(database));
        sessions.StartSession();
        var settings = new FakeSettings
        {
            Value = new AppSettings(HasAcceptedConsent: true, RecordingEnabled: true, JournalConsent: true, RecordPrivate: true,
                Region: new ChatRegion(.02, .58, .55, .25))
        };
        var crop = FixtureImage("[Room] [Alice] first", Color.White);
        var capture = new AutoCaptureFixture(crop);
        var engine = new FixtureEngine(crop, []);
        var recognition = new ChatRecognitionService(settings, capture, engine);
        var monitor = new JournalMonitor();
        var recorder = new JournalRecorder(settings, monitor, sessions, capture, recognition, store);
        var controller = new AutomaticJournalController(settings, monitor, sessions, capture, recognition, recorder);
        var rejected = new TaskCompletionSource<(bool suspended, int engineCalls, int rows)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.StateChanged += (_, _) =>
        {
            if (recorder.Diagnostics.CaptureOutcome == ChatCaptureOutcome.RegionUnverified)
                rejected.TrySetResult((recorder.IsSuspended, engine.Calls, store.GetAll().Count));
            if (recorder.Diagnostics.SavedMessageCount == 2) saved.TrySetResult();
        };
        try
        {
            await controller.CheckOnceAsync();
            Check(await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5)) == (true, 0, 0),
                "unidentified layouts suspend the journal without sending pixels to OCR or saving messages");
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(store.GetAll().Count == 2 && engine.Calls == 1 && !recorder.IsSuspended,
                "known layout resumes through OCR and SQLite with no manual crop confirmation");
        }
        finally { await recorder.StopAsync(); }
    }
    private sealed class FakeSettings : ISettingsStore { public AppSettings Value=new(); public AppSettings Load()=>Value; public void Save(AppSettings s)=>Value=s; }
    private sealed class FakeCapture : IChatRegionCapture { public bool IsGameAvailable {get;set;}=true; public byte[]? Image; public int Calls; public Task<byte[]> CaptureAsync(ChatRegion region,CancellationToken ct){Calls++;return Task.FromResult(Image??new byte[]{1,2,3});} }
    private static async Task GameVisibilityStart()
    {
        var capture=new FakeCapture { IsGameAvailable=false };
        var wait=GameVisibilityGate.WaitUntilVisibleAsync(capture,TimeSpan.FromSeconds(1));
        await Task.Delay(120);
        capture.IsGameAvailable=true;
        await wait;
        Check(capture.Calls==0,"pending start waits for game visibility without capturing other windows");
        capture.IsGameAvailable=false;
        try { await GameVisibilityGate.WaitUntilVisibleAsync(capture,TimeSpan.FromMilliseconds(150)); throw new Exception("visibility timeout gate"); }
        catch(InvalidOperationException) { Check(true,"pending start times out when game stays unavailable"); }
        using var cancel=new CancellationTokenSource(); cancel.Cancel();
        try { await GameVisibilityGate.WaitUntilVisibleAsync(capture,TimeSpan.FromSeconds(1),cancel.Token); throw new Exception("visibility cancellation gate"); }
        catch(OperationCanceledException) { Check(true,"pause or stop cancels pending start"); }
    }
    private sealed class FakeOcr : IOcrEngine { public string Status=>"fixture OCR"; public int Calls; public Task<string> RecognizeAsync(byte[] png,CancellationToken ct){Calls++;return Task.FromResult("Alice: hello\nBéatrice: bonjour");} }
    private static async Task RecognitionGates()
    {
        var settings=new FakeSettings();var capture=new FakeCapture();var ocr=new FakeOcr();var service=new ChatRecognitionService(settings,capture,ocr);
        try { await service.StartAsync(1); throw new Exception("consent gate"); } catch(InvalidOperationException) { Check(capture.Calls==0,"consent disabled"); }
        settings.Value=new AppSettings(true,false,false,false,new ChatRegion(-.1,0,.2,.2));
        try { await service.StartAsync(1); throw new Exception("region gate"); } catch(InvalidOperationException) { Check(capture.Calls==0,"invalid region"); }
        settings.Value=settings.Value with { Region=new ChatRegion(0,0,.5,.5),IsPaused=true };
        try { await service.StartAsync(1); throw new Exception("pause gate"); } catch(InvalidOperationException) { Check(capture.Calls==0,"paused"); }
        settings.Value=settings.Value with { IsPaused=false }; capture.IsGameAvailable=false;
        try { await service.StartAsync(1); throw new Exception("game gate"); } catch(InvalidOperationException) { Check(capture.Calls==0,"game unavailable"); }
        capture.IsGameAvailable=true;
        var observed=new TaskCompletionSource<RecognitionDiagnostic>();
        service.DiagnosticUpdated+=(_,d)=>observed.TrySetResult(d);
        var running=service.StartAsync(1);
        var diagnostic=await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(diagnostic.Text.Contains("Alice") && diagnostic.Text.Contains("Béatrice"),"multiple Unicode usernames and lines");
        Check(diagnostic.Duration>=TimeSpan.Zero && ocr.Calls==1,"recognition timing");
        settings.Value=settings.Value with { IsPaused=true };
        await Task.Delay(900);
        Check(ocr.Calls==1,"pause suspends recognition");
        settings.Value=settings.Value with { IsPaused=false }; capture.IsGameAvailable=false;
        await Task.Delay(600);
        capture.IsGameAvailable=true;
        using(var resumeTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(3)))
            while(ocr.Calls<2) await Task.Delay(30,resumeTimeout.Token);
        Check(ocr.Calls==2,"recognition resumes when Transformice becomes active and rechecks the first visible frame");
        await service.StopAsync(); await running;
    }
    private static void SyntheticFixtures()
    {
        var cases=new[]{("Alice: hello\nBéatrice: bonjour",Color.White,12f),("小鼠: blue",Color.Cyan,8f),("",Color.Yellow,10f)};
        foreach(var (text,color,size) in cases)
        {
            using var image=new Bitmap(300,90); using(var g=Graphics.FromImage(image)){g.Clear(Color.FromArgb(25,28,35)); using var brush=new SolidBrush(color); using var font=new Font("Arial",size); g.DrawString(text,font,brush,2,2);}
            using var stream=new MemoryStream(); image.Save(stream,ImageFormat.Png);
            var processed=TesseractOcrEngine.Preprocess(stream.ToArray());
            using var result=new Bitmap(new MemoryStream(processed));
            Check(result.Width==600 && result.Height==180,"synthetic fixture preprocessed: "+text);
        }
    }
    private static void CalibrationGeometryChecks()
    {
        var viewport=new System.Windows.Size(400,300);
        var image=new System.Windows.Size(800,400);
        var bounds=CalibrationGeometry.ImageBounds(viewport,image);
        Check(bounds.X==0 && bounds.Y==50 && bounds.Width==400 && bounds.Height==200,"calibration preview accounts for letterboxing and DPI-independent coordinates");
        var region=CalibrationGeometry.FromDrag(viewport,image,new System.Windows.Point(40,100),new System.Windows.Point(360,240));
        Check(region is { IsValid:true } && Math.Abs(region.X-.1)<.001 && Math.Abs(region.Y-.25)<.001 && Math.Abs(region.Width-.8)<.001 && Math.Abs(region.Height-.7)<.001,"drag selects the displayed game area at any scale");
        Check(CalibrationGeometry.FromDrag(viewport,image,new System.Windows.Point(40,10),new System.Windows.Point(360,240)) is null,"drag outside the game preview is rejected");
    }
    private static void AutomaticLayoutChecks()
    {
        foreach (var (width, height, stageHeight, panelY, tabs, whispers) in new[]
        {
            (1280, 720, 720, 480, false, false),
            (1920, 1080, 1080, 720, false, true),
            (1500, 950, 600, 245, true, false)
        })
        {
            int stageWidth = stageHeight * 4 / 3;
            int stageLeft = (width - stageWidth) / 2, stageTop = (height - stageHeight) / 2;
            int X(double ratio) => stageLeft + (int)Math.Round(ratio * stageWidth);
            int Y(double ratio) => stageTop + (int)Math.Round(ratio * stageHeight);
            using var bitmap = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.FromArgb(106, 116, 149));
            using var map = new SolidBrush(Color.FromArgb(101, 178, 221));
            graphics.FillRectangle(map, stageLeft, stageTop, stageWidth, stageHeight);
            using var wood = new SolidBrush(Color.FromArgb(62, 42, 29));
            graphics.FillRectangle(wood, stageLeft, stageTop + panelY, X(.604) - stageLeft, stageHeight - panelY);
            using var lip = new SolidBrush(Color.FromArgb(91, 61, 40));
            graphics.FillRectangle(lip, stageLeft, stageTop + panelY, X(.60) - stageLeft, 5);
            using var input = new SolidBrush(Color.FromArgb(40, 27, 18));
            graphics.FillRectangle(input, X(.09), Y(.964), X(.485) - X(.09), Y(.999) - Y(.964));
            graphics.FillRectangle(Brushes.Orange, X(.492), Y(.977), Math.Max(6, stageWidth / 105), 9);
            foreach (double left in new[] { .551, .578 })
                graphics.FillRectangle(Brushes.YellowGreen, X(left), Y(.977), Math.Max(6, stageWidth / 105), 9);
            int textLeft = X(tabs ? .126 : .01);
            using var ink = new Pen(whispers ? Color.FromArgb(230, 171, 142) : Color.FromArgb(0, 154, 154), 1);
            int glyphHeight = stageHeight / 62;
            for (int line = 0; line < 4; line++)
            {
                int y = stageTop + panelY + 10 + line * (glyphHeight + 5);
                int bracket = textLeft + (whispers ? glyphHeight : 0);
                if (whispers)
                {
                    graphics.DrawLine(ink, textLeft, y, textLeft + 5, y + glyphHeight / 2);
                    graphics.DrawLine(ink, textLeft + 5, y + glyphHeight / 2, textLeft, y + glyphHeight);
                }
                graphics.DrawLines(ink, [new System.Drawing.Point(bracket + 5,y),new(bracket,y),
                    new(bracket,y + glyphHeight),new(bracket + 5,y + glyphHeight)]);
                graphics.FillRectangle(Brushes.White, bracket + 8, y + 2, glyphHeight * 7, glyphHeight - 3);
                if (tabs)
                    graphics.FillRectangle(Brushes.LightPink, X(.014), y + 2, X(.075) - X(.014), glyphHeight - 3);
            }
            graphics.Flush();
            var region = ChatPanelLocator.Find(bitmap);
            Check(region is { } crop && crop.Left <= textLeft && crop.Left >= textLeft - 6 &&
                crop.Top >= stageTop + panelY && crop.Top < stageTop + panelY + 10 &&
                crop.Bottom <= Y(.964) && crop.Right < X(.604),
                $"automatic crop isolates chat at {width}x{height}, panel offset {panelY}, sidebar {tabs}, whispers {whispers} ({region})");
            graphics.FillRectangle(map, X(.483), Y(.968), X(.60) - X(.483), Y(1) - Y(.968));
            graphics.Flush();
            Check(ChatPanelLocator.Find(bitmap) is null, "automatic layout rejects a frame missing chat controls");
        }
    }

    private static void StructuredParsing()
    {
        var parser=new ChatMessageParser();
        var at=new DateTimeOffset(2026,11,18,12,0,0,TimeSpan.Zero);
        var parsed=parser.Parse("[Alice] hello\n[Béatrice] bonjour\n  second line\n小鼠: 你好",at);
        Check(parsed.Messages.Count==3 && parsed.Messages[1].Message=="bonjour\nsecond line","bracketed usernames, Unicode and multiline continuation");
        Check(parsed.Messages.All(x=>x.ObservedAt==at && x.Direction is null && x.Channel is null),"unknown direction and channel remain unknown");
        var whisperFixture=parser.Parse("< [FixtureSelf=0000] hello\nThanks to FixtureSelf, we gathered 13 cheese!\n*FixtureShaman is now your shaman, follow them!\n> [FixtureFriend] [FixtureSelf=0000] hi",at);
        Check(whisperFixture.Messages.Count==4 && whisperFixture.Messages[0] is { Username:"FixtureSelf=0000", Direction:ChatDirection.Outgoing, Channel:ChatChannel.Whisper, Recipient:null, ConversationUsername:null },"displayed outgoing whisper leaves undisplayed recipient unknown");
        Check(whisperFixture.Messages[3] is { Username:"FixtureFriend", Recipient:"FixtureSelf=0000", Direction:ChatDirection.Incoming, Channel:ChatChannel.Whisper, ConversationUsername:"FixtureFriend" },"displayed incoming whisper identifies sender, recipient and conversation");
        Check(whisperFixture.Messages[1].Status==ParsingStatus.SystemNotification && whisperFixture.Messages[2].Status==ParsingStatus.SystemNotification,"fixture cheese and shaman notices classified");
        var channels=parser.Parse("[Room] [Alice] hello\n[Tribe] [小鼠] 你好\n[Bob] plain",at);
        Check(channels.Messages[0].Channel==ChatChannel.Room && channels.Messages[1].Channel==ChatChannel.Tribe && channels.Messages[2].Channel is null,"room and tribe require explicit labels");
        var syntheticWhispers=parser.Parse("Whisper from [Zoë]: hello\nWhisper to [Zoë]: hi",at);
        Check(syntheticWhispers.Messages[0] is { Direction:ChatDirection.Incoming, ConversationUsername:"Zoë" } && syntheticWhispers.Messages[1] is { Direction:ChatDirection.Outgoing, Recipient:"Zoë", ConversationUsername:"Zoë" },"explicit synthetic whisper headers");
        var malformed=parser.Parse("?garbled\n[broken\n\n[Alice] okay\n  follow up",at);
        Check(malformed.UnrecognizedLineCount==2 && malformed.Messages.Count==1 && malformed.Messages[0].Message.Contains("follow up"),"malformed lines counted without inventing users");
        Check(parser.Parse("  \n",at).Messages.Count==0 && parser.Parse(null,at).UnrecognizedLineCount==0,"empty OCR is safe");
    }
    private static void SnapshotDeduplication()
    {
        var parser=new ChatMessageParser();var tracker=new ChatSnapshotTracker();var at=DateTimeOffset.UtcNow;
        ChatParseResult Parse(string s)=>parser.Parse(s,at);
        Check(tracker.Accept(Parse("[Alice] one\n[Bob] two")).Count==2,"initial snapshot accepts both messages");
        Check(tracker.Accept(Parse("[Alice] one\n[Bob] two")).Count==0 && tracker.DuplicateCount==2,"repeated snapshot skipped");
        Check(tracker.Accept(Parse("[Bob] two\n[Alice] three")).Single().Message=="three","scroll overlap accepts new tail");
        Check(tracker.Accept(Parse("[Alice] three\n[Alice] three")).Count==1,"identical repeated line in visible sequence accepted");
        Check(tracker.Accept(Parse("")).Count==0 && tracker.Accept(Parse("[Alice] three\n[Alice] three")).Count==0,"temporary OCR failure preserves overlap anchor");
        Check(tracker.Accept(Parse("[Alice] three\n  continuation")).Count==1,"multiline changed snapshot remains observable");
        tracker.Clear();Check(tracker.DuplicateCount==0 && tracker.Accept(Parse("[Bob] two")).Count==1,"clear resets duplicate history");

        const string first = "[Lee] .buy d4\n[Zoë] gift pls\n[Vin] best time for 01 grinders";
        const string misread = "[Lee] .buy d4\n[Zoë] gift pis\n[Vin] best time for 01 grinders\n[Zoë] rats";
        tracker.Clear();
        tracker.Accept(Parse(first));
        Check(tracker.Accept(Parse(misread)).Single().Message == "rats",
            "one misread letter does not replay the old lines around it");
        Check(tracker.Accept(Parse("[Zoë] gift pls\n[Vin] best time for 01 grinders\n[Zoë] rats\n[Sam] 10x10 who"))
            .Single().Message == "10x10 who", "correcting the same OCR misread on the next frame does not replay chat");

        tracker.Clear();
        tracker.Accept(Parse("[Lee] alpha\n[Zoë] bravo\n[Vin] charlie"));
        Check(tracker.Accept(Parse("[Lee] alpha\n[Vin] charlie\n[Sam] delta")).Single().Message == "delta",
            "one skipped OCR line preserves the surrounding overlap");
        Check(tracker.Accept(Parse("[Zoë] bravo\n[Vin] charlie\n[Sam] delta\n[Lee] echo")).Single().Message == "echo",
            "a previously seen line that OCR briefly missed is recognized on return");

        tracker.Clear();
        tracker.Accept(Parse(first));
        var repeated = tracker.Accept(Parse(misread + "\n[Vin] best time for 01 grinders"));
        Check(repeated.Select(x => x.Message).SequenceEqual(new[] { "rats", "best time for 01 grinders" }),
            "a deliberately repeated line at the tail survives recognition error reconciliation");

        tracker.Clear();
        tracker.Accept(Parse("[Zoë] gift pls"));
        Check(tracker.Accept(Parse("[Zoë] gift pis")).Count == 1,
            "an isolated lookalike message is accepted without unchanged anchor lines");

        tracker.Clear();
        tracker.Accept(Parse(first));
        Check(tracker.Accept(Parse("[Lee] .buy d4\n[Zoë] gift now\n[Vin] best time for 01 grinders")).Single().Message == "gift now",
            "a clearly different message between matched lines is still saved");
    }
    private sealed class FailingOcr : IOcrEngine
    {
        public string Status=>"fixture OCR";
        public Task<string> RecognizeAsync(byte[] png,CancellationToken ct)=>throw new InvalidOperationException("fixture engine error");
    }
    private static async Task RecognitionError()
    {
        var settings=new FakeSettings { Value=new AppSettings(true,false,false,false,new ChatRegion(0,0,.5,.5)) };
        var service=new ChatRecognitionService(settings,new FakeCapture(),new FailingOcr());
        var observed=new TaskCompletionSource<RecognitionDiagnostic>();
        service.DiagnosticUpdated+=(_,d)=>observed.TrySetResult(d);
        var running=service.StartAsync(1);
        var result=await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(result.Error=="fixture engine error","OCR errors reported without crash");
        await service.StopAsync(); await running;
    }
    private sealed class FakeMonitor : IProcessMonitor
    {
        public bool IsGameRunning { get; private set; }
        public bool IsMonitoring { get; private set; }
        public event EventHandler<bool>? GameRunningChanged;
        public Task StartAsync(CancellationToken ct=default){IsMonitoring=true;return Task.CompletedTask;}
        public Task StopAsync(CancellationToken ct=default){IsMonitoring=false;return Task.CompletedTask;}
        public void SetGameRunning(bool running){IsGameRunning=running;GameRunningChanged?.Invoke(this,running);}
    }
    private sealed class AutoJournalFake : IJournalRecorder
    {
        public bool IsRecording { get; private set; }
        public bool IsSuspended => false;
        public string? LastError => null;
        public JournalRecordingDiagnostics Diagnostics => new();
        public event EventHandler? StateChanged;
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public Task StartAsync() { Starts++; IsRecording=true; StateChanged?.Invoke(this,EventArgs.Empty); return Task.CompletedTask; }
        public Task StopAsync() { Stops++; IsRecording=false; StateChanged?.Invoke(this,EventArgs.Empty); return Task.CompletedTask; }
    }
    private static async Task AutomaticRecording()
    {
        var settings=new FakeSettings();
        var monitor=new FakeMonitor();
        var sessions=new GameSessionService(new FakeSessionStore());
        var capture=new FakeCapture();
        var recognition=new FakeRecognition();
        var journal=new AutoJournalFake();
        var automatic=new AutomaticJournalController(settings,monitor,sessions,capture,recognition,journal);
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording stays off without saved consent and preference");
        monitor.SetGameRunning(true); sessions.StartSession();
        settings.Value=new AppSettings(true,Region:new ChatRegion(0,0,.5,.5),RecordingEnabled:true);
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording requires separate journal consent");
        settings.Value=settings.Value with { JournalConsent=true, IsPaused=true };
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording honors pause before start");
        settings.Value=settings.Value with { IsPaused=false, Region=null };
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording requires saved calibration");
        settings.Value=settings.Value with { Region=new ChatRegion(0,0,.5,.5) };
        capture.IsGameAvailable=false;
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording waits for foreground game visibility");
        capture.IsGameAvailable=true;
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic recording refuses unconfirmed legacy crop");
        settings.Value=settings.Value with { RecordingRegionConfirmed=true };
        recognition.IsRecording=true;
        await automatic.CheckOnceAsync();
        Check(journal.Starts==0,"automatic journal does not interrupt an OCR test");
        recognition.IsRecording=false;
        await automatic.CheckOnceAsync(); await automatic.CheckOnceAsync();
        Check(journal.Starts==1 && journal.IsRecording,"opted-in journal starts once when visible game is active");
        capture.IsGameAvailable=false;
        await automatic.CheckOnceAsync();
        Check(journal.IsRecording,"brief game visibility loss leaves recorder suspended rather than restarting");
        capture.IsGameAvailable=true;
        await automatic.SuspendForOcrTestAsync(); await automatic.CheckOnceAsync();
        Check(!journal.IsRecording && journal.Stops==1,"opening OCR Test stops journal and suppresses automatic restart");
        automatic.ResumeAfterOcrTest(); await automatic.CheckOnceAsync();
        Check(journal.IsRecording && journal.Starts==2,"closing OCR Test restores automatic journal recording");
        settings.Value=settings.Value with { IsPaused=true };
        await automatic.CheckOnceAsync();
        Check(!journal.IsRecording && journal.Stops==2,"pause stops automatic journal recording");
        settings.Value=settings.Value with { IsPaused=false, RecordingEnabled=false };
        await automatic.CheckOnceAsync();
        Check(journal.Starts==2,"disabled recording preference prevents restart");
        settings.Value=settings.Value with { RecordingEnabled=true };
        await automatic.CheckOnceAsync();
        Check(journal.Starts==3,"resuming opted-in recording restarts without Start button");
        monitor.SetGameRunning(false);
        await automatic.CheckOnceAsync();
        Check(!journal.IsRecording && journal.Stops==3,"game termination stops automatic recording");
        monitor.SetGameRunning(true); sessions.StartSession();
        var restartedJournal=new AutoJournalFake();
        var restarted=new AutomaticJournalController(settings,monitor,sessions,capture,recognition,restartedJournal);
        await restarted.CheckOnceAsync();
        Check(restartedJournal.Starts==1,"saved preference resumes after application restart without manual Start");
    }
    private sealed class FakeStartup : IStartupManager { public void SetEnabled(bool enabled) { } }
    private sealed class FakeRecognition : IChatRecognitionService
    {
        public bool IsRecording { get; set; }
        public event EventHandler<RecognitionDiagnostic>? DiagnosticUpdated { add { } remove { } }
        public Task StartAsync(long id,CancellationToken ct=default){IsRecording=true;return Task.CompletedTask;}
        public Task StopAsync(CancellationToken ct=default){IsRecording=false;return Task.CompletedTask;}
    }
    private static bool OcrWindowBindings(out int consentRecovery)
    {
        var diagnosticPrivacy = false;
        var consentRecoveryChecks = 0;
        Exception? failure=null;
        var thread=new Thread(()=>
        {
            try
            {
                var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                foreach (var dictionary in new[] { "Dark", "Controls" })
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri($"/TFMChatLogger.App;component/Themes/{dictionary}.xaml", UriKind.Relative)
                    });
                JournalTheme.Apply(false);
                var settings=new FakeSettings();
                var capture=new FakeCapture { IsGameAvailable=true };
                var monitor=new FakeMonitor();
                var recognition=new FakeRecognition();
                var viewModel=new OcrTestViewModel(settings,monitor,new GameSessionService(new FakeSessionStore()),capture,new FakeOcr(),recognition,
                    delay:(_,_)=>Task.CompletedTask);
                var previousRegion=settings.Load().Region;
                viewModel.SetRegionFromSelection(new ChatRegion(.12,.34,.71,.52));
                Check(viewModel.X==12 && viewModel.Y==34 && viewModel.Width==71 && viewModel.Height==52 && Equals(settings.Load().Region,previousRegion),
                    "drag calibration updates rounded controls without silently changing saved settings");
                viewModel.SaveRegionCommand.Execute(null);
                Check(settings.Load().Region is { X:.12, Y:.34, Width:.71, Height:.52 },"calibration selection persists only after explicit save");
                Check(!settings.Load().RecordingRegionConfirmed,"saving a crop cannot silently authorize journal recording");
                viewModel.ConfirmRegionCommand.Execute(null);
                Check(!settings.Load().RecordingRegionConfirmed,"chat-only confirmation requires a successful selected-area preview");
                settings.Value=settings.Value with { HasAcceptedConsent=true };
                capture.Image=FixtureImage("[Alice] visible chat",Color.White);
                viewModel.PreviewSelectedRegionAsync().GetAwaiter().GetResult();
                Check(viewModel.Preview is not null,$"selected-area preview loads fixture image ({viewModel.Error})");
                viewModel.ConfirmRegionCommand.Execute(null);
                Check(settings.Load().RecordingRegionConfirmed,"explicit preview and confirmation authorize only the saved crop");
                viewModel.X=13; viewModel.SaveRegionCommand.Execute(null);
                Check(!settings.Load().RecordingRegionConfirmed,"changing calibration revokes prior chat-only confirmation");
                settings.Value=settings.Value with { IsPaused=true };
                viewModel.PreviewSelectedRegionAsync().GetAwaiter().GetResult();
                Check(viewModel.Error.Contains("Choose Resume",StringComparison.Ordinal) && !settings.Load().RecordingRegionConfirmed,
                    "paused calibration explains how to resume without confirming the region");
                settings.Value=settings.Value with { IsPaused=false };
                var window=new OcrTestWindow(viewModel);
                window.Show();
                window.UpdateLayout();
                MainWindow? shell=null;
                MainViewModel? mainVm=null;
                var journalPath=Path.Combine(Path.GetTempPath(),$"tfm-wpf-journal-{Guid.NewGuid():N}.db");
                using var journalDb=new SqliteDatabase(journalPath);
                    var journalStore=new SqliteJournalStore(journalDb);
                    var journalSession=new SqliteGameSessionStore(journalDb).Add(new GameSession(0,DateTimeOffset.UtcNow,null));
                    journalStore.AddIfNew(new JournalMessage(0,journalSession,"Me",null,"visible whisper",DateTimeOffset.UtcNow,
                        ChatChannel.Whisper,ChatDirection.Outgoing,ParsingStatus.Parsed,null,RecipientSource.Unknown,"wpf-fixture"));
                    var journalVm=new JournalViewModel(journalStore);
                    var journalWindow=new JournalWindow(journalVm){Owner=window};
                    journalWindow.Show();journalWindow.UpdateLayout();
                    Check(journalVm.Messages.Count==1 && journalVm.Conversations.Contains("Unresolved whispers"),"journal window binds persisted unresolved messages");
                    journalVm.SelectedConversation="Unresolved whispers";
                    Check(journalVm.Messages.Count==1,"unresolved whisper view remains accessible");
                    journalVm.SelectedMessage=journalVm.Messages[0];journalVm.AssociateWith="Zoë";journalVm.AssociateCommand.Execute(null);
                    Check(journalVm.Messages.Count==0 && journalStore.GetAll().Single().ConversationUsername=="Zoë","journal UI manually associates conversation partner");
                    journalWindow.Close();
                    journalStore.SetBookmarked(journalStore.GetAll().Single().Id,true);
                    var browser=new ConversationBrowserViewModel(journalStore);
                    Check(browser.Conversations.Any(x=>x.Section=="Recent conversations" && x.Key=="private:Zoë"),"main browser groups associated conversation");
                    Check(browser.Conversations.Any(x=>x.Section=="Bookmarks" && x.Key=="bookmarks:private:Zoë"),"bookmarked conversations appear in sidebar");
                    browser.SelectedConversation=browser.Conversations.Single(x=>x.Key=="bookmarks:private:Zoë");
                    Check(browser.Messages.Count==1 && browser.Messages[0].Record.IsBookmarked,"bookmarked conversation filters to saved messages");
                    Check(browser.Messages.Single().StatusLabel=="OCR · unverified","message bubble labels raw OCR as unverified");
                    browser.SearchText="visible";browser.Search();
                    Check(browser.Messages.Count==1 && browser.PageLabel.Contains("1 messages"),"main browser search and paging state");
                    browser.SelectedMessage=browser.Messages[0];
                    browser.CorrectionText="corrected in UI";browser.CorrectSelected();
                    Check(browser.SelectedMessage?.OriginalText=="visible whisper" && browser.SelectedMessage?.Record.Message=="corrected in UI","browser correction keeps original selected and visible");
                    settings.Value=new AppSettings(true,Region:new ChatRegion(0,0,.5,.5),RecordingEnabled:true,JournalConsent:true,RecordingRegionConfirmed:true,RecordPrivate:true);
                    var mainSessions=new GameSessionService(new SqliteGameSessionStore(journalDb));
                    mainSessions.StartSession();
                    var journalRecognition=new JournalRecognitionFake();
                    var mainJournal=new JournalRecorder(settings,monitor,mainSessions,capture,journalRecognition,journalStore);
                    mainVm=new MainViewModel(settings,monitor,mainSessions,new FakeStartup(),recognition,mainJournal,journalStore,browser,journalPath,"fixture OCR");
                    shell=new MainWindow(mainVm,viewModel,journalVm,mainJournal);
                    shell.Show();shell.UpdateLayout();
                    Check(Descendants<System.Windows.Controls.TabControl>(shell).Any() && Descendants<System.Windows.Controls.ListBox>(shell).Any(),"redesigned main window instantiates with browser controls");
                    var patreonFooter = (TextBlock)shell.FindName("PatreonFooter");
                    var patreonLink = (System.Windows.Documents.Hyperlink)shell.FindName("PatreonLink");
                    Check(patreonLink.NavigateUri.AbsoluteUri == "https://www.patreon.com/cw/Strelok933" &&
                        patreonFooter.IsVisible == mainVm.CanConfigurePatreonLink,
                        "the sidebar link uses the exact Patreon destination and respects build configuration");
                    Check(shell.FindName("Inspector") is System.Windows.FrameworkElement { Visibility:System.Windows.Visibility.Collapsed },
                        "message inspector starts collapsed");
                    var wooden = shell.TryFindResource("ReviewCheese") is not null;
                    var darkBackground = wooden ? System.Windows.Media.Color.FromRgb(0x3a,0x2d,0x25) :
                        System.Windows.Media.Color.FromRgb(0x16,0x1a,0x1e);
                    var lightBackground = wooden ? darkBackground : System.Windows.Media.Colors.White;
                    var supportingWindow = new JournalWindow(journalVm) { Owner = shell };
                    mainVm.UseLightTheme=true;
                    Check(shell.Background is System.Windows.Media.SolidColorBrush { Color:var light } && light==lightBackground &&
                        supportingWindow.Background is System.Windows.Media.SolidColorBrush { Color:var supportingLight } &&
                        supportingLight==System.Windows.Media.Colors.White && settings.Load().UseLightTheme,
                        "light theme updates the supporting window and the main palette follows the selected build");
                    mainVm.UseLightTheme=false;
                    Check(shell.Background is System.Windows.Media.SolidColorBrush { Color:var dark } && dark==darkBackground &&
                        supportingWindow.Background is System.Windows.Media.SolidColorBrush { Color:var supportingDark } &&
                        supportingDark==darkBackground, "dark theme restores the matching palettes");
                    supportingWindow.Close();
                    ((System.Windows.Controls.Primitives.ToggleButton)shell.FindName("FiltersToggle")).IsChecked=true;
                    PumpDispatcher(shell.Dispatcher.InvokeAsync(shell.UpdateLayout,
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle).Task);
                    var picker=Descendants<System.Windows.Controls.DatePicker>(shell).First();
                    VerifyJournalFilterPopup(picker, open => picker.IsDropDownOpen = open, "date filter");
                    var channelFilter=Descendants<System.Windows.Controls.ComboBox>(shell).First();
                    channelFilter.Focus();
                    VerifyJournalFilterPopup(channelFilter, open => channelFilter.IsDropDownOpen = open, "journal dropdown");
                    ((System.Windows.Controls.Primitives.ToggleButton)shell.FindName("FiltersToggle")).IsChecked=false;
                    Check(!Descendants<System.Windows.Controls.Button>(shell).Any(b=>b.Content is "Start Recording" or "Stop Recording"),
                        "main window omits manual recording buttons while retaining pause control");
                    Check(mainVm.PauseButtonLabel=="Pause" && !mainVm.IsPaused,"main window initially shows Pause action");
                    mainVm.TogglePauseCommand.Execute(null);
                    Check(mainVm.PauseButtonLabel=="Resume" && mainVm.IsPaused &&
                        mainVm.RecordingStatus.Contains("choose Resume",StringComparison.Ordinal) &&
                        mainVm.CalibrationAdvice.Contains("Choose Resume",StringComparison.Ordinal) &&
                        shell.TrayPauseText=="Resume" && shell.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal),
                        "paused recording shows a clear Resume action in main window and tray");
                    shell.UpdateLayout();
                    Check(Descendants<System.Windows.Controls.Button>(shell).Any(b=>Equals(b.Content,"Resume")),
                        "WPF renders Resume control while recording is paused");
                    mainVm.TogglePauseCommand.Execute(null);
                    Check(mainVm.PauseButtonLabel=="Pause" && !mainVm.IsPaused && shell.TrayPauseText=="Pause",
                        "resuming restores the Pause action");
                    var messageList=Descendants<System.Windows.Controls.ListBox>(shell).Single(x=>ReferenceEquals(x.ItemsSource,browser.Messages));
                    Check(messageList.ActualHeight>=300,"journal reserves most vertical space for readable messages");
                    var renderedMessage=Descendants<TextBlock>(messageList).Single(x=>SearchHighlightBehavior.GetText(x)=="corrected in UI");
                    var expectedMessageColor = wooden ? System.Windows.Media.Color.FromRgb(0xf0,0xe3,0xd1) :
                        System.Windows.Media.Color.FromRgb(0xea,0xf0,0xf3);
                    Check(renderedMessage.Foreground is System.Windows.Media.SolidColorBrush { Color:var messageColor } &&
                        messageColor==expectedMessageColor,"message text uses the readable dark-theme foreground");
                    shell.Width=790;
                    if (wooden)
                    {
                        var container = (System.Windows.Controls.ListBoxItem)messageList.ItemContainerGenerator.ContainerFromItem(browser.SelectedMessage)!;
                        var inspectAction = container.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>()
                            .Single(item => Equals(item.Header, "_Inspect message"));
                        inspectAction.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                    }
                    else
                    {
                        var inspectButton=Descendants<System.Windows.Controls.Button>(shell).Single(x=>Equals(x.ToolTip,"Message inspector"));
                        inspectButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                    shell.UpdateLayout();
                    Check(shell.FindName("Sidebar") is System.Windows.FrameworkElement { Visibility:System.Windows.Visibility.Collapsed } &&
                        shell.FindName("Inspector") is System.Windows.FrameworkElement { Visibility:System.Windows.Visibility.Visible },
                        "compact windows give conversation history room when the message inspector opens");
                    shell.Width=1110;
                    Check(mainVm.CompactRecordingStatus=="Waiting for game" && !mainVm.IsCaptureActive &&
                        shell.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal),"window and tray report the same idle status");
                    Check(monitor.IsMonitoring && shell.IsTrayVisible,"game monitor and tray remain active with the window open");
                    shell.Close();
                    Check(shell.WindowState==System.Windows.WindowState.Minimized && !shell.ShowInTaskbar && shell.IsTrayVisible && monitor.IsMonitoring,
                        "closing the main window minimizes to tray and preserves game monitoring");
                    Check(!mainVm.IsJournalVisible,"hidden journal skips background conversation refreshes");
                    monitor.SetGameRunning(true);
                    Check(shell.WindowState==System.Windows.WindowState.Minimized && mainVm.GameStatus=="Transformice is running",
                        "game launch updates status without reopening the main window");
                    shell.ShowFromExternal();
                    Check(shell.WindowState==System.Windows.WindowState.Normal && shell.ShowInTaskbar,
                        "explicit shortcut or tray Open restores the interface");
                    Check(mainVm.IsJournalVisible,"opening the main window resumes journal refreshes");
                    mainVm.ShowError("fixture error");
                    shell.UpdateLayout();
                    Check(Descendants<TextBlock>(shell).Any(x=>x.Name=="InlineError" && x.Text=="fixture error"),"errors appear in the main window outside Settings");
                    shell.ShowPage(1);
                    shell.UpdateLayout();
                    var supportSetting = (System.Windows.Controls.CheckBox)shell.FindName("PatreonLinkSetting");
                    Check(supportSetting.IsVisible == mainVm.CanConfigurePatreonLink, "a build without Patreon also hides its setting");
                    if (mainVm.CanConfigurePatreonLink)
                    {
                        supportSetting.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, false);
                        Check(!settings.Load().ShowPatreonLink && patreonFooter.Visibility == System.Windows.Visibility.Collapsed,
                            "the Settings checkbox hides the sidebar link");
                        supportSetting.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, true);
                        Check(settings.Load().ShowPatreonLink && patreonFooter.Visibility == System.Windows.Visibility.Visible,
                            "the Settings checkbox restores only the sidebar link");
                    }
                    var help = (System.Windows.Controls.Primitives.ToggleButton)shell.FindName("HowItWorksToggle");
                    var helpPanel = (System.Windows.FrameworkElement)shell.FindName("HowItWorksPanel");
                    Check(help.IsVisible && !helpPanel.IsVisible, "Settings help is visible as a collapsed toggle");
                    help.IsChecked = true;
                    shell.UpdateLayout();
                    Check(helpPanel.IsVisible && Descendants<TextBlock>(helpPanel).Any(label => label.Text.Contains("Nothing is uploaded")),
                        "Settings help expands to show the local storage note");
                    help.IsChecked = false;
                    shell.ShowPage(0);
                var diagnosticTextBox=Descendants<TextBox>(window).Single(x=>x.IsReadOnly);
                var binding=BindingOperations.GetBinding(diagnosticTextBox,TextBox.TextProperty);
                if(binding?.Mode!=BindingMode.OneWay) throw new InvalidOperationException("Recognized text binding must be OneWay.");
                foreach(var label in Descendants<TextBlock>(window))
                {
                    var output=BindingOperations.GetBinding(label,TextBlock.TextProperty);
                    if(output is not null && output.Mode!=BindingMode.OneWay) throw new InvalidOperationException("Diagnostic label binding must be OneWay.");
                }
                settings.Value=new AppSettings(true,false,false,false,new ChatRegion(0,0,.5,.5));
                recognition.IsRecording=true;
                var firstAt=new DateTimeOffset(2026,11,18,12,0,0,TimeSpan.Zero);
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("Alice: hello",TimeSpan.FromMilliseconds(1020),null,null,firstAt));
                Check(viewModel.Text=="Alice: hello" && viewModel.LastSuccessTimestamp==firstAt && viewModel.LastSuccessDuration==TimeSpan.FromMilliseconds(1020),"successful OCR result retained");
                Check(viewModel.StructuredMessages.Count==1 && viewModel.StructuredMessages[0].Username=="Alice","structured diagnostic preview populated");
                window.UpdateLayout();
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("Alice: hello",TimeSpan.FromMilliseconds(980),null,null,firstAt.AddSeconds(1)));
                Check(viewModel.StructuredMessages.Count==1 && viewModel.DuplicateCount==1,"diagnostic suppresses repeated snapshot");
                Check(viewModel.RecordingStatus.Contains("ACTIVE") && viewModel.CaptureStatus.Contains("Capturing"),"capture active state");
                Check(mainVm!.CompactRecordingStatus=="OCR test running" && mainVm.IsCaptureActive &&
                    shell!.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal) && mainVm.RecordingStatus=="OCR test active",
                    "main window and tray show OCR test running");
                Check(System.Windows.Application.Current.Windows.Cast<System.Windows.Window>().All(x=>x.Title is not "OCR Test Active" and not "Journal Recording Active"),"OCR test has no floating overlay window");
                capture.IsGameAvailable=false;
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("",TimeSpan.Zero,"Recognition suspended: game unavailable.",null,firstAt.AddSeconds(2),false));
                Check(viewModel.Text=="Alice: hello" && viewModel.LastSuccessTimestamp==firstAt.AddSeconds(1) && viewModel.LastSuccessDuration==TimeSpan.FromMilliseconds(980),"suspension preserves last successful result and timing");
                Check(viewModel.RecordingStatus=="● Test suspended" && viewModel.CaptureStatus.Contains("unavailable") && viewModel.EngineStatus=="fixture OCR","capture suspension separate from engine status");
                Check(!mainVm!.IsCaptureActive && shell!.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal),"tray shows suspended test without overlay");
                Check(mainVm!.RecordingStatus=="OCR test suspended","main window shows suspended test");
                Check(viewModel.StructuredMessages.Count==1 && viewModel.DuplicateCount==1,"suspension retains structured diagnostics");
                capture.IsGameAvailable=true;
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("",TimeSpan.FromMilliseconds(20),"Game window did not provide a capturable client image.",null,firstAt.AddSeconds(3),false));
                Check(viewModel.RecordingStatus=="● Test suspended" && viewModel.Text=="Alice: hello","capture failure shows suspended and retains result");
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("",TimeSpan.FromMilliseconds(50),"fixture engine error",null,firstAt.AddSeconds(3),true));
                Check(viewModel.RecordingStatus.Contains("ACTIVE") && viewModel.Error=="fixture engine error" && viewModel.LastSuccessDuration==TimeSpan.FromMilliseconds(980),"engine error leaves capture state separate");
                var secondAt=firstAt.AddSeconds(4);
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("Béatrice: bonjour",TimeSpan.FromMilliseconds(900),null,null,secondAt));
                Check(viewModel.RecordingStatus.Contains("ACTIVE") && viewModel.LastSuccessTimestamp==secondAt && viewModel.Text.Contains("Béatrice"),"capture resumes with new result");
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("Room announcement: new round\n[Room] [Bob] hi\n?noise",TimeSpan.FromMilliseconds(850),null,null,secondAt.AddSeconds(1)));
                Check(viewModel.StructuredMessages.Any(x=>x.Status==ParsingStatus.SystemNotification) && viewModel.UnrecognizedLineCount==1,"system notice and malformed line appear in diagnostics");
                viewModel.FilterSystemMessages=true;
                Check(viewModel.StructuredMessages.All(x=>x.Status!=ParsingStatus.SystemNotification),"system filter hides notices without deleting history");
                viewModel.FilterSystemMessages=false;
                Check(viewModel.StructuredMessages.Any(x=>x.Status==ParsingStatus.SystemNotification),"system filter can restore notices");
                viewModel.X=12.3456;
                viewModel.SaveRegionCommand.Execute(null);
                Check(viewModel.X==12.35 && settings.Value.Region?.X==0.1235,"calibration rounded to two percent decimals");
                var calibrationBox=Descendants<TextBox>(window).First(x=>!x.IsReadOnly);
                BindingOperations.GetBindingExpression(calibrationBox,TextBox.TextProperty)?.UpdateTarget();
                Check(calibrationBox.Text.Split('.',',').Last().Length==2,"calibration percentage displays two decimals");
                viewModel.ClearResultsCommand.Execute(null);
                Check(viewModel.Text=="" && viewModel.LastSuccessTimestamp is null && viewModel.LastSuccessDuration is null && viewModel.Timing=="No successful recognition yet","Clear Results resets diagnostic history");
                Check(viewModel.StructuredMessages.Count==0 && viewModel.DuplicateCount==0 && viewModel.UnrecognizedLineCount==0,"Clear Results resets structured diagnostic history");
                settings.Value=settings.Value with { HasAcceptedConsent=false };
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("[Alice] blocked",TimeSpan.Zero,null,null,secondAt.AddSeconds(2)));
                Check(viewModel.StructuredMessages.Count==0 && viewModel.Text=="","late OCR result cannot bypass revoked consent");
                settings.Value=settings.Value with { HasAcceptedConsent=true, IsPaused=true };
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("[Alice] blocked",TimeSpan.Zero,null,null,secondAt.AddSeconds(2)));
                Check(viewModel.StructuredMessages.Count==0,"late OCR result cannot bypass pause");
                settings.Value=settings.Value with { IsPaused=false };
                capture.IsGameAvailable=false;
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("[Alice] blocked",TimeSpan.Zero,null,null,secondAt.AddSeconds(2)));
                Check(viewModel.StructuredMessages.Count==0,"late OCR result cannot bypass game availability");
                recognition.IsRecording=false;
                viewModel.ApplyDiagnostic(new RecognitionDiagnostic("",TimeSpan.Zero,null,null,secondAt.AddSeconds(1)));
                Check(viewModel.RecordingStatus.Contains("STOPPED") && viewModel.CaptureStatus=="Capture stopped","capture stopped state");
                mainVm!.RefreshCalibrationStatus();
                Check(mainVm.CompactRecordingStatus=="Recording off" && shell!.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal),
                    "tray returns to idle after test stops");
                settings.Value=settings.Value with { HasAcceptedConsent=true, IsPaused=false, RecordingEnabled=true, JournalConsent=true, RecordingRegionConfirmed=true, RecordPrivate=true };
                mainVm.RefreshCalibrationStatus();
                capture.IsGameAvailable=true;
                SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
                PumpDispatcher(browser.RefreshAsync());
                Check(browser.Messages.Count==1 && browser.SelectedConversation?.Key=="bookmarks:private:Zoë","asynchronous browser refresh retains selected conversation on UI thread");
                var asyncBackup=Path.Combine(Path.GetTempPath(),$"tfm-async-backup-{Guid.NewGuid():N}.tfmbackup");
                PumpDispatcher(browser.CreateEncryptedBackupAsync(asyncBackup,"fixture-password-123"));
                Check(File.Exists(asyncBackup) && browser.Status.Contains("Encrypted backup saved"),"asynchronous encrypted backup completes without blocking WPF dispatcher");
                File.Delete(asyncBackup);
                PumpDispatcher(mainJournal.StartAsync());
                const string baseline = "[Room] [Fixture] visible during pause";
                journalRecognition.Emit(baseline,DateTimeOffset.UtcNow);
                journalRecognition.Emit(baseline + "\n[Alice] visible while recording",DateTimeOffset.UtcNow);
                for(var attempt=0;attempt<30 && !browser.Conversations.Any(x=>x.Key=="other:Alice");attempt++) PumpDispatcher(Task.Delay(30));
                Check(mainVm!.RecordingDiagnostics.SavedMessageCount==1 && journalStore.GetAll().Count==2,"new visible unclassified message is committed to the local journal");
                Check(browser.Conversations.Any(x=>x.Key=="other:Alice"),"conversation browser refreshes while recording remains active");
                browser.SelectedConversation=browser.Conversations.Single(x=>x.Key=="");
                for(var attempt=0;attempt<30 && browser.Messages.Count<2;attempt++) PumpDispatcher(Task.Delay(30));
                Check(browser.Messages.Count==2,"all-messages view displays newly saved chat without stopping recording");
                Check(mainVm.CompactRecordingStatus=="Recording" && mainVm.IsCaptureActive &&
                    shell.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal), "journal recording is active in both surfaces");
                var parsedMessage = browser.Messages.Single(message => message.Record.Sender=="Alice");
                var uncertain = parsedMessage with { Record = parsedMessage.Record with { RecognitionStatus=ParsingStatus.Unrecognized } };
                Check(!parsedMessage.HasStatusNote && uncertain.ShortStatus=="Uncertain OCR" && uncertain.AccessibleLabel.Contains("unverified"),
                    "normal rows omit the repetitive OCR label and uncertain rows retain a visible and accessible warning");
                var captureBeforeSuspension=mainVm.RecordingDiagnostics.CaptureCount;
                capture.IsGameAvailable=false;
                journalRecognition.Emit("",DateTimeOffset.UtcNow,available:false);
                PumpDispatcher(Task.Delay(30));
                Check(mainVm.CompactRecordingStatus=="Recording suspended" && !mainVm.IsCaptureActive &&
                    shell.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal) && shell.TrayPauseText=="Pause",
                    "foreground suspension leaves Pause available and uses one status in the window and tray");
                mainVm.TogglePauseCommand.Execute(null);
                var pausing = mainVm.CompactRecordingStatus == "Pausing" && shell.TrayPauseText == "Pausing";
                for (var attempt = 0; attempt < 25 && !mainVm.IsPaused; attempt++) PumpDispatcher(Task.Delay(20));
                Check(pausing && mainVm.CompactRecordingStatus=="Paused" && shell.TrayPauseText=="Resume" &&
                    shell.TrayStatusText.EndsWith(mainVm.CompactRecordingStatus,StringComparison.Ordinal),
                    "pause shows its transition and reports paused only after the journal stops");
                mainVm.TogglePauseCommand.Execute(null);
                PumpDispatcher(Task.Delay(30));
                Check(mainVm.CompactRecordingStatus=="Waiting for visible chat" && shell.TrayPauseText=="Pause",
                    "resume waits for a visible game without claiming capture is active");
                var settingsButton=(System.Windows.Controls.Button)shell.FindName("SettingsNav");
                settingsButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var tabs=(System.Windows.Controls.TabControl)shell.FindName("SettingsTabs");
                var diagnosticsTab=tabs.Items.Cast<System.Windows.Controls.TabItem>().Single(x=>Equals(x.Header,"Advanced"));
                tabs.SelectedItem=diagnosticsTab;
                PumpDispatcher(Task.Delay(30));
                shell.UpdateLayout();
                Check(mainVm.CalibrationSummary.Contains("Valid") && mainVm.DatabasePath==journalPath,"diagnostics expose saved calibration and actual database path");
                var metricTexts=LogicalDescendants<TextBlock>(diagnosticsTab).Where(x=>BindingOperations.GetBinding(x,TextBlock.TextProperty)?.Path.Path=="RecordingDiagnostics.CaptureCount").ToArray();
                Check(metricTexts.Length==1,"in-app recording diagnostics include captured frame binding");
                diagnosticsTab.DataContext=mainVm;
                BindingOperations.GetBindingExpression(metricTexts[0],TextBlock.TextProperty)?.UpdateTarget();
                Check(captureBeforeSuspension==2 && metricTexts[0].Text=="2","captured frame count renders in diagnostic panel");
                PumpDispatcher(mainJournal.StopAsync());
                for (int i=0; i<110; i++)
                    journalStore.AddIfNew(new JournalMessage(0,journalSession,"LongSidebarFixtureUsername",null,$"Fixture {i}\nSecond line",
                        DateTimeOffset.UtcNow.AddSeconds(i),ChatChannel.Room,null,ParsingStatus.Parsed,null,RecipientSource.Unknown,$"virtual-{i}"));
                var journalButton=(System.Windows.Controls.Button)shell.FindName("JournalNav");
                journalButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                browser.ClearSearch();
                PumpDispatcher(browser.RefreshAsync());
                PumpDispatcher(Task.Delay(60));
                shell.UpdateLayout();
                var scroller=Descendants<System.Windows.Controls.ScrollViewer>(messageList).First();
                var scrollBar=(System.Windows.Controls.Primitives.ScrollBar)scroller.Template.FindName("PART_VerticalScrollBar",scroller);
                scroller.ScrollToTop();
                PumpDispatcher(Task.Delay(30));
                scroller.PageDown();
                PumpDispatcher(Task.Delay(30));
                Check(scroller.VerticalOffset>0 && scrollBar.Visibility==System.Windows.Visibility.Visible && scrollBar.ActualWidth==12,
                    $"the shared journal scrollbar scrolls the viewport (rows={browser.Messages.Count}, offset={scroller.VerticalOffset}, " +
                    $"extent={scroller.ExtentHeight}, viewport={scroller.ViewportHeight}, bar={scrollBar.Visibility}/{scrollBar.ActualWidth})");
                Check(browser.Messages.Count==100 && Descendants<System.Windows.Controls.ListBoxItem>(messageList).Count()<100,
                    "the journal scrolls a bounded page and realizes fewer containers than rows");
                var longRow=browser.Conversations.Single(x=>x.DisplayName=="LongSidebarFixtureUsername");
                Check(!longRow.PreviewLine.Contains('\n') && longRow.PreviewLine.EndsWith(" Second line"),
                    "the sidebar fits multiline previews on one line");
                VerifyMenuWorkArea();
                window.Close();
                Check(true,"OCR Test window instantiates without read-only binding exception");
                diagnosticPrivacy = VerifyDiagnosticClearAndClose();
                var beforeConsentChecks = _passed;
                VerifyCaptureConsentRecovery();
                consentRecoveryChecks = _passed - beforeConsentChecks;
                app.Shutdown();
            }
            catch(Exception ex) { failure=ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if(failure is not null) throw new InvalidOperationException("OCR Test WPF runtime regression",failure);
        consentRecovery = consentRecoveryChecks;
        return diagnosticPrivacy;
    }
    private static IEnumerable<T> Descendants<T>(System.Windows.DependencyObject parent) where T:System.Windows.DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is T match) yield return match;
            foreach(var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static IEnumerable<T> LogicalDescendants<T>(System.Windows.DependencyObject parent) where T:System.Windows.DependencyObject
    {
        foreach(var item in System.Windows.LogicalTreeHelper.GetChildren(parent))
        {
            if(item is not System.Windows.DependencyObject child) continue;
            if(child is T match) yield return match;
            foreach(var nested in LogicalDescendants<T>(child)) yield return nested;
        }
    }
    private static void PumpDispatcher(Task task)
    {
        if(task.IsCompleted) { task.GetAwaiter().GetResult(); return; }
        var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame=new System.Windows.Threading.DispatcherFrame();
        task.ContinueWith(_=>dispatcher.BeginInvoke(()=>frame.Continue=false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static void VerifyJournalFilterPopup(System.Windows.Controls.Control control, Action<bool> request, string label)
    {
        control.ApplyTemplate();
        var popup = (System.Windows.Controls.Primitives.Popup)control.Template.FindName("PART_Popup", control);
        static bool Presented(System.Windows.Controls.Primitives.Popup value) => value.Child is { } child &&
            System.Windows.PresentationSource.FromVisual(child) is System.Windows.Interop.HwndSource { Handle: not 0 };
        try
        {
            request(true);
            WaitFor(() => popup.IsOpen && Presented(popup));
            Check(popup.IsOpen && Presented(popup), $"{label} opens in a native popup (loaded={control.IsLoaded}, " +
                $"open={popup.IsOpen}, owner active={System.Windows.Window.GetWindow(control)?.IsActive})");
        }
        finally
        {
            request(false);
            WaitFor(() => !Presented(popup));
        }

        static void WaitFor(Func<bool> completed)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!completed() && watch.Elapsed < TimeSpan.FromSeconds(2))
                PumpDispatcher(Task.Delay(15));
        }
    }
}
