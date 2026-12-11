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

The isolated gameplay build authorizes a test through **Start live test** in the window. [Controlled live test instructions](CONTROLLED_LIVE_TEST.md)

If recording pauses while you browse chat history, return to the newest messages and choose **Resume from latest chat**. [Resume behavior and verification](HISTORY_RESUME.md)
