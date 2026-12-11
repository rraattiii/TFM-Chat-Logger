# Chat history Resume

**Resume now queues a fresh baseline and immediately shows Resuming...** In foreground-only mode, return to Transformice with its newest chat messages visible. With background recording enabled, keep the game restored and its newest chat messages visible. Resume uses the same capture eligibility and authorization checks as ordinary recording.

## Findings

- In the live diagnostic trace, four messages were saved around 40.9 seconds after launch and a fresh OCR result returned the recorder to `HistorySuspended` around 42.4 seconds, with eight total saves. The old trace recorded state and counters but did not record the Resume click or the evidence that triggered that particular hold.
- The old Resume request lived in the current OCR worker, so a restart during focus loss could discard it. A pre-click OCR result could also take the normal recovery path while a manual confirmation was queued.
- The click already requested hash invalidation. An unchanged crop could still be skipped when invalidation raced capture, or when the first reread yielded no usable positions and the hash was cached again.
- A controlled replay reproduced a new hold when OCR supplied positioned rows out of visual order after a successful write. Positioned rows now follow their screen order. Rows without positions no longer prevent other positioned anchors in the same snapshot from aligning. A genuine reverse scroll still holds ingestion.

## Recovery behavior

The queued request belongs to the current game session. A worker restart during focus loss preserves it. An explicit stop cancels it. The first readable capture started after the click sets a baseline without writing its messages. The following eligible capture can save an aligned append. An empty or unordered reread permits one retry of the identical crop. Further recovery waits for a changed or readable frame, so ordinary unchanged-frame skipping remains in effect.

Automated fixtures cover foreground loss, worker restart, stale and unreadable frames, unchanged-crop invalidation, preserving the baseline, a new append, and genuine reverse scrolling. The recovery goal is the first readable eligible frame for the baseline and the next for a new save. No timing claim is made for a live session.

## Verification

The Release build passed with zero warnings and errors. The full harness passed **376 assertions**, the focused history harness passed **36**, the compact OCR replay passed **15**, and the controlled native-window suite passed **25 checks**.

The local `release/history-resume-gameplay` folder contains the corrected Windows x64 executable and the same 42 pinned OCR files. The executable passed runtime verification and rejected a capture launch without approval. Exit the earlier logger from its tray before opening this build. Start a test through the existing in-app authorization. No live capture was started during verification.
