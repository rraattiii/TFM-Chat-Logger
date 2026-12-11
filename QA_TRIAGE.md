# QA follow-up triage

This follows up on the original 20 failed, 8 blocked and 7 untested cases. The [QA register](QA_CASE_REGISTER.csv) retains the original outcomes in **Status** and gives the current evidence in **Disposition**. The final private beta executable and automatic-recovery exclusion carry forward from the [initial QA campaign](QA_REPORT.md).

## Twenty failed cases

| Cases | Disposition | Finding |
| --- | --- | --- |
| OCR-EN01, OCR-EN03, OCR-EN04 | Reproduced on final beta OCR payload | EN01 misread sender and body. EN03 misread sender and missed Room classification. EN04 altered the wrapped body. |
| OCR-TR01, OCR-TR02, OCR-TR03 | Reproduced on final beta OCR payload | All three changed the sender and body. The fixtures showed 12/34, 12/34 and 2/32 character edits, respectively. |
| OCR-PT01, OCR-PT02, OCR-PT03 | Reproduced on final beta OCR payload | All three changed the sender and body. The fixtures showed 4/39, 6/38 and 4/25 character edits. |
| OCR-FR01, OCR-FR02, OCR-FR03 | Reproduced on final beta OCR payload | FR01 and FR03 changed sender and body. FR02 preserved the sender and changed the body. |
| OCR-SP01 | Reproduced on final beta OCR payload | The sender matched, with one character edit in the symbol fixture. |
| CMP-01-04 | Reproduced on final beta | Parsing or channel rejection at 1000×590 and 100% rendering scale. |
| CMP-03-04 | Reproduced on final beta | OCR omitted the submission at 1250×738 and 125% rendering scale. |
| CMP-04-04 | Reproduced on final beta | Parsing or channel rejection at 1500×885 and 150% rendering scale. |
| END-001 | Reproduced as OCR label corruption | Eight leading digits were dropped and one comma was added before parsing. Every source had one saved row. |
| INF-002 | Historical harness failure, corrected | Tests now expect the wooden shell and the supporting-window theme. They open the Inspector through the wooden message menu. Both themed suites passed after the fixture corrections. |
| LIVE-001 | Historical runtime regression, rolled back | The failed experiment waited for old anchors. The final beta can establish an empty-write baseline for a completely replaced viewport. Offline Resume tests passed. A new live test is pending. |
| END-006 | Unresolved isolated fixture exit | The recorded failure occurred after a successful game reconnect. The instrumented rerun completed and eight further reconnects passed. The original trigger is unknown. |

The 17 reproducible failures cover recognition, classification and label fidelity. The confirmed Pause storage defect was already fixed under PRV-021 and passed the follow-up. The current evidence supports keeping recovery out of the runtime and avoiding a new recorder, storage or lifecycle change based on these two anomalies.

## Eight blocked cases

| Case | Disposition |
| --- | --- |
| INF-001 | Historical fixture activation failure. Raising the fictional window cleared the prerequisite and the 20 foreground checks passed. |
| LIVE-002 | Final beta gameplay completeness requires a fresh authorized private-room session. |
| LIVE-003 | Live scrolling, rapid incoming chat and Resume require that session. The fictional replay passed. |
| LIVE-004 | Actual fullscreen, focus and cover transitions require the verified game in the authorized session. Borderless fixture evidence is available. |
| LIVE-005 | Actual room changes, disconnection and reconnect still require live verification. Fictional reconnects passed. |
| LIVE-006 | Live language/channel tests require agreed messages and explicit private-message opt-in with a consenting peer. |
| WIN-041 | Multi-monitor movement requires a second display. |
| WIN-042 | Actual Windows DPI changes require a suitable display test profile. The 100%, 125% and 150% fixture results represent raster scale. |

## Seven untested cases

| Cases | Procedure outstanding |
| --- | --- |
| OS-001 | Physical Windows restart and startup-to-tray verification. |
| OS-002 | Physical sleep and wake during capture. |
| FAULT-034 | Disk-full write and reopen on a disposable volume. |
| END-003, END-004, END-005 | The 2-hour, 8-hour and 24-hour endurance runs, respectively. |
| PERF-031 | Live on/off resource and frame-time comparison, including the OCR child. |

## Four-minute tray exit

- The last archived sample was at 261.3 seconds with capture authorization active, 76 successful OCR calls, 75 saves and zero worker failures. The fixture had already reconnected at about 255 seconds.
- Read-only checks of the archived disposable SQLite database found 72 rows in the closed first session and three committed rows in the second session. The second session had no end time. SQLite integrity and foreign keys passed, with zero repeated evidence keys. The Windows Application and System log queries returned no events in the one-minute window on either side of the last sample.
- The original fixture reported that the WPF dispatcher returned before its workload finished. It did not record exit provenance. The instrumented 779-second rerun completed, including expiry and post-expiry tray availability. The follow-up passed eight more fictional disconnect/reconnect cycles. Deliberately invoking the same Exit method as the tray command before expiry produced an application exit and dispatcher shutdown with all nine saved rows intact. This is a comparison path and leaves the historical trigger unidentified.
- Reopening a disposable copy of that follow-up database closed the open fixture session and preserved all nine rows. The real application adds session cleanup in its own exit handler. The generic WPF fixture shares the main window but does not inherit that application handler.

