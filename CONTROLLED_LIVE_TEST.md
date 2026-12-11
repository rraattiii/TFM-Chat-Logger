# Controlled live test

The earlier gameplay run was disarmed. Its metadata trace contained no approval expiry, window captures, OCR calls, or journal writes. The ordinary recording settings were shown as waiting for visible chat because the status did not account for the independent capture safeguard. That run could not measure OCR or viewport tracking.

## Start a test

1. Exit the previous logger from its tray menu. Open `TFMChatLogger.App.exe` in `release/consolidated-private-beta` and keep the adjacent `ocr` folder.
2. Enter a private Transformice room on your account and use fictional chat. Accept visible-chat capture consent in the logger if prompted.
3. Click **Start live test** and confirm the separate local journal authorization. Return to Transformice with the chat open. The logger shows **Live test authorized** while waiting for the foreground game, then **Recording** when recording starts.

The button grants up to 12 minutes of approval in the current process. After expiry, capture stops and the tray and journal remain available with a **Live test expired** status. To run another test, choose **Exit** in the tray, reopen the logger, and explicitly authorize the new run. Closing the main window keeps the logger in the tray. The app preserves the verified-game-window restriction, normal capture mode, Pause, channel settings and disposable journal. The tray and main interface show **Capture disarmed** before approval. Pause is hidden while the test is disarmed or expired.

The in-app flow requires no command line, approval file, or helper script. The legacy controlled-launch path still rejects a launch without a valid one-use permit. OCR and viewport tracking are unchanged.

## Verification

The consolidated beta passed **378 Release regression assertions** and **15 compact replay assertions**. Its application and test source matches the approved expiry correction, which passed **25 controlled native-window checks** and **9 endurance assertions**. [Gameplay endurance evidence](GAMEPLAY_ENDURANCE.md)

The published Windows x64 executable passed its runtime probe, and all 42 pinned OCR files matched their hashes. A legacy launch without a permit was rejected. A disarmed smoke run exited cleanly with zero captures, OCR calls, or writes. Final live gameplay remains to be tested.
