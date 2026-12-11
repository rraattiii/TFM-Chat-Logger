# TFM Chat Logger

Private source repository for the unofficial Windows Transformice chat journal. Public distribution remains blocked.

The logger uses window-scoped capture, local Tesseract OCR and SQLite. Capture and journal storage both require explicit permission. Review builds and recording fixtures use separate journals.

## Build and test

Use Windows x64, PowerShell and the SDK pinned in `global.json`.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet run --project TFMChatLogger.Tests -c Release --no-build
```

`eng/Prepare-OcrPackage.ps1` prepares the pinned local OCR package for a separate build folder. The repository contains source and reviewed artwork. Keep journals, screenshots, OCR output, user settings and release binaries outside Git. [Artwork credits](VisualReview/CREDITS_AND_ASSETS.md)

Use the native-style replay for recording benchmarks. It reports OCR omissions, parsing or channel rejection, tracking failures and persistence failures separately. [Compact viewport fix and replay command](COMPACT_VIEWPORT_FIX.md)

## Private release candidate

The Windows x64 installer includes the app and OCR dependencies, offers a desktop shortcut, and preserves the installed journal and settings during updates and uninstall. Use the private installer instructions for setup, testing, shutdown diagnostics and known OCR limits. [Private release candidate](PRIVATE_RELEASE_CANDIDATE.md)

## Private beta

For everyday use, open the Windows x64 private beta in `release/private-beta`. Keep `TFMChatLogger.App.exe` beside its `ocr` folder.

On first run, the consent screen asks permission for visible-chat capture, local journal saving, and recording while Transformice is in the background. After you agree, recording starts automatically whenever the logger is running and verified chat is available. It suspends while Transformice is minimized. Private-message saving still requires a separate opt-in.

The beta reuses its existing local journal and preferences across launches. The installed logger has a separate profile. Pause, disabled recording options, and withdrawn consent persist. Granting capture again after withdrawal leaves automatic and background recording off until you enable them in Settings.

The separate controlled gameplay build in `release/consolidated-private-beta` still uses a disposable journal and a 12-minute test approval. [Controlled gameplay instructions](CONTROLLED_LIVE_TEST.md)

If recording pauses while you browse chat history, return to the newest messages and choose **Resume from latest chat**. [Resume behavior and verification](HISTORY_RESUME.md)

TFM Chat Logger is free. The optional **Support on Patreon** link opens the external page in your default browser. Hide it in **Settings → General**, or build with `-p:PatreonLinkEnabled=false` to hide the link and its setting for everyone using that build.

[Gameplay expiry verification](GAMEPLAY_ENDURANCE.md)
