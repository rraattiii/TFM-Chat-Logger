# TFM Chat Logger

An unofficial Windows x64 journal for visible Transformice chat. TFM Chat Logger uses local Tesseract OCR and SQLite. It offers conversations, search, bookmarks, OCR corrections, exports, and local backups.

![TFM Chat Logger journal showing fictional conversations](docs/screenshots/journal.png)

## Install and use

Open the Windows x64 installer and follow Setup. The app asks for explicit capture approval on first launch. Saving and background recording can run automatically after you approve. Private-message saving and Windows startup are off on new profiles. The tray icon lets you open, pause, resume, or exit the logger.

[Installation and updates](INSTALL.md) · [Privacy](PRIVACY.md) · [Version 1.0.0 release notes](RELEASE_NOTES.md) · [Third-party notices](eng/THIRD_PARTY_RUNTIME.md)

If capture pauses while you browse chat history, return to the newest chat and choose **Resume from latest chat**. OCR is imperfect and capture suspends while the game is minimized. [Resume behavior](HISTORY_RESUME.md)

TFM Chat Logger is free. The optional **Support on Patreon** link opens the external page in your default browser. Build with `-p:PatreonLinkEnabled=false` to hide it.

## Build and test

Use Windows x64, PowerShell and the SDK pinned in `global.json`.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet run --project TFMChatLogger.Tests -c Release --no-build
```

`eng/Build-OcrNative.ps1` builds the PNG-only OCR worker from pinned sources. `eng/Build-PrivateRc.ps1 -ReleaseVersion 1.0.0 -NativeOcrBuild <path>` verifies and packages that worker in the Windows x64 installer. Review builds and test fixtures use disposable journals. Keep actual journals, game screenshots, OCR output, user settings, and release binaries outside Git. [Native build and source bundle](eng/OCR_SOURCE.md) · [Artwork credits](VisualReview/CREDITS_AND_ASSETS.md)

Use the native-style replay for recording benchmarks. It reports OCR omissions, parsing or channel rejection, tracking failures and persistence failures separately. [Compact viewport fix and replay command](COMPACT_VIEWPORT_FIX.md)

## Release verification

Version 1.0.0 remains a private draft pending final gameplay verification and Atelier 801's permission. [Release verification and outstanding checks](RELEASE_VERIFICATION.md)
