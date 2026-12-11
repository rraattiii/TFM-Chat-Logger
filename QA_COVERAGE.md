# QA coverage matrix

The [case register](QA_CASE_REGISTER.csv) groups the existing integration harness by behavior and lists the new combined scenarios individually. Assertion totals are separate from the case count. **Blocked** marks a missing precondition, **Untested** an unexecuted procedure, and **Fail** an observed mismatch. Exact OCR is scored separately from parser, tracker and database assertions.

The campaign used a separate checkout and disposable fictional journals. Automated native tests selected their own fixture HWNDs. The controlled beta verifies the real Transformice image before capture, and live testing requires separate consent and readiness.

| Area | Components and coverage | Remaining verification |
| --- | --- | --- |
| Architecture and distribution | WPF app and tray, capture and Tesseract, core recorder and parser, SQLite migrations, and the console regression harness. Runtime check on the self-contained package, bundled OCR hashes and the packaged backup-validation worker. | End-to-end capture by the packaged app in a fresh authorized game session. |
| Window capture | Production PrintWindow path against a verified fictional HWND, partial and complete cover, maximized/restored/borderless/resized fixture, minimize, hidden chat, blank frames and window exit. Separate native foreground suite switches between fixture and logger. | Actual game fullscreen and Alt+Tab sequences, different OS DPI values, multi-monitor migration. The test host has one display. |
| Message handling | Same-player bursts, repeated bodies, wrapping, multilingual and punctuation corpus, Room and shaman colors, Tribe, optional whispers, unsupported channels, OCR omissions and ordering. Real Tesseract and SQLite plus positioned OCR fixtures. | Real-game completeness, exact username/body accuracy and direction across languages and chat systems. |
| Scrollback and Resume | 48 combined cases crossing two hold types, six fault states, retained/replaced anchors and single/repeated submissions. SQLite records distinguish a Resume baseline from subsequent messages. Native background tests cover scrolling upward and exact return. | New live messages during genuine scrolling, rapid scroll up/down and room changes during a hold in the actual client. |
| Authorization and privacy | Explicit consent and approval, withdrawal and independent renewal, paused viewport after Resume, unrelated window and draft exclusion, login/crop rejection and disabled private rows. Executable identity checked the installed Steam image without reading its window. | Additional publisher-approved distributions and additional live game configurations. |
| Journal and failures | Legacy migration, deletion and retention, search, favorites/bookmarks, corrections, exports, encrypted backup/restore, SQLite lock recovery, injected prolonged OCR failures and termination of a real test-owned OCR child. | Physical disk-full testing. |
| Lifecycle | X-to-tray, explicit Open and Exit, startup registration with temporary registry key, single instance, game disconnect/reconnect simulation and real 12-minute authorization expiry. | Full Windows reboot and actual sleep/wake on a disposable machine. |
| Endurance | Timestamped fictional OCR and SQLite workload with processor time, working set, private bytes, handles, threads and database size. Separate tray exercise verifies authorization expiry. | Longer duration tiers and authorized live recording on the final candidate. |

## Reproduce with the Release harness

Use the solution checkout and the candidate's OCR directory. The suite creates fictional data. Point output at a disposable QA directory.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore -p:WoodenInterface=true
$tests = './TFMChatLogger.Tests/bin/Release/net10.0-windows/TFMChatLogger.Tests.dll'
$ocr = './release/qa-private-beta/ocr'
dotnet $tests
dotnet $tests --qa-transitions ./release/qa-evidence/transitions-after.json
dotnet $tests --qa-native-geometry ./release/qa-evidence/native-geometry.json
dotnet $tests --qa-worker-termination $ocr ./release/qa-evidence/native-worker.json
dotnet $tests --offline-window-suite $ocr ./release/qa-evidence/foreground-final
dotnet $tests --controlled-live-test-window-suite $ocr ./release/qa-evidence/background-final
dotnet $tests --compact-viewport-fixtures $ocr ./release/qa-evidence/compact.json
dotnet $tests --gameplay-fixtures $ocr ./release/qa-evidence/ocr-corpus.json
dotnet $tests --room-format-fixtures $ocr ./release/qa-evidence/room.json
dotnet $tests --shaman-format-fixtures $ocr ./release/qa-evidence/shaman.json
dotnet $tests --automatic-recovery-fixtures ./release/qa-evidence/recovery-comparison
dotnet $tests --gameplay-endurance $ocr ./release/qa-evidence/expiry-final
dotnet $tests --qa-sustained $ocr ./release/qa-evidence/sustained-30m.json 1800
dotnet $tests --verify-review ./release/qa-private-beta/TFMChatLogger.App.exe
```

The longer fictional duration tiers use 7200, 28800 or 86400 seconds with distinct output paths. They run at real elapsed time and write JSON Lines samples during the run. Use a quiet host for comparisons across tiers. The foreground suite needs its labelled fictional window to have focus. Record a prerequisite failure before retrying if Windows gives focus to another app.
