# TFM Chat Logger QA and reliability report

**Release assessment:** Suitable for a controlled private beta. Public distribution remains blocked by recognition quality, the unfinished live verification and publisher permission. Automatic message recovery remains excluded from the runtime candidate.

The isolated Windows x64 executable is at `release/qa-private-beta/TFMChatLogger.App.exe`. Keep the adjacent `ocr` folder. This build starts disarmed, uses a fresh disposable journal per launch, and requires explicit authorization for a bounded live test. Its SHA-256 is `33199CCD5EA4274F429DD9396E198AFA1D8DA49D2280C7830205CF604A99A021`.

[Test case register](QA_CASE_REGISTER.csv) · [Coverage and commands](QA_COVERAGE.md)

The initial campaign recorded **208 cases** with 173 passes, 20 failures, 8 blocked cases and 7 untested cases. Failures include retained earlier attempts and exact-recognition misses. The [QA follow-up](QA_TRIAGE.md) records the current disposition of each non-passing case and adds two diagnostic audits to the register.

## Verification

| Scope | Result |
| --- | --- |
| Release builds | Zero warnings and errors for default and wooden builds. |
| Regression harness | 403 assertions passed in each interface build. Two subsequent default runs also passed after correcting the popup test synchronization. |
| Combined replay | 49/50 before the Pause fix, 50/50 after. All 48 Resume combinations passed. |
| Native desktop | 20 foreground checks, 25 background checks and 9 native geometry checks passed on fictional HWNDs. The initial foreground attempt stopped at the window activation prerequisite. The completed rerun activated only the fictional window. |
| Popup repetition | Five runs of 48 dedicated assertions passed. Earlier failures in the whole harness were recorded separately. |
| Owned OCR process termination | A pinned fixture worker was terminated during its read. The failure surfaced after 136 ms, and the next worker read the fictional recovery string. |
| Published package | Five checks passed for the pinned .NET and SQLite runtimes, local OCR, encrypted backup restore, migration and unsafe schema rejection. Missing legacy capture approval exited with code 3. All 42 OCR assets matched their pinned hashes. |

## Defect register

| ID | Severity and status | Evidence and decision |
| --- | --- | --- |
| QA-D01 | High, fixed in the candidate | PRV-021 reproduced a message from a deliberately paused interval persisting after Resume. Pause stopped OCR but same-session restart reused the old viewport. The explicit Pause path now requests a fresh baseline. The first eligible visible view stays out of the journal. Both native capture modes and the identical before/after replay verify the boundary. |
| QA-D02 | High, experimental implementation excluded, live candidate retest pending | Earlier live evidence showed three saved rows and 112 successful OCR reads after Resume without clearing the request. The experimental gate required old anchors. The candidate includes the previously restored stable Resume behavior. Fictional replays verified safe resumption after full viewport replacement and genuine reverse scrolling. |
| QA-D03 | High, open | Compact fixtures saved 13/16 expected submissions. One was omitted by OCR and two were rejected in parsing or channel classification. There were zero attributed tracking/storage failures or forbidden fixture rows. The multilingual corpus also showed substantial text errors. The privacy classifier and OCR engine were kept at their established settings. |
| QA-D04 | High, cause unresolved | One candidate tray-fixture attempt exited the WPF dispatcher at 261.3 seconds, before the 12-minute authorization deadline. Its last sample had 76 OCR calls, 75 saves, and zero OCR failures. No matching crash, hang, sleep or shutdown event appeared in the checked Windows event metadata. The instrumented rerun completed and exited on its own test shutdown. The original interruption remains unresolved. |
| QA-D05 | Medium, test harness corrected | The original wooden harness expected the default white main shell and the default Inspector toolbar button. It now verifies the wooden shell, the light supporting window, and the Inspector context action. The full harness also had an intermittent date-popup assertion with a fixed 30 ms wait. The test now waits once, with a two-second deadline, for actual native popup presentation. The failure records are retained. |
| QA-D06 | Medium, prerequisite failure resolved for rerun | The first foreground fixture never acquired focus. Explicitly raising the fictional window allowed the native suite to complete. Neither attempt selected the real game window. |

## Before-and-after evidence

| Comparison | Baseline | Candidate or experiment |
| --- | --- | --- |
| Deliberate Pause replay | A paused-period marker was stored after resume. | Only the authorized pre- and post-Pause rows were stored. |
| Offline recovery prototype, same 76 known submissions across 13 cases | Stable recorder saved 64/76. | Prototype saved 73/76, including nine recoveries, zero false recoveries and zero extra duplicates. This test uses recognized snapshots instead of live capture. |
| Live Resume | The earlier experimental build stalled despite repeated OCR success. | Candidate behavior is verified offline. A comparable new live test is pending. |

In the offline comparison, stable and prototype replay used about 4.55 and 3.36 seconds of harness CPU and peaked at 60.0 and 61.2 MiB working set. These were short local replays with no OCR work on their critical path. The offline gain does not outweigh the observed live Resume failure.

## OCR and persistence

