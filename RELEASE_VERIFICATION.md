# TFM Chat Logger 1.0.0 release verification

This private draft uses the approved RC 2 application code and the rebuilt native OCR package. The application, core, infrastructure, and regression sources match RC 2. The earlier 42-file OCR package is superseded.

## Verified package

| Item | Result |
| --- | --- |
| Build source | `3d4165cbb41b333bdcd87bd37f8dc7768b950c3e` |
| Windows x64 installer | `TFMChatLogger-1.0.0-win-x64-Setup.exe`, 57,241,710 bytes. SHA-256 `e98b55221ca07c37f020245308bee5e90d9ed73f2bbdcdf6d96f812e49cddb7e` |
| OCR source and notices | `TFMChatLogger-1.0.0-ocr-source.zip`, 27,462,909 bytes. SHA-256 `09a4d6e755bc496b5ff9927023bdff5125be95f52db3ddbc8504079dfbc9f465`. All eight pinned source, patch and model entries were independently checked after archiving. |
| Release and package checks | Zero .NET build warnings or errors, 408 regression assertions, five published package checks, 50 transition/privacy cases, nine native geometry scenarios and the owned worker termination/recovery probe passed. |
| OCR comparison | All 176 comparisons across 22 fictional fixtures matched the previous worker's recorded recognition, parsing and privacy results. The production configuration parsed 55 of 84 expected messages, recognized 39 exact usernames and produced zero draft hits or private rows through the public gate in both runs. |
| Installer | All 17 isolated Windows 11 x64 checks passed. The upgrade removed the 40 known obsolete DLLs, preserved the disposable SQLite journal byte-for-byte and loaded the English model without initialization errors. Fresh install, consent defaults, shortcuts and uninstallation also passed. |

Rebuild the worker with `eng/Build-OcrNative.ps1`, then package it with `eng/Build-PrivateRc.ps1 -ReleaseVersion 1.0.0 -NativeOcrBuild <path>`. The fixture installer was built from the same recipe and staged payload using an isolated identifier. [Native source and build instructions](eng/OCR_SOURCE.md)

## Dependency security and licensing

The new worker contains the upstream Leptonica fix for CVE-2026-137063. It excludes the libssh2 and GIFLIB code paths and does not ship their binaries. The worker imports only Windows system libraries. The package contains the applicable third-party notices, and the draft includes the native source inputs and build instructions. [Dependency review](NATIVE_DEPENDENCY_REVIEW.md) · [Third-party notices](eng/THIRD_PARTY_RUNTIME.md)

The managed dependency versions and .NET 10.0.16 runtime are the same versions audited for the original candidate. The locked restore ran NuGet Audit with transitive dependencies enabled and completed without warnings. [NuGet audit scope](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages)

## Repository hygiene and publication

The original mirror audit checked 21 commits across 11 private branches. It found no secret findings, journal databases, backup files, captured videos, runtime binaries or logs. Release screenshots come from the fictional review fixture. The release updates and assets were checked separately. [Fictional screenshots](docs/screenshots/README.md)

The repository remains private. Publication requires explicit approval, documented Atelier 801 permission for the distributed behavior, and final authorized gameplay verification of this installer. The app and installer are unsigned. Verification used fictional offline fixtures. Final live gameplay with this package remains pending. [Unpublished GitHub draft](https://github.com/rraattiii/TFM-Chat-Logger/releases/tag/untagged-00c2463c660c989196ed)
