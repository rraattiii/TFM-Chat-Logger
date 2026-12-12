# Build and test the release branch

This branch packages the v1.0.0 application. Use Windows x64, PowerShell 7.4 or later, and the .NET SDK pinned in [global.json](../global.json). Run the commands from the repository root.

```powershell
dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode
dotnet build TFMChatLogger.slnx -c Release --no-restore
dotnet run --project TFMChatLogger.Tests -c Release --no-build
```

Build the pinned OCR worker using [eng/Build-OcrNative.ps1 and the native build instructions](../eng/OCR_SOURCE.md). To package it, provide the Inno Setup compiler, the new OCR build directory and a fresh output location.

```powershell
./eng/Build-PrivateRc.ps1 -ReleaseVersion 1.0.0 -Iscc 'C:\Tools\InnoSetup\ISCC.exe' -NativeOcrBuild './release/native-ocr' -OutputDirectory './release/package-1.0.0'
```

Review builds and test fixtures use disposable journals. Keep genuine journals, gameplay screenshots, OCR output, user settings, and build binaries outside Git.

The [native-style replay](../COMPACT_VIEWPORT_FIX.md) distinguishes OCR omissions, parsing or channel rejection, viewport tracking failures, and persistence failures. See the [documentation index](README.md) for QA and licensing references.