The pinned English OCR package detected 14/14 rendered corpus messages. It preserved 4/14 exact usernames, 2/14 exact bodies after whitespace normalization, 13/14 channels and 14/14 directions. Raw character error rate was 58/561, or 10.3%. The same inputs produced the same recognition scores after the Pause fix. Candidate cold OCR was 235 ms, with a 192 ms mean across warm reads. The intentionally repeated bodies both persisted. Disabled private saves were zero in the scored privacy fixture. These synthetic measurements leave multilingual gameplay accuracy unverified.

The normal Room and cyan shaman batches each saved 5/5 synthetic authorized occurrences, including both identical submissions and a wrapped message. The distinct compact set saved 13/16 and isolated the three misses to OCR or parsing/channel classification.

The native foreground fixture acquired 16 frames and accepted 13 crops. Fourteen full fixture frames contained the fictional draft marker, and zero crops contained it. Mean OCR time was 316 ms and mean capture-to-save latency was 407 ms. The native background run acquired 14 frames with the fixture unfocused, accepted 12 crops, and saved five rows. It admitted zero draft crops. The fictional disabled private row reached local OCR and was excluded from storage. Mean OCR time in that run was 499 ms.

## Endurance and performance

Host used Windows 11 Pro build 26300, a Ryzen 5 5600H with 12 logical processors, 7.34 GiB usable RAM, a GTX 1650 and one 1536×864 display. Resource figures are per harness process and exclude the Tesseract child and any game FPS impact. Other QA suites shared the host during parts of the timed workloads.

The baseline tray run collected 779.8 seconds over 771 samples. Approval expired at 721.0 seconds and the tray remained available. It completed 228 OCR calls with zero failures, saved 227 rows across two sessions, and reported zero duplicate keys, zero foreign-key errors, and SQLite integrity OK. Mean and peak sampled CPU were 0.26% and 5.70% of machine capacity. Warm, peak and final working sets were 127.7, 147.4 and 71.4 MiB.

The candidate completed a 60.8-second sustained check with all 30/30 exact unique rows, zero duplicates, zero OCR failures and SQLite integrity OK. It processed 72 captures and 30 OCR calls. Mean OCR latency was 200 ms and mean capture-to-save latency was 215 ms. Mean and peak sampled CPU were 0.49% and 2.35% of machine capacity, with 63.5 MiB peak working set.

The 30-minute sustained run completed in 1800.3 seconds. All 900 fictional snapshots produced 900 saved rows. The journal contained 891 distinct matching round labels, eight repeated labels and one body outside the expected label format. SQLite integrity and foreign keys passed. The independently tracked OCR worker failure count was zero. The row count passed the endurance check and labelled completeness failed at 891/900, or 99%. The follow-up replay reproduced those figures and traced each mismatch to the raw Tesseract output. [Label audit](QA_TRIAGE.md#repeated-labels)

| 30-minute measurement | Result |
| --- | --- |
| Accepted captures and OCR completions | 2,091 captures, about 1.16/s, and 900 OCR calls, about 0.50/s |
| Latency | Mean 223 ms OCR and 239 ms capture-to-save. Maximum 1,070 ms OCR and 1,106 ms capture-to-save. |
| Host CPU | 0.33% mean and 2.84% peak sampled machine utilization |
| Working set | 43.3 MiB mean, 73.1 MiB peak, 36.2 MiB final |
| Private memory | 21.8 MiB warmed, 32.0 MiB peak, 23.1 MiB final |
| Process and storage | Peak 18 threads, 559 handles and 356 KiB main database |

The final instrumented candidate tray run collected 779.0 seconds across 771 samples. Capture authorization expired at 720.3 seconds and the tray stayed available for a further 58.7 sampled seconds. It passed all nine checks, with 228 OCR calls, 228 saves, zero OCR failures, zero duplicate keys and SQLite integrity OK. Mean and peak sampled machine CPU were 0.25% and 5.43%, and peak working set was 147.8 MiB. The two-hour, eight-hour and 24-hour tiers remain untested.

## Live verification

The QA recordings used fictional fixtures. A new live capture session awaits readiness. Exit the older logger from its tray, enter a private room with only fictional chat, and confirm readiness before starting measurement. Grant capture and journal authorization through **Start live test**. Once the candidate shows **Recording**, submit the following batch, sending the identical pair in quick succession.

```text
GV01 gg, nice drift!
GV02 same again
GV02 same again
GV03 If we wait at the bridge, I can bring the supplies before the next round and show you the shortcut after everyone reaches the safe side
GV04 1+2=3, 50% & #tag / [ok]
```

For the Pause check, submit `QA during pause` while the logger is paused and leave it visible. Resume at the newest chat position and submit `QA after pause` once recording is active. For the scrollback check, browse up, return to the newest view, and use the history **Resume** action if it appears. Then submit `QA after history`. Compare the labelled occurrences with the disposable journal. The expected journal includes both `GV02` submissions and the two after-resume markers. The Pause marker and previously visible history stay out of storage. Confirm which fictional messages actually submitted before measuring completeness.
