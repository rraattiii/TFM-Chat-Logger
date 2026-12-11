# Room recovery controlled gameplay build

Use the Windows x64 executable in `release/recovery-history-resume/TFMChatLogger.App.exe` with its adjacent `ocr` folder. Double-click the executable. It opens disarmed and creates a disposable journal and a local measurement trace in `release/recovery-history-resume/gameplay-evidence/run-*/`. Each launch uses a new journal.

## What the build tests

- Automatic recovery uses existing Tesseract reads of the visible, verified chat crop. It adds no OCR calls. The usual recorder must have advanced the live viewport and saved a new Room message.
- A gap needs two unique, adjacent Room journal anchors and matching observations from two distinct forward-moving crops. Two identical submissions can be recovered in one gap when both visible rows are independently represented. Conflicting reads, uncertain channels and ambiguous positions stay unsaved. This build has no confirmation interface.
- Recovered rows appear between their anchors in journal lists, search and exports. Close, distinct anchor observations can support an estimated time, displayed with `~`. Otherwise the time is shown as unknown and date searches omit the row. SQLite records the OCR observation and recovery time separately.
- Deletion advances the recovery boundary without keeping copies or fingerprints of removed messages. Capture interruptions and room notices also break the evidence chain. Recovery is limited to sessions with at most 256 live rows because uniqueness is checked across the session. Normal recording continues beyond that limit.
- Existing executable verification, consent, Pause, scrollback and channel restrictions still apply. Only Room recovery is enabled. No recovery notifications or new controls interrupt gameplay.

## Controlled live procedure

1. Exit other logger instances from the tray. Enter a private Transformice room containing only fictional chat, then confirm readiness before measurement begins.
2. Open the isolated logger, allow capture, click **Start live test** and confirm local storage. Return to the game with the newest chat visible. Leave private-message logging disabled.
3. Submit the test batch below in order. Send the two identical `GV02` messages quickly. Then send the last two messages several seconds apart so the logger can observe the chat as it advances. Note if any message did not actually submit.

   ```text
   GV01 gg, nice drift!
   GV02 same again
   GV02 same again
   GV03 If we wait at the bridge, I can bring the supplies before the next round and show you the shortcut after everyone reaches the safe side
   GV04 1+2=3, 50% & #tag / [ok]
   ```

   If the room-entry notice is still visible, send enough distinct fictional warm-up lines for it to scroll off and allow the recorder to establish live anchors before sending the batch. Keep the intended batch order and exclude warm-up lines from the batch totals.

4. Keep the game visible for 10 seconds after the last submission, then exit the isolated logger from the tray. Use the **actual** submissions as ground truth. A run without confirmed submissions has no completeness or duplicate rate.

Compare the ordered occurrences of the confirmed messages with the disposable journal. Count matched occurrences, unexpected occurrences, and entries with recovery metadata separately. The two identical `GV02` lines count as two submissions. Report exact bodies and usernames separately from marker recall. Use the authorization and resource events to bound the measurement window, compute mean logger CPU from processor-time deltas, and report mean and peak sampled working set and private bytes. When sampling the Tesseract child separately, identify it by its parent process and report its resource measurements separately from the logger's. Do not estimate subsecond intervals from manual submission timing.

## Offline evidence

The Release build completed with zero warnings and errors. The existing harness passed 399 assertions and the integrated recovery run passed 115. The integrated replay uses synthetic, positioned OCR output with scripted dropouts and the real recorder and SQLite storage. The four burst timings (100, 250, 500 and 1,000 ms) improved from 24/32 to 32/32 saved occurrences. The clean sequence remained at 8/8. Across the burst and boundary cases the checks found nine recovered occurrences and no unauthorized, false or duplicate saves. The harness also exercises timestamp estimates, consent checks at write time, deletion, restart and TXT/CSV/JSON ordering.

The original recovery package passed the runtime and disarmed-start probes. The corrected package also passed its runtime probe and rejected a legacy capture request without approval. Live completeness, duplicate rate and CPU/RAM for the corrected build remain unmeasured. The feature stays on the experimental branch until live verification succeeds.

## History Resume correction

The recorded live trace shows a hold at nine saved messages, successful OCR while held, and a transition to Recording with the journal still at nine. That trace did not record the hold classification or message text. Code review found that the first readable post-click frame replaced the last trusted viewport before testing for a live append. Recovery also discarded pending evidence on every non-append frame, including during the hold.

- Resume now retains the last trusted viewport through inconclusive reads and a foreground worker restart. For an uncertain hold, two matching, positioned Room rows, including the latest previously matched Room anchor, must agree on displacement before a post-click tail can be saved. The tail is restricted to verified Room rows beyond the prior chat edge. Previously observed interior gaps still require the independent two-crop recovery check.
- Repeating system notices no longer count as proof of reverse scrolling. Actual reverse-scroll evidence blocks catch-up. After a linked return, Resume establishes a baseline without saving entries from the period spent browsing.
- Deliberate Pause and consent withdrawal break the anchor chain. If the trusted anchors have scrolled completely out of view, use the ordinary Pause and Resume controls at the newest chat position to establish a fresh baseline. Unproven entries remain unsaved.
- The local trace now includes the hold classification without including usernames or message text.

The corrected Release build completed with zero warnings and errors. It passed 399 existing assertions and 124 integrated recovery assertions. The fictional replay covers lost OCR overlap, a disjoint post-click frame, foreground focus loss, repeated notices, genuine backscroll, a rapid burst with identical submissions, and the Pause and consent boundaries. Live verification of this correction is pending.
