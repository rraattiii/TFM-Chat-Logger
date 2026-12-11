# Controlled gameplay shutdown and endurance verification

## Cause of the shutdown

The latest matching controlled gameplay trace on December 11, 2026 granted authorization at 20:31:57.953 Tbilisi time. It expired at 20:43:57.953. The recorder then reported `WaitingForGame`, `Stopping`, and `Stopped`. The trace ended cleanly at 20:43:58.557, 0.604 seconds after expiry. The previous gameplay timer in [App.xaml.cs](TFMChatLogger.App/App.xaml.cs) called `MainWindow.RequestExit()` when the approval elapsed. That path shuts down the application and tray after draining the workers.

The Windows Application log had no matching crash, hang, .NET runtime error, or Windows Error Reporting event in the run window plus 30 seconds on either end. The System log had no matching sleep, resume, shutdown, or restart event in that window. The trace contains 180 Tesseract completions and zero worker failures. The single recognition error arrived after expiry and recorded no capture or OCR. Its error message was absent from the trace. The timeline and a reproduction with the previous packaged executable identify authorization expiry as the cause.

The original run completed 92 journal commits. Among 784 host samples, the logger used about 0.52% of machine CPU on average and peaked at 5.97% over a sampling interval. The working set grew from 132.6 MiB after the first minute to 197.3 MiB at the end, with a Windows-reported peak of 270.1 MiB. Private memory grew from 68.9 to 182.2 MiB over that interval. These counters show growth during gameplay. They cannot identify a leak or account for the shutdown.

## Correction

The 12-minute in-app authorization still expires on schedule. The timer records a single `authorization-expired` event, stops and drains the recorder and OCR, and closes the active game session. An observed expiry remains in force if the system clock moves back. The logger stays available in the tray and displays **Live test expired**. Another run requires exiting, reopening, and giving explicit authorization again. Explicit tray Exit retains its normal shutdown behavior.

The capture deadline, verified-window checks, consent, Pause, filters, Tesseract, and journal format are unchanged. The prior trace was inspected through event metadata. Endurance and package smoke tests used disposable journals.

## Verification

Both Release configurations built with zero warnings and errors. The default harness passed **378 assertions** on rerun. Its first attempt hit the intermittent WPF assertion that the themed journal dropdown was open. The **25 controlled native-window checks** passed, including cover, minimize, Pause, and consent withdrawal and recovery.

The Windows x64 publish uses .NET SDK 10.0.405 and the 42 pinned OCR assets, verified against their SHA-256 manifest. The executable passed its runtime check and rejected a controlled launch with a missing permit. A short bounded approval in a fresh profile with no capture consent reproduced an exit with code 0 in the previous package. The corrected package stayed resident and reported one expiry event and 10.0 additional seconds of resource samples, with zero client captures, OCR calls, or saves. The smoke harness then stopped its isolated process.

The timed test uses a minimized WPF window and tray, the real recording, recognition, and SQLite services, and fictional cropped frames in place of native game capture. It exercises repeated unchanged frames, an unavailable window, game disconnection and reconnect, and the real 12-minute authorization boundary. The test machine ran Windows 11 Pro build 26300 on a Ryzen 5 5600H with 12 logical processors and 7.34 GiB of usable RAM.

From the solution directory, restore the locked dependencies and build before running the endurance check. Replace the two directory placeholders with the pinned OCR directory and a new evidence directory.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore -p:WoodenInterface=true -p:GameplayBuild=true
dotnet ./TFMChatLogger.Tests/bin/Release/net10.0-windows/TFMChatLogger.Tests.dll --gameplay-endurance <pinned-ocr-directory> <disposable-output-directory>
```

The timed run passed **9 endurance assertions**. It lasted 779.9 seconds across 772 samples. The test remained available in the tray for 59.7 seconds after authorization expired, including a simulated game reconnect. The OCR and save counters stayed unchanged after expiry. During the authorized period, capture recovered after the fictional window returned and after the simulated game process restarted. Unchanged frames did not trigger repeated OCR or saves.

| Measurement | Result |
| --- | --- |
| Logger CPU, mean and highest sampled interval | 0.27% and 6.43% of machine capacity |
| Working set, warmed / peak sample / final | 121.6 / 148.1 / 45.0 MiB |
| Private memory, warmed / peak sample / final | 57.7 / 68.6 / 61.6 MiB |
| OCR calls and worker failures | 228 calls, 0 failures |
| Reopened SQLite journal | 227 rows matching save events across 2 closed sessions, 0 duplicate evidence keys, 0 foreign-key errors, and `integrity_check = ok` |

The tests did not induce physical Windows sleep or resume, capture actual gameplay, or read an existing journal. Resource measurements for the logger process exclude the external Tesseract workers. A short fictional workload cannot settle the memory growth observed in live play.
