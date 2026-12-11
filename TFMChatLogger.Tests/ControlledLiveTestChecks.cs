using System.Windows;
using TFMChatLogger.App;
using TFMChatLogger.Core;
using TFMChatLogger.Infrastructure;

namespace TFMChatLogger.Tests;

public static partial class Program
{
    private static void ControlledLiveTestAuthorization()
    {
        var directory = Directory.CreateTempSubdirectory("tfm-live-approval-");
        try
        {
            using var database = new SqliteDatabase(Path.Combine(directory.FullName, "fixture.db"));
            VerifyControlledLiveTest(new SqliteJournalStore(database));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            directory.Delete(recursive: true);
        }
    }

    private static void VerifyControlledLiveTest(IJournalBrowserStore store)
    {
        var clock = new FixtureClock(DateTimeOffset.UnixEpoch);
        var blockedByOtherLogger = true;
        DateTimeOffset? issuedUntil = null;
        var approval = new ControlledGameplayApproval(() =>
        {
            if (blockedByOtherLogger) throw new InvalidOperationException("Exit the other logger.");
        }, authorized: until => issuedUntil = until, timeProvider: clock);
        var settings = new FakeSettings();
        var recognition = new JournalRecognitionFake();
        var monitor = new JournalMonitor();
        var sessions = new GameSessionService(new FakeSessionStore());
        var capture = new PositionedCapture();
        var journal = new JournalRecorder(settings, monitor, sessions, capture, recognition, store);
        var vm = new MainViewModel(settings, monitor, sessions, new FakeStartup(), recognition, journal, store,
            new ConversationBrowserViewModel(store),
            capture: capture, canChangeStartup: false);
        vm.ConfigureLiveTest(approval);
        vm.AuthorizeLiveTest();
        Check(!approval.CaptureAllowed && !settings.Value.HasAcceptedConsent && !vm.CanStartLiveTest && !vm.CanPause,
            "In-app test approval cannot replace initial capture consent or display Pause while disarmed");
        vm.ConsentChecked = true;
        vm.AcceptConsentCommand.Execute(null);
        vm.AuthorizeLiveTest();
        Check(!approval.CaptureAllowed && !settings.Value.JournalConsent && !settings.Value.RecordingEnabled &&
            vm.JournalError.Contains("other logger"), "A conflicting instance leaves the test and local recording disarmed");
        blockedByOtherLogger = false;
        try { approval.Authorize(() => throw new InvalidOperationException("journal setting failed")); }
        catch (InvalidOperationException) { /* Expected. */ }
        Check(!approval.Armed && issuedUntil is null, "A failed journal authorization leaves the live-test gate closed");
        vm.AuthorizeLiveTest();
        Check(approval.CaptureAllowed && issuedUntil == clock.Now.AddMinutes(12) &&
            settings.Value is { HasAcceptedConsent: true, JournalConsent: true, RecordingEnabled: true, RecordPrivate: false } &&
            settings.Value.JournalConsentAt.HasValue, "Confirmed live test grants separate journal consent and a bounded permit");
        Check(vm.CanPause && vm.StartLiveTestVisibility == Visibility.Collapsed &&
            vm.CompactRecordingStatus == "Live test authorized", "Live-test controls switch to Pause after explicit approval");
        clock.Now += TimeSpan.FromMinutes(12);
        vm.RefreshLiveTest();
        vm.AuthorizeLiveTest();
        Check(!approval.CaptureAllowed && !vm.CanPause && vm.CompactRecordingStatus == "Live test expired",
            "The permit expires without allowing a second approval in the same run");
        Check(approval.TakeExpiration() && !approval.TakeExpiration() && !approval.CaptureAllowed &&
            vm.LiveTestHelpVisibility == Visibility.Visible && vm.LiveTestWindowTitle.Contains("Expired"),
            "An elapsed approval produces a single expiry transition with a visible explanation");
        clock.Now -= TimeSpan.FromMinutes(1);
        Check(!approval.CaptureAllowed && !approval.TakeExpiration(), "Moving the clock back cannot reactivate an expired test");
        vm.ConfigureLiveTest(new ControlledGameplayApproval(() => { }, timeProvider: clock));
        Check(vm.IsLiveTestBlocked && vm.CompactRecordingStatus == "Capture disarmed" &&
            settings.Value.RecordingEnabled && !vm.CanPause, "Reopening with saved preferences requires a new explicit live-test approval");
    }
}
