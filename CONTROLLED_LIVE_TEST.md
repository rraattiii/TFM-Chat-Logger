# Controlled live test

The earlier gameplay run was disarmed. Its metadata trace contained no approval expiry, window captures, OCR calls, or journal writes. The ordinary recording settings were shown as waiting for visible chat because the status did not account for the independent capture safeguard. That run could not measure OCR or viewport tracking.

## Start a test

1. Exit the previous logger from its tray menu. Open the corrected executable in `release/controlled-live-test` and keep the adjacent `ocr` folder.
2. Enter a private Transformice room on your account and use fictional chat. Accept visible-chat capture consent in the logger if prompted.
3. Click **Start live test** and confirm the separate local journal authorization. Return to Transformice with the chat open. The logger shows **Live test authorized** while waiting for the foreground game, then **Recording** when recording starts.

The button grants up to 12 minutes of approval in the current process. After expiry, capture stops and the tray and journal remain available with a **Live test expired** status. To run another test, choose **Exit** in the tray, reopen the logger, and explicitly authorize the new run. Closing the main window keeps the logger in the tray. The app preserves the verified-game-window restriction, normal capture mode, Pause, channel settings and disposable journal. The tray and main interface show **Capture disarmed** before approval. Pause is hidden while the test is disarmed or expired.

The in-app flow requires no command line, approval file, or helper script. The legacy controlled-launch path still rejects a launch without a valid one-use permit. OCR and viewport tracking are unchanged.

## Verification

The Release regression harness passed **364 assertions**. The pinned compact replay passed **15 assertions**. The native-window suite passed **25 checks** on rerun, including capture blocked while disarmed, the toolbar and tray transition, and five fictional saves after simulated confirmation. Its first run failed at the final consent-renewal recording check.

The published Windows x64 executable verified the runtime and all 42 pinned OCR files. A legacy launch without a permit was rejected. A disarmed smoke run exited cleanly with zero captures, OCR calls, or writes. No live gameplay session was started.
