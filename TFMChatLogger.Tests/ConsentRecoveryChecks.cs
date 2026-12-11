using Microsoft.Data.Sqlite;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static void VerifyCaptureConsentRecovery()
    {
        var directory = Directory.CreateTempSubdirectory("tfm-consent-recovery-");
        var path = Path.Combine(directory.FullName, "fixture.db");
        try
        {
            using (var db = new SqliteDatabase(path))
            {
                var settings = new SqliteSettingsStore(db);
                var (window, controller, journal) = CreateConsentWindow(db, settings);
                window.Show();
                window.UpdateLayout();
                Check(!((Button)window.FindName("SettingsNav")).IsEnabled &&
                    ((CheckBox)window.FindName("CaptureConsentCheck")).IsVisible &&
                    !((Button)window.FindName("ContinueConsentButton")).IsEnabled,
                    "first launch still requires explicit capture consent");
                var model = (MainViewModel)window.DataContext;
                var agreement = (System.Windows.Controls.TextBlock)((CheckBox)window.FindName("CaptureConsentCheck")).Content;
                PumpDispatcher(controller.CheckOnceAsync());
                Check(model.ConsentDescription.Contains("automatically saves") && model.ConsentDescription.Contains("behind other windows") &&
                    agreement.Text.Contains("background") && journal.Starts == 0,
                    "first-run consent describes automatic saving and background capture before recording can start");
                SetChecked(window, "CaptureConsentCheck");
                PumpDispatcher(InvokeConsentButtonAsync(window, "ContinueConsentButton"));
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.IsRecording && journal.Starts == 1 && settings.Load() is
                    {
                        HasAcceptedConsent: true, CaptureConsentAt: not null, JournalConsent: true, JournalConsentAt: not null,
                        RecordingEnabled: true, RecordInBackground: true, RecordPrivate: false, PrivateConsentAt: null,
                        StartWithWindows: false
                    }, "affirmative first-run consent enables automatic background recording and leaves private saving off");
                window.ShowPage(1);
                window.UpdateLayout();
                Check(((CheckBox)window.FindName("JournalConsentCheck")).IsChecked == true &&
                    ((CheckBox)window.FindName("AutomaticRecordingCheck")).IsChecked == true &&
                    ((CheckBox)window.FindName("BackgroundRecordingCheck")).IsChecked == true &&
                    ((CheckBox)window.FindName("PrivateRecordingCheck")).IsChecked == false &&
                    ((CheckBox)window.FindName("WindowsStartupCheck")).IsChecked == false,
                    "the five checkboxes reflect persisted first-run decisions");
                PumpDispatcher(journal.StopAsync());
                window.Hide();
            }

            using (var db = new SqliteDatabase(path))
            {
                var settings = new SqliteSettingsStore(db);
                var (window, controller, journal) = CreateConsentWindow(db, settings);
                if (AppLaunchPolicy.ShouldOpenWindow(["--tray"])) window.Show();
                PumpDispatcher(controller.CheckOnceAsync());
                Check(!window.IsVisible && window.IsTrayVisible && journal.IsRecording && settings.Load() is
                    { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true, RecordInBackground: true, RecordPrivate: false },
                    "reopening the same journal in the tray starts with the persisted approvals and defaults");
                window.ShowFromExternal();
                PumpDispatcher(InvokeConsentButtonAsync(window, "SettingsNav"));
                var model = (MainViewModel)window.DataContext;
                model.StartWithWindows = true;
                model.RecordInBackground = false;
                model.RecordingEnabled = false;
                PumpDispatcher(controller.CheckOnceAsync());
                Check(!journal.IsRecording, "turning off automatic recording stops the recorder");
                ((MainViewModel)window.DataContext).TogglePauseCommand.Execute(null);
                window.Hide();
            }

            using (var db = new SqliteDatabase(path))
            {
                var settings = new SqliteSettingsStore(db);
                var (window, controller, journal) = CreateConsentWindow(db, settings);
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.Starts == 0 && settings.Load() is
                    { HasAcceptedConsent: true, JournalConsent: true, IsPaused: true, RecordingEnabled: false,
                      RecordInBackground: false, StartWithWindows: true },
                    "restart respects Pause and both disabled options while retaining the existing authorization");
                window.ShowFromExternal();
                PumpDispatcher(InvokeConsentButtonAsync(window, "SettingsNav"));
                ((MainViewModel)window.DataContext).TogglePauseCommand.Execute(null);
                SetChecked(window, "AutomaticRecordingCheck");
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.IsRecording && journal.Starts == 1 && !settings.Load().RecordInBackground,
                    "explicitly enabling automatic recording keeps background capture off");

                PumpDispatcher(InvokeConsentButtonAsync(window, "CaptureConsentButton"));
                PumpDispatcher(controller.CheckOnceAsync());
                Check(!journal.IsRecording && journal.Starts == 1 && settings.Load() is
                    {
                        HasAcceptedConsent: false, CaptureConsentAt: null, CaptureConsentWithdrawn: true,
                        JournalConsent: false, JournalConsentAt: null, RecordingEnabled: false, RecordInBackground: false, RecordPrivate: false,
                        PrivateConsentAt: null
                    }, "withdrawal stops recording and clears the persisted authorizations");
                Check((string)((Button)window.FindName("CaptureConsentButton")).Content == "Allow capture" &&
                    ((Button)window.FindName("CaptureConsentButton")).IsEnabled &&
                    !((CheckBox)window.FindName("JournalConsentCheck")).IsEnabled &&
                    !((CheckBox)window.FindName("AutomaticRecordingCheck")).IsEnabled,
                    "withdrawal keeps Settings usable with recording controls disabled");
                PumpDispatcher(InvokeConsentButtonAsync(window, "CaptureConsentButton"));
                Check(!((Button)window.FindName("ContinueConsentButton")).IsEnabled &&
                    !((Button)window.FindName("SettingsNav")).IsEnabled &&
                    !settings.Load().HasAcceptedConsent, "opening the renewal prompt leaves consent unchecked and recording disarmed");
                PumpDispatcher(InvokeConsentButtonAsync(window, "CancelConsentButton"));
                Check(((Button)window.FindName("CaptureConsentButton")).IsEnabled && !settings.Load().HasAcceptedConsent,
                    "cancelling the renewal prompt returns to Settings without granting capture");
                window.Hide();
            }

            using (var db = new SqliteDatabase(path))
            {
                var settings = new SqliteSettingsStore(db);
                var (window, controller, journal) = CreateConsentWindow(db, settings);
                if (AppLaunchPolicy.ShouldOpenWindow(["--tray"])) window.Show();
                PumpDispatcher(controller.CheckOnceAsync());
                Check(!window.IsVisible && window.IsTrayVisible && journal.Starts == 0 &&
                    settings.Load() is { HasAcceptedConsent: false, CaptureConsentWithdrawn: true },
                    "a fresh launch from the persisted withdrawn profile stays in the tray with recording off");
                window.ShowFromExternal();
                PumpDispatcher(InvokeConsentButtonAsync(window, "SettingsNav"));
                PumpDispatcher(InvokeConsentButtonAsync(window, "CaptureConsentButton"));
                Check(!((Button)window.FindName("ContinueConsentButton")).IsEnabled,
                    "opening from the tray allows an explicit unchecked renewal prompt");
                SetChecked(window, "CaptureConsentCheck");
                PumpDispatcher(InvokeConsentButtonAsync(window, "ContinueConsentButton"));
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.Starts == 0 && settings.Load() is
                    {
                        HasAcceptedConsent: true, CaptureConsentAt: not null, CaptureConsentWithdrawn: false,
                        JournalConsent: false, RecordingEnabled: false, RecordInBackground: false, RecordPrivate: false
                    }, "renewing capture consent alone leaves both recording options and private saving off");
                SetChecked(window, "JournalConsentCheck");
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.Starts == 0, "renewing journal permission alone leaves automatic recording off");
                SetChecked(window, "AutomaticRecordingCheck");
                PumpDispatcher(controller.CheckOnceAsync());
                Check(journal.IsRecording && journal.Starts == 1,
                    "recording resumes only after capture, journal permission and automatic recording are explicitly enabled");
                PumpDispatcher(journal.StopAsync());
                window.Hide();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    private static (MainWindow Window, AutomaticJournalController Controller, AutoJournalFake Journal)
        CreateConsentWindow(SqliteDatabase db, SqliteSettingsStore settings)
    {
        var store = new SqliteJournalStore(db);
        var sessions = new GameSessionService(new SqliteGameSessionStore(db));
        var monitor = new FakeMonitor();
        var capture = new PositionedCapture();
        var recognition = new FakeRecognition();
        var journal = new AutoJournalFake();
        var browser = new ConversationBrowserViewModel(store);
        var main = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition, journal, store, browser);
        var diagnostic = new OcrTestViewModel(settings, monitor, sessions, capture, new FakeOcr(), recognition);
        var window = new MainWindow(main, diagnostic, new JournalViewModel(store, loadImmediately: false), journal);
        browser.EnableAsyncReads = false;
        monitor.SetGameRunning(true);
        return (window, new AutomaticJournalController(settings, monitor, sessions, capture, recognition, journal), journal);
    }

    private static async Task InvokeConsentButtonAsync(MainWindow window, string name)
    {
        var button = (Button)window.FindName(name);
        var peer = new ButtonAutomationPeer(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        await button.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void SetChecked(MainWindow window, string name) =>
        ((CheckBox)window.FindName(name)).SetCurrentValue(ToggleButton.IsCheckedProperty, true);
}
