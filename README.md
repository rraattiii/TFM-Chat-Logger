# TFM Chat Logger

Private source repository for the unofficial Windows Transformice chat journal. Public distribution remains blocked.

The logger uses window-scoped capture, local Tesseract OCR and SQLite. Capture and journal storage require separate authorization. Review builds and recording fixtures use separate journals.

## Build and test

Use Windows x64, PowerShell and the SDK pinned in `global.json`.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet run --project TFMChatLogger.Tests -c Release --no-build
```

`eng/Prepare-OcrPackage.ps1` prepares the pinned local OCR package for a separate build folder. The repository contains source and reviewed artwork. Keep journals, screenshots, OCR output, user settings and release binaries outside Git. [Artwork credits](VisualReview/CREDITS_AND_ASSETS.md)

Use the native-style replay for recording benchmarks. It reports OCR omissions, parsing or channel rejection, tracking failures and persistence failures separately. [Compact viewport fix and replay command](COMPACT_VIEWPORT_FIX.md)

## Consolidated private beta

The Windows x64 build in `release/consolidated-private-beta` includes the compact viewport fix, in-app authorization, history Resume, and the expiry correction. Keep `TFMChatLogger.App.exe` beside its `ocr` folder.

Double-click the executable, allow visible-chat capture, and confirm **Start live test** in a private room with fictional chat. Recording starts automatically when the game and chat are available. Room and tribe saving are enabled by default. Foreground-only capture is the default, with separate opt-ins for background capture and private-message saving.

The beta keeps a separate journal for each launch. It leaves the installed logger, its journal, and its settings alone. Capture stops after 12 minutes and the tray remains available. To run another test, exit from the tray and reopen the beta. [Controlled gameplay instructions](CONTROLLED_LIVE_TEST.md)

If recording pauses while you browse chat history, return to the newest messages and choose **Resume from latest chat**. [Resume behavior and verification](HISTORY_RESUME.md)

[Gameplay expiry verification](GAMEPLAY_ENDURANCE.md)
