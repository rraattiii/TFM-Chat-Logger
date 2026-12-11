# Compact Viewport Regression Fix

The 1000×590 fixture now saves all three eligible submissions, including both identical messages. The fourth submission still fails header parsing or channel classification before tracking. The previous viewport saved zero on the same fixture.

## Cause and correction

Tesseract returned an ordinary TSV word box for a footer dash. The recorder used the lowest raw box as the previous viewport's occupied boundary. In the compact fixture the dash began at crop y=174, the last chat row at y=82 and the first new row at y=105. The boundary suppressed the new row before any write was attempted.

The recorder now starts that boundary at a positioned chat message or recognized system notice. A wrapped or unreadable line may extend it when left-aligned text has source-color evidence and is contiguous at the observed text height. Detached unclassified labels outside the occupied chat block do not participate in viewport matching. The existing capture rectangle, Tesseract package, channel authorization, and scroll direction and return checks remain in use.

## Verification

| Native-style client | Text scale | Saved | OCR omissions | Parsing or channel rejection | Tracking failures | Persistence failures |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1000×590 | 100% | 3/4 | 0 | 1 | 0 | 0 |
| 1280×720 | 100% | 4/4 | 0 | 0 | 0 | 0 |
| 1250×738 | 125% simulated | 3/4 | 1 | 0 | 0 | 0 |
| 1500×885 | 150% simulated | 3/4 | 0 | 1 | 0 | 0 |

The new pinned-OCR harness uses the native-style painter, automatic crop locator and disposable SQLite journal. It reports a missed OCR marker separately from an unreadable header, failed channel verification, a row suppressed before writing and a failed write. The native-window suite separately exercises PrintWindow with covered, minimized and restored fictional windows. The scaled images simulate display changes. Testing did not change Windows display settings or exercise a live DPI transition.

Release build completed with zero warnings and errors. The complete regression harness passed **357 assertions**. The native-style replay passed **15 assertions** and the native PrintWindow suite passed **22 checks**. The permanent regression checks a detached footer across append, reverse scrolling, exact return and a legitimate identical repeat. The existing unreadable-tail and room-transition checks also passed.

Use the native-style replay as the starting point for future recognition benchmarks. Keep layout stress tests and genuine authorized screenshots as separate results.

```powershell
dotnet run --project TFMChatLogger.Tests -c Release --no-build -- --compact-viewport-fixtures <verified-ocr-folder> release/compact-evidence/native-style.json
```

## Controlled gameplay build

The local `release/compact-viewport-gameplay` folder contains the self-contained Windows x64 executable and the pinned `ocr` folder. Keep them together. Double-clicking starts the isolated logger with capture disarmed. The included `Invoke-ControlledRoomVerification.ps1` supports `-Mode Prepare` for package checks and `-Mode Start -ReadyConfirmed` only after the participant confirms readiness. Exit the installed logger and use a private room with fictional messages. The one-use permit and the existing in-app capture and journal authorizations are still required. The test run writes to its own disposable journal.

The published runtime and all **42 pinned OCR files** verified. A copied executable rejected an approved-mode launch without a permit. It completed a disarmed smoke run with zero client captures, OCR calls or journal writes.

The installed app and its journal were left in place. No live session was started. The sanitized spatial experiment is available on the private `investigation/benchmark-validity-01` branch at `1b3bf93`. The correction is separate from that experiment. Public distribution remains blocked.