## Repeated labels

Replaying the same 900 generated PNGs with the pinned beta Tesseract package reproduced the endurance totals. Each PNG had a distinct SHA-256 and a distinct source timestamp. All 900 parser outputs mapped one-to-one to SQLite rows with identical bodies. SQLite integrity passed.

| Source labels | Raw OCR and stored result |
| --- | --- |
| 808, 810, 833, 835, 839, 883, 887, 890 | 08, 10, 33, 35, 39, 83, 87, 90, respectively. Tesseract dropped the leading 8, and the shortened labels matched earlier valid labels. |
| 795 | `round 795,`. Tesseract appended a comma, placing the row outside the endurance label format. |

This accounts for 891 exact source matches, eight repeated labels and one out-of-format body. The repetition occurred before parsing and storage. Text-based duplicate suppression here would discard distinct source messages.

## Follow-up verification

The Release build finished with zero warnings and errors. All 403 regression assertions and 50 combined transition/privacy cases passed. The two new audits are END-008 and END-009. They add evidence to the register while END-001 and END-006 retain the original failures.

Use the Release test harness and the private beta's pinned OCR folder to reproduce the audit. The tools generate only fictional rows and use disposable journals.

```powershell
dotnet $tests --qa-label-audit $ocr ./release/qa-evidence/label-audit.json
dotnet $tests --qa-tray-exit-audit ./release/qa-evidence/tray-exit-audit.json
dotnet $tests --qa-transitions ./release/qa-evidence/transitions-followup.json
dotnet $tests
```

## Private release candidate verification

The Windows x64 candidate was built from `5dc93ccf34df0ad9ce1e3e7197f42a49f263f553` on Windows 11 Pro build 26300. The Release builds for both the standard and wooden interfaces had zero warnings and errors. Each passed 408 assertions, including five added lifecycle checks. The 50 transition and privacy cases, nine native geometry scenarios, five published package checks, and OCR worker termination and recovery probe passed. The packaged tray smoke test recorded startup, close-to-tray, exit request and completed shutdown under one run ID.

All 14 installer checks passed using the same recipe and payload with a disposable installer identity, paths, shortcuts and registry entries. The checks covered fresh installation, in-place replacement of the earlier beta executable, both shortcut targets, bundled runtime and OCR, and removal of the matching startup entry on uninstall. A fictional SQLite file containing messages and settings remained byte-for-byte unchanged after all three operations and passed SQLite integrity validation. The existing installation and journals were outside the test.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode -p:WoodenInterface=true
dotnet build TFMChatLogger.slnx -c Release --no-restore -p:WoodenInterface=true
dotnet run --project TFMChatLogger.Tests -c Release --no-build -p:WoodenInterface=true
dotnet $tests --qa-transitions $transitions
dotnet $tests --qa-native-geometry $geometry
dotnet $tests --qa-worker-termination $ocr $workerEvidence
dotnet $tests --verify-review $candidateExe
./eng/Test-PrivateRcInstaller.ps1 -Iscc $iscc -PackageDirectory $package `
    -PreviousExecutable $previousBetaExe -EvidenceDirectory $installerEvidence
```

Setup and the application are unsigned. Final live gameplay, physical Windows restart, sleep and wake, multi-monitor behavior, and longer endurance remain open. See the [private candidate instructions](PRIVATE_RELEASE_CANDIDATE.md) for the package, profile behavior and recorded lifecycle events.

## RC 2 settings verification

The RC 1 installer opened the same per-user SQLite profile as earlier installed builds. An already-approved profile with a missing background setting loads that setting as off. A stored off choice also stays off, and first-run defaults apply only when capture consent is granted for the first time. The installed profile currently reports background recording on. The earlier unchecked state could not be reconstructed from the available lifecycle data.

The RC 2 Release harness passed 408 assertions for the wooden build and 408 for the standard layout with `-p:PatreonLinkEnabled=false`. The five published package probes, 50 transition cases and nine native geometry scenarios also passed. Popup coverage checks the retained brown palette and work-area bounds on reopen. The restart tests check that Pause, a user-enabled Windows startup setting, disabled recording choices and withdrawn consent persist. The obsolete appearance settings stay in SQLite for compatibility and the app no longer reads them for presentation.

All 16 installer checks passed. The fresh-install check uses the same RC 2 executable installed by Inno Setup under the isolated setup identity. The installed application opens the actual first-run window with a new, unseeded SQLite journal, exercises the consent checkbox and Continue command, then verifies the bound Settings controls and their saved values. All three Chat recording controls turn on after approval, while Windows startup and private-message saving stay off. Capture is blocked in this smoke test. The test proves the installed defaults and leaves live background capture for gameplay verification.
