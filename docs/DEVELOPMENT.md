# Build and test the development branch

This branch carries the private beta source. The [release branch build guide](https://github.com/rraattiii/TFM-Chat-Logger/blob/release/v1.0.0/docs/DEVELOPMENT.md) covers the v1.0.0 installer. Use Windows x64, PowerShell, and the .NET SDK pinned in [global.json](../global.json). Run the commands from the repository root.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet run --project TFMChatLogger.Tests -c Release --no-build
```

[eng/Prepare-OcrPackage.ps1](../eng/Prepare-OcrPackage.ps1) prepares this branch's pinned OCR package. Keep the beta's executable next to its `ocr` folder. The installed logger uses a separate profile. The [controlled gameplay build](../CONTROLLED_LIVE_TEST.md) uses a disposable journal and time-limited approval. Keep genuine journals, gameplay screenshots, OCR output, user settings, and build binaries outside Git.

The [native-style replay](../COMPACT_VIEWPORT_FIX.md) distinguishes OCR omissions, parsing or channel rejection, viewport tracking failures, and persistence failures. See the [documentation index](README.md) for QA and licensing references.
