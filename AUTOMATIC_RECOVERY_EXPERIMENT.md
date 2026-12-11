# Automatic missed-message recovery

The prototype runs in the offline test harness. Both paths use the current recorder and SQLite. The experimental path also examines the same recognized rows after eligible live appends, and writes any confirmed gaps to a separate table in the disposable fixture database. The recorder never reads that table. The application, existing database schema, and installed build are outside the experiment.

## Evidence and privacy

- Automatic insertion is limited to visually verified Room rows in the same session. Both bounding messages must have unique matches in the visible rows and in the journal, agree on order, and be adjacent in the journal. The candidate sequence must agree across two different crop identities after new live messages have been saved. The experiment discards evidence when recording is paused, an eligible append is missing, or a room notice is visible.
- Two identical messages inside the same gap keep two ordered occurrences. An existing matching occurrence elsewhere, a conflict with saved rows, or conflicting OCR readings routes the gap to review. Replaying an accepted gap cannot write a second copy or partially replace its rows. Review counts are recorded by the harness. No interactive confirmation screen is part of this prototype.
- The experiment checks capture consent, journal consent, automatic recording, Pause, and Room authorization before considering a gap. Private, unknown, and other channels cannot be inserted by this prototype. It consumes the supplied recognition output and crop identity without calling capture or OCR.
- An existing journal at startup, or a later observed deletion, establishes a boundary. Both anchors must be newer than that boundary. The deletion case verifies that a removed live message stays removed even when the same text appears in another crop. Production integration would need to update a durable deletion boundary in the same transaction as all deletion and retention operations.
- Recovered rows follow the older anchor in their original visible sequence. An estimate has its own optional field. The prototype interpolates between nearby, distinct journal observations. Equal observations still allow placement with no estimate. Snapshot observation and actual recovery times have separate fields. Production integration would need one shared ordering rule across the journal, search, conversation summaries, and exports.

## Results

The four burst fixtures use fictional submissions scheduled at 100, 250, 500, and 1,000 ms intervals and a virtual 750 ms sampling grid. Each includes a same-player repeat and messages from different players. Two already visible occurrences are withheld from the first eligible OCR reads and become readable on subsequent frames. This compares the two paths after OCR. It does not measure real capture cadence, engine recall, or the cause of the reported live loss.

| Scenario | Current recorder | Experimental journal |
| --- | ---: | ---: |
| 100 ms, two identical OCR dropouts | 6/8 | 8/8 |
| 250 ms, two identical OCR dropouts | 6/8 | 8/8 |
| 500 ms, two identical OCR dropouts | 6/8 | 8/8 |
| 1,000 ms, two identical OCR dropouts | 6/8 | 8/8 |
| 100 ms, complete OCR | 8/8 | 8/8 |
| All 13 fixture sequences | 64/76 | 73/76 |

The nine recoveries included eight repeated occurrences across the four cadence cases and one message in the conflicting-gap case. The replays produced zero false recoveries and zero duplicate entries. Three cases required review. No messages were restored after deliberate deletion or saved from the tested scrollback, paused, or private-disabled frames. A message absent from every sampled crop stayed missing.

Resource runs used Windows 11 Pro build 26300 on a Ryzen 5 5600H with 12 logical CPUs and 7.34 GiB of usable RAM. Each fresh process warmed up once and replayed all 13 cases six times. The two trials alternated which mode ran first. Peak memory is sampled after each sequence. The measurements cover the replay process and SQLite, with zero capture or OCR calls in either mode.

| Replay mode | Trial 1 CPU | Trial 2 CPU | Highest sampled working set | Highest sampled private memory |
| --- | ---: | ---: | ---: | ---: |
| Current recorder | 4.58 s | 4.13 s | 60.0 MiB | 29.2 MiB |
| With reconciliation | 4.67 s | 4.39 s | 60.9 MiB | 29.4 MiB |

Mean process CPU was 4.35 s versus 4.53 s per 78 sequences. These are short post-OCR replays over small fixture journals. They do not measure live CPU overhead or memory growth.

The Release build succeeded with zero warnings and errors. The existing harness passed 399 assertions, the experiment passed 15 assertions, and the separate Room and Shaman Tesseract fixture runs passed five checks each.

## Reproduce

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet ./TFMChatLogger.Tests/bin/Release/net10.0-windows/TFMChatLogger.Tests.dll --automatic-recovery-fixtures ./release/recovery-evidence
```

Append `baseline` or `experiment` to measure one mode in a fresh process. The harness writes aggregate JSON under the specified output directory. Fixture databases are disposable.

Keep this branch experimental. Real OCR can make the same error across different crops, and safe placement still depends on unique anchors and an independently established live viewport. A future integration would need real OCR-tape validation, review UI, and transactional handling of deletion and concurrent saves. Public availability remains subject to publisher approval.
