# Native OCR source and build instructions

The release draft includes `TFMChatLogger-1.0.0-ocr-source.zip`. It contains the source archives for Tesseract, Leptonica, libpng, zlib, libtiff and libjpeg-turbo, the upstream Leptonica fix, the unchanged English model package, the build instructions and the license notices. The archive manifest identifies the public upstream URLs and SHA-256 hashes. The toolchain notice identifies the exact LLVM-MinGW release.

To rebuild the worker independently, extract the source bundle on Windows x64. Install PowerShell 7.4 or later, Git, CMake and Ninja. Use the URL and SHA-256 in [the toolchain manifest](ocr-toolchain.json) to obtain and verify LLVM-MinGW. Extract it, then point `-Toolchain` at its top directory. Run this from the extracted bundle:

```powershell
./Build-OcrNative.ps1 -Destination ./native-build -ArchiveCache ./archives -Toolchain 'C:\Tools\llvm-mingw'
```

The worker and model appear under `native-build/ocr`. The script applies the upstream Leptonica fix and builds Tesseract 5.5.5 with PNG support for its input. It retains TIFF and JPEG because Leptonica's embedded font initialization requires both libraries. It disables curl, libarchive and unused codecs including GIF. The source, model, page segmentation mode and journal processing use the same recognition implementation as RC 2. OpenMP is disabled in this build. The logger already ran OCR with one thread.

The shipped app checks the SHA-256 values of its OCR worker and model. A source rebuild creates a standalone worker that can run independently. To package a rebuilt worker, verify its imports and complete the regression checks before pinning the worker hash and rebuilding the app. [Native source pins](ocr-native-sources.json) · [Third-party licenses](THIRD_PARTY_RUNTIME.md)
