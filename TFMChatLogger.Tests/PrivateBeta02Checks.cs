using System.Drawing;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using Wpf = System.Windows;
using Controls = System.Windows.Controls;
using Primitives = System.Windows.Controls.Primitives;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private sealed class PositionedCapture(bool hasViewportEvidence = true) : IAutomaticChatRegionCapture
    {
        public bool IsGameAvailable => true;
        public bool HasViewportEvidence => hasViewportEvidence;
        public Task<byte[]?> CaptureChatAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<byte[]> CaptureAsync(ChatRegion region, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static async Task HistoricalScrollAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tfm-scroll-{Guid.NewGuid():N}.db");
        using var db = new SqliteDatabase(path);
        var store = new SqliteJournalStore(db);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        var monitor = new JournalMonitor();
        var settings = new FakeSettings { Value = AuthorizedSettings() with { RecordInBackground = true } };
        var recognition = new JournalRecognitionFake();
        sessions.StartSession();
        var recorder = new JournalRecorder(settings, monitor, sessions, new PositionedCapture(), recognition, store);
        var time = DateTimeOffset.UnixEpoch;
        await recorder.StartAsync();
        try
        {
            Emit(30, ["anchor A", "anchor B"]);
            Check(store.GetAll().Count == 0, "recording startup baselines existing visible messages");
            Emit(10, ["anchor A", "anchor B", "fresh"]);
            Check(Saved("fresh"), "an ordered upward shift plus an appended message saves the new tail");
            Emit(10, ["archive X", "anchor A", "anchor B"]);
            Check(recorder.NeedsLatestChat && recorder.IsSuspended && Saved("fresh"), "reverse scroll suspends before historical messages can be saved");
            Emit(10, ["archive V", "archive W", "archive X"]);
            Check(recorder.NeedsLatestChat && Saved("fresh"), "rapid disjoint upward scrolling stays suspended");
            Emit(10, ["archive W", "archive X", "anchor A"]);
            Check(recorder.NeedsLatestChat && Saved("fresh"), "downward scrolling through history stays suspended");
            Emit(10, ["archive X", "anchor A", "anchor B", "arrived while browsing"]);
            Check(recorder.NeedsLatestChat && Saved("fresh"), "arrivals while browsing cannot reactivate ingestion");
            await recorder.StopAsync();
            await recorder.StartAsync();
            Emit(10, ["archive W", "archive X", "anchor A"]);
            Check(recorder.NeedsLatestChat && Saved("fresh"), "a recording restart in the same game session preserves a history hold");
            Emit(10, ["anchor A", "anchor B", "fresh"]);
            Check(!recorder.NeedsLatestChat && !recorder.IsSuspended && Saved("fresh"),
                "an exact return to the last live viewport resumes without resaving it");
            Emit(10, ["anchor B", "fresh", "fresh"]);
            Check(Saved("fresh", "fresh"), "an identical new submission after returning to live is kept separately");

            Emit(10, ["unknown X", "unknown Y"]);
            Emit(10, ["fresh", "fresh", "arrived during the gap"]);
            Check(recorder.NeedsLatestChat && Saved("fresh", "fresh"), "a changed return with uncertain overlap stays paused");
            recorder.ConfirmLatestChat();
            Emit(10, ["old callback"], captureTick: 1);
            Check(recorder.NeedsLatestChat && Saved("fresh", "fresh"), "a pre-confirmation capture cannot set the new baseline");
            Emit(10, ["fresh", "arrived during the gap"]);
            Check(!recorder.NeedsLatestChat && Saved("fresh", "fresh"), "confirmation takes a fresh baseline without backfill");
            Emit(10, ["fresh", "arrived during the gap", "fresh"]);
            Check(Saved("fresh", "fresh", "fresh"), "there is no permanent text-based duplicate rejection");
            Emit(10, ["fresh", "arrived during the gap", "fresh", "dimensions changed"], width: 640);
            Check(recorder.NeedsLatestChat && Saved("fresh", "fresh", "fresh"), "a changed crop size with unproven overlap pauses ingestion");
        }
        finally { await recorder.StopAsync(); }

        bool Saved(params string[] messages) => store.GetAll().Select(m => m.Message).SequenceEqual(messages);
        void Emit(int firstY, string[] lines, long? captureTick = null, int width = 450)
        {
            time = time.AddSeconds(1);
            var positions = lines.Select((_, i) => new ChatRowPosition(firstY + 20 * i, 14, width, 200))
                .Select((position, index) => (position, index)).ToDictionary(row => row.index, row => row.position);
            recognition.Emit(string.Join('\n', lines.Select(body => "[Room] [Fiction] " + body)), time,
                captureStartTick: captureTick ?? System.Diagnostics.Stopwatch.GetTimestamp(),
                roomRows: new RoomRowEvidence(new HashSet<int>(), new HashSet<int>(), Positions: positions));
        }
    }

    private static void PositionedRoomDeduplication()
    {
        var original = ReadFrame(28, "Milo#0472", "wait here");
        var reread = ReadFrame(6, "Mi1o#0472", "walt here", repeat: true);
        Check(original.Messages.All(message => message.Visual is not null) &&
              original.Messages[1].Visual!.InkFingerprint == reread.Messages[1].Visual!.InkFingerprint &&
              original.Messages[1].Visual!.Top - reread.Messages[1].Visual!.Top == 22,
            "the same verified row retains its ink fingerprint when chat scrolls and OCR text changes");
        var tracker = new ChatSnapshotTracker();
        tracker.Accept(original);
        var fresh = tracker.Accept(reread);
        Check(fresh is [{ Username: "Mi1o#0472", Message: "walt here" }] && tracker.DuplicateCount == 3,
            "visual overlap suppresses the changed read of the old row while preserving the newly repeated submission");

        tracker.Clear();
        tracker.Accept(original);
        var newPlayer = ReadFrame(6, "Mi1o#0472", "wait here", differentInk: true);
        Check(tracker.Accept(newPlayer).Any(message => message.Username == "Mi1o#0472"),
            "a similar player name and equal body remain separate when visible ink differs");

        tracker.Clear();
        tracker.Accept(original);
        var changedTag = ReadFrame(6, "Milo#0473", "wait here");
        Check(tracker.Accept(changedTag).Any(message => message.Username == "Milo#0473"),
            "a changed displayed account tag is never treated as a username variant");

        tracker.Clear();
        tracker.Accept(original);
        var wrongPosition = ReadFrame(6, "Mi1o#0472", "wait here", verticalDisplacement: 5);
        Check(tracker.Accept(wrongPosition).Any(message => message.Username == "Mi1o#0472"),
            "equal row ink outside the common scroll displacement is not suppressed");

        tracker.Clear();
        tracker.Accept(new ChatParseResult([original.Messages[1]], 0));
        Check(tracker.Accept(new ChatParseResult([reread.Messages[1]], 0)).Count == 1,
            "an isolated username variant cannot establish identity or be dropped as a duplicate");

        static ChatParseResult ReadFrame(int top, string name, string body, bool repeat = false, bool differentInk = false,
            int verticalDisplacement = 0)
        {
            using var bitmap = new Bitmap(320, 145);
            var words = new List<string> { WordLayoutHeader };
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.FromArgb(61, 42, 29));
                Row(1, top, "North", "ready at spawn", 97);
                Row(2, top + 22 + verticalDisplacement, name, body, differentInk ? 86 : 84);
                Row(3, top + 44, "Juniper", "meet at exit", 114);
                if (repeat) Row(4, top + 66, name, body, 84);

                void Row(int number, int y, string sender, string message, int width)
                {
                    using var teal = new SolidBrush(RoomNameColor);
                    using var pale = new SolidBrush(RoomBodyColor);
                    graphics.FillRectangle(teal, 3, y, 48, 14);
                    graphics.FillRectangle(pale, 56, y, width, 14);
                    words.Add($"5\t1\t1\t1\t{number}\t1\t3\t{y}\t48\t14\t95\t[{sender}]");
                    words.Add($"5\t1\t1\t1\t{number}\t2\t56\t{y}\t{width}\t14\t95\t{message}");
                }
            }
            var result = RoomOcrLayout.Read(string.Join('\n', words), bitmap, CancellationToken.None);
            return new ChatMessageParser().Parse(result.Text, DateTimeOffset.UnixEpoch, false, result.RoomRows);
        }
    }

    private static void WrappedRoomBoundaries()
    {
        var ordinary = ParseWrap(RoomBodyColor, 27);
        Check(ordinary.Messages is [{ Channel: ChatChannel.Room, Message: "continued at the edge\nnext: at the exit" }],
            "room wraps survive an OCR paragraph break and an ordinary colon at the start of the continuation");
        var cyan = ParseWrap(ShamanBodyColor, 27, shaman: true);
        Check(cyan.Messages is [{ Channel: ChatChannel.Room, Message: "continued at the edge\nnext: at the exit" }],
            "visually consecutive shaman wraps stay attached across OCR blocks");
        var privateInk = ParseWrap(WhisperColor, 27);
        var separated = ParseWrap(RoomBodyColor, 35);
        Check(privateInk.Messages[0].Message == "continued at the edge" &&
              separated.Messages[0].Message == "continued at the edge",
            "warm private ink and excessive physical gaps prevent cross-paragraph joins");
        var parser = new ChatMessageParser();
        var malformed = parser.Parse("[Fiction] line one\n\nnext: line three", DateTimeOffset.UnixEpoch, false,
            new RoomRowEvidence(new HashSet<int> { 0 }, new HashSet<int> { 2 }));
        Check(malformed.Messages[0].Message == "line one", "a skipped physical row cannot borrow room authorization");

        static ChatParseResult ParseWrap(Color following, int nextTop, bool shaman = false)
        {
            using var pixels = new Bitmap(320, 60);
            using (var graphics = Graphics.FromImage(pixels))
            {
                graphics.Clear(Color.FromArgb(62, 42, 29));
                using var name = new SolidBrush(RoomNameColor);
                using var body = new SolidBrush(shaman ? ShamanBodyColor : RoomBodyColor);
                using var continuation = new SolidBrush(following);
                graphics.FillRectangle(name, 3, 8, 48, 14);
                graphics.FillRectangle(body, 55, 8, 253, 14);
                graphics.FillRectangle(continuation, 3, nextTop, 120, 14);
            }
            var layout = WordLayoutHeader +
                "\n5\t1\t1\t1\t1\t1\t3\t8\t48\t14\t90\t[Fiction]" +
                "\n5\t1\t1\t1\t1\t2\t55\t8\t253\t14\t90\tcontinued at the edge" +
                $"\n5\t1\t2\t1\t1\t1\t3\t{nextTop}\t120\t14\t90\tnext: at the exit";
            var read = RoomOcrLayout.Read(layout, pixels, CancellationToken.None);
            return new ChatMessageParser().Parse(read.Text, DateTimeOffset.UnixEpoch, false, read.RoomRows);
        }
    }

    private static async Task SenderCorrectionsAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tfm-beta02-{Guid.NewGuid():N}.db");
        try
        {
            using (var beta01 = new SqliteDatabase(path))
            {
                var sessions = new GameSessionService(new SqliteGameSessionStore(beta01));
                var session = sessions.StartSession();
                var store = new SqliteJournalStore(beta01);
                store.AddIfNew(Row("Mi1o#0472", "first", ChatChannel.Room));
                store.AddIfNew(Row("Milo#0472", "second", ChatChannel.Room));
                using var downgrade = beta01.Connection.CreateCommand();
                downgrade.CommandText = "ALTER TABLE JournalMessages DROP COLUMN CorrectedSender; PRAGMA user_version=2;";
                downgrade.ExecuteNonQuery();

                JournalMessage Row(string sender, string message, ChatChannel channel) => new(0, session.Id, sender,
                    null, message, DateTimeOffset.UtcNow, channel, null, ParsingStatus.Parsed, null, RecipientSource.Unknown, message);
            }
            using (var beta02 = new SqliteDatabase(path))
            {
                var store = new SqliteJournalStore(beta02);
                var rows = store.GetAll();
                var id = rows.Single(row => row.Message == "first").Id;
                Check(rows.Count == 2 && store.GetConversations().Count == 2 && rows.All(row => row.CorrectedSender is null),
                    "Beta 01 migration preserves rows and keeps similar names separate");
                store.CorrectSender(id, "Milo#0472");
                Check(store.GetConversations() is [{ Key: "room:Milo#0472", MessageCount: 2 }] &&
                      store.Search(new JournalSearch(Text: "Mi1o#0472")).Messages is [{ Sender: "Mi1o#0472", DisplaySender: "Milo#0472" }],
                    "one explicit username correction groups its row and retains searchable OCR");

                var withPrivate = rows[0] with { Id = 0, Channel = ChatChannel.Whisper, Direction = ChatDirection.Incoming,
                    Recipient = "TestAccount", ConversationUsername = rows[0].Sender, EvidenceKey = "private-in" };
                var incoming = store.AddIfNew(withPrivate);
                var outgoing = store.AddIfNew(withPrivate with { Direction = ChatDirection.Outgoing,
                    Recipient = "DistinctPeer", ConversationUsername = "DistinctPeer", EvidenceKey = "private-out" });
                store.CorrectSender(incoming, "CorrectPeer");
                store.CorrectSender(outgoing, "CorrectSelf");
                Check(store.GetConversations().Any(row => row.Key == "private:CorrectPeer") &&
                      store.Search(new JournalSearch(ConversationKey: "private:DistinctPeer")).Messages
                          is [{ DisplaySender: "CorrectSelf", Recipient: "DistinctPeer", ConversationUsername: "DistinctPeer" }],
                    "manual sender correction moves a known incoming conversation and preserves the outgoing recipient");

                store.CorrectMessage(id, "edited first");
                var capture = new FakeCapture();
                var recognition = new JournalRecognitionFake();
                var sessions = new GameSessionService(new FakeSessionStore());
                sessions.StartSession();
                var recorder = new JournalRecorder(new FakeSettings { Value = AuthorizedSettings() }, new JournalMonitor(), sessions,
                    capture, recognition, store);
                await recorder.StartAsync();
                recognition.Emit("[Room] [Mi1o#0472] first\n[Room] [Milo#0472] second", DateTimeOffset.UtcNow);
                await recorder.StopAsync();
                Check(store.GetAll().Count == 4 && store.GetAll().Single(row => row.Id == id).Message == "edited first",
                    "restarting recognition seeds overlap from original OCR after manual username and text corrections");
            }
            using var reopened = new SqliteDatabase(path);
            var saved = new SqliteJournalStore(reopened);
            var corrected = saved.GetAll().Single(row => row.Message == "edited first");
            Check(corrected is { Sender: "Mi1o#0472", CorrectedSender: "Milo#0472", OriginalRecognizedText: "first" },
                "a correction and its original values survive reopening");
            saved.CorrectSender(corrected.Id, null);
            Check(saved.GetConversations().Any(row => row.Key == "room:Mi1o#0472") &&
                  saved.GetAll().Single(row => row.Id == corrected.Id) is { DisplaySender: "Mi1o#0472", CorrectedSender: null },
                "restoring OCR username reverses the grouping change without altering the body correction");
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    private static void RunPopupRegression()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var app = new Wpf.Application { ShutdownMode = Wpf.ShutdownMode.OnExplicitShutdown };
            try
            {
                foreach (var dictionary in new[] { "Dark", "Controls" })
                    app.Resources.MergedDictionaries.Add(new Wpf.ResourceDictionary
                    {
                        Source = new Uri($"/TFMChatLogger.App;component/Themes/{dictionary}.xaml", UriKind.Relative)
                    });
                JournalTheme.Apply(false);
                for (var cycle = 0; cycle < 8; cycle++)
                    VerifyMenuWorkArea(trace: cycle == 0);
            }
            catch (Exception exception) { failure = exception; }
            finally { app.Shutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("WPF popup regression", failure);
    }

    private static void VerifyMenuWorkArea(bool trace = false)
    {
        var work = Wpf.SystemParameters.WorkArea;
        var menu = new JournalContextMenu { Placement = Primitives.PlacementMode.Bottom };
        var opened = 0;
        var closed = 0;
        var submenu = new Controls.MenuItem { Header = "Export conversation" };
        submenu.Items.Add(new Controls.MenuItem { Header = "Fictional export format" });
        menu.Items.Add(submenu);
        menu.Items.Add(new Controls.Separator());
        menu.Items.Add(new Controls.MenuItem { Header = "Correct username" });
        var combo = new Controls.ComboBox { Width = 135, MaxDropDownHeight = 230 };
        for (int i = 0; i < 25; i++) combo.Items.Add("Fictional filter " + i);
        var datePicker = new Controls.DatePicker { Width = 135 };
        var anchor = new Controls.Button { Content = "Options", ContextMenu = menu };
        var panel = new Controls.StackPanel { HorizontalAlignment = Wpf.HorizontalAlignment.Right,
            VerticalAlignment = Wpf.VerticalAlignment.Bottom };
        panel.Children.Add(anchor);
        panel.Children.Add(combo);
        panel.Children.Add(datePicker);
        var window = new Wpf.Window { WindowStyle = Wpf.WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
            Left = work.Right - 180, Top = work.Bottom - 115, Width = 176, Height = 112, Content = panel };
        menu.Opened += (_, _) => { opened++; Snapshot("Opened"); };
        menu.Closed += (_, _) => { closed++; Snapshot("Closed"); };
        try
        {
            window.Show();
            SettleOwnerLayout();
            var monitor = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
            menu.PlacementTarget = anchor;
            var surface = OpenMenu("dark context menu");
            Check(Inside(surface) && Equals(surface.Background, window.FindResource("PanelBrush")),
                "dark context menu uses the journal theme across its entire reachable onscreen surface");
            submenu.IsSubmenuOpen = true;
            var submenuPopup = (Primitives.Popup)submenu.Template.FindName("PART_Popup", submenu);
            WaitUntil(() => IsPresented(submenuPopup.Child), "dark submenu");
            Check(submenuPopup.IsOpen && submenuPopup.Child is Controls.Border child && Inside(child) &&
                  Equals(child.Background, window.FindResource("PanelBrush")),
                "context submenu uses the dark palette and fits at the right screen edge");
            submenu.IsSubmenuOpen = false;
            WaitUntil(() => Wpf.PresentationSource.FromVisual(submenuPopup.Child) is null, "dark submenu close");
            CloseMenu("dark context menu close");

            combo.IsDropDownOpen = true;
            var dropdown = (Primitives.Popup)combo.Template.FindName("PART_Popup", combo);
            WaitUntil(() => IsPresented(dropdown.Child), "channel dropdown");
            Check(dropdown.IsOpen && dropdown.Child is Wpf.FrameworkElement options && Inside(options) &&
                  options.ActualHeight <= combo.MaxDropDownHeight + 1,
                "long journal dropdown remains scrollable within the bottom-right work area");
            combo.IsDropDownOpen = false;
            WaitUntil(() => Wpf.PresentationSource.FromVisual(dropdown.Child) is null, "channel dropdown close");

            datePicker.IsDropDownOpen = true;
            var calendar = (Primitives.Popup)datePicker.Template.FindName("PART_Popup", datePicker);
            WaitUntil(() => IsPresented(calendar.Child), "date dropdown");
            Check(calendar.IsOpen && calendar.Child is Wpf.FrameworkElement days && Inside(days),
                "date dropdown remains inside the work area near the bottom-right corner");
            datePicker.IsDropDownOpen = false;
            WaitUntil(() => Wpf.PresentationSource.FromVisual(calendar.Child) is null, "date dropdown close");

            JournalTheme.Apply(true);
            Snapshot("applied light theme");
            // A real input event follows the palette change after WPF has
            // processed its layout work. Reproduce that boundary before opening.
            SettleOwnerLayout();
            Snapshot("light owner layout settled");
            var lightSurface = OpenMenu("light context menu");
            var actualColor = (lightSurface.Background as System.Windows.Media.SolidColorBrush)?.Color;
            var expectedColor = ((System.Windows.Media.SolidColorBrush)window.FindResource("PanelBrush")).Color;
            Check(Inside(lightSurface) && actualColor == expectedColor && expectedColor.R == 245,
                $"context menu also applies the light palette (menu={actualColor}, theme={expectedColor}, opened={opened}, isOpen={menu.IsOpen})");
            submenu.IsSubmenuOpen = true;
            var lightSubmenu = (Primitives.Popup)submenu.Template.FindName("PART_Popup", submenu);
            WaitUntil(() => IsPresented(lightSubmenu.Child), "light submenu");
            Check(lightSubmenu.IsOpen && lightSubmenu.Child is Controls.Border lightChild && Inside(lightChild) &&
                  Equals(lightChild.Background, window.FindResource("PanelBrush")),
                "context submenu uses the light palette and fits at the right screen edge");
            submenu.IsSubmenuOpen = false;
            WaitUntil(() => Wpf.PresentationSource.FromVisual(lightSubmenu.Child) is null, "light submenu close");
            CloseMenu("light context menu close");

            bool Inside(Wpf.FrameworkElement element)
            {
                if (!IsPresented(element)) return false;
                var start = element.PointToScreen(new Wpf.Point(0, 0));
                var end = element.PointToScreen(new Wpf.Point(element.ActualWidth, element.ActualHeight));
                return start.X >= monitor.Left - 2 && start.Y >= monitor.Top - 2 &&
                       end.X <= monitor.Right + 2 && end.Y <= monitor.Bottom + 2;
            }
        }
        finally
        {
            window.Close();
            JournalTheme.Apply(false);
        }

        void SettleOwnerLayout() => PumpDispatcher(window.Dispatcher.InvokeAsync(window.UpdateLayout,
            Wpf.Threading.DispatcherPriority.ApplicationIdle).Task);

        Controls.Border OpenMenu(string stage)
        {
            var next = opened + 1;
            menu.IsOpen = true;
            WaitUntil(() => opened >= next && menu.IsOpen && IsPresented(
                menu.Template?.FindName("MenuSurface", menu) as Wpf.FrameworkElement), stage);
            Snapshot(stage);
            return (Controls.Border)menu.Template.FindName("MenuSurface", menu);
        }

        void CloseMenu(string stage)
        {
            var next = closed + 1;
            menu.IsOpen = false;
            WaitUntil(() => closed >= next && Wpf.PresentationSource.FromVisual(menu) is null, stage);
        }

        void WaitUntil(Func<bool> ready, string stage)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(2))
                PumpDispatcher(Task.Delay(10));
            if (!ready())
            {
                Snapshot(stage, force: true);
                throw new InvalidOperationException($"Timed out waiting for the WPF {stage}.");
            }
        }

        static bool IsPresented(Wpf.UIElement? visual) =>
            visual is Wpf.FrameworkElement { IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } &&
            Wpf.PresentationSource.FromVisual(visual) is Wpf.Interop.HwndSource { Handle: not 0 };

        void Snapshot(string stage, bool force = false)
        {
            if (!trace && !force) return;
            var source = Wpf.PresentationSource.FromVisual(menu) as Wpf.Interop.HwndSource;
            var popup = Wpf.LogicalTreeHelper.GetParent(menu) as Primitives.Popup;
            Console.WriteLine($"{stage}: opened={opened}, closed={closed}, menu={menu.IsOpen}, popup={popup?.IsOpen}, " +
                $"handle={source?.Handle}, visible={menu.IsVisible}, brush={menu.Background}, owner={anchor.TryFindResource("PanelBrush")}, " +
                $"dialogActive={window.IsActive}");
        }
    }
}
