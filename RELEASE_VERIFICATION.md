# TFM Chat Logger 1.0.0 release verification

The release uses the approved RC 2 application source and pinned dependencies. This release branch changes packaging and documentation. The installer stays local while the security, licensing, publisher-permission and final gameplay checks are open.

## Package and tests

| Item | Verified result |
| --- | --- |
| Build source | `99a0d7b8dbff9fbfc238ccbb59cf0ee1a8b6c111`. No changes to application, core, infrastructure, regression sources or lockfiles from RC 2. |
| Installer | `TFMChatLogger-1.0.0-win-x64-Setup.exe`, 64,295,143 bytes, built with Inno Setup 7.1.1. SHA-256 `98249d8904ac4468fcdbfc10694c4d80adeb37a4f70de53a1554db21df03a972`. |
| Release verification | Zero build warnings or errors, 408 regression assertions, five packaged runtime and OCR probes, 50 recording and privacy scenarios, nine native geometry cases, and successful OCR worker termination and recovery. |
| Installer verification | All 17 isolated checks passed on Windows 11 x64. The suite installed RC 2, updated it in place to 1.0.0, uninstalled it and installed 1.0.0 cleanly. It verified settings defaults, shortcuts, startup registration, all 42 pinned OCR files, and removal of QA artifacts. The fictional SQLite file stayed byte-for-byte intact. |
| Distribution | The GitHub release is an unpublished private draft. Its three attached images show the fictional review build. The binary and checksum remain local pending clearance. [GitHub draft](https://github.com/rraattiii/TFM-Chat-Logger/releases/tag/untagged-00c2463c660c989196ed) |

The installer harness now waits for the previous QA uninstaller to finish deleting its own files and reads the registered QA uninstaller path. This fixed a test-cleanup race when reinstalling the QA identity. The normal installation and journals were outside the test.

Reproduce the package with `eng/Build-PrivateRc.ps1 -ReleaseVersion 1.0.0` using the SDK pinned in `global.json`, the verified Inno Setup compiler and a pinned OCR archive cache. For the installer suite, pass `-ReleaseVersion 1.0.0 -PreviousVersion 1.0.0-rc.2` to `eng/Test-PrivateRcInstaller.ps1` with the new package and earlier executable.

## Dependency security

- NuGet's transitive advisory query against nuget.org reported no package advisories. The self-contained .NET and Windows Desktop runtime is 10.0.16. Microsoft's .NET 10 release metadata listed 10.0.16 as the latest runtime on December 12, 2026. The runtime probe checks the bundled runtime and native SQLite 3.55.0 source ID. [NuGet audit](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages) · [Microsoft .NET 10 metadata](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json)
- The MSYS2 catalog check covered all 35 pinned packages. It flags Leptonica 1.87.0-2 for **CVE-2026-137063** and the bundled libssh2 1.11.1-4 for multiple advisories, including **CVE-2026-66032**. The packaged Tesseract binary imports Leptonica and libcurl, and the bundled libcurl imports libssh2. Published fixed builds or backports must be checked against the exact Windows binaries before distribution. OCR consumes locally generated PNG data. Normal operation does not expose an image-file import or connect to an SSH server. Reachability in TFM Chat Logger was not established. [MSYS2 security catalog](https://packages.msys2.org/security) · [Leptonica advisory](https://osv.dev/vulnerability/CVE-2026-137063) · [libssh2 advisories](https://security-tracker.debian.org/tracker/source-package/libssh2)
- The catalog's GCC advisory **CVE-2023-4039** concerns AArch64 compiler output. The package targets Windows x64. GIFLIB 6.1.3 needs an applicability check against **CVE-2026-26740**, which upstream lists as fixed after that release. The audited GIFLIB recipe has a MinGW build patch. The package catalog alone does not establish native security coverage. [GCC advisory](https://access.redhat.com/security/cve/cve-2023-4039) · [GIFLIB upstream release history](https://github.com/aseprite/giflib/blob/master/NEWS)
- The pinned Tesseract 5.5.5 and libarchive 3.8.11 are security-fix releases. curl's upstream advisory table listed no vulnerabilities for 8.24.0. OpenSSL 4.1.1 is a security-fix release. These checks establish provenance and advisory status for those versions. [Tesseract release](https://github.com/tesseract-ocr/tesseract/releases/tag/5.5.5) · [libarchive release](https://github.com/libarchive/libarchive/releases/tag/v3.8.11) · [curl 8.24.0](https://curl.se/docs/vuln-8.24.0.html) · [OpenSSL 4.1.1](https://github.com/openssl/openssl/releases/tag/openssl-4.1.1)

## Repository hygiene

A local mirror of the private GitHub repository contained 11 branches and 21 reachable commits before the release branch. Gitleaks 8.30.1 reported zero findings over that history. A separate tracked-path scan found no journals, backup files, captured videos, runtime binaries or logs in the mirrored history. The only historical PNGs were the two credited interface assets. Commit emails in the mirror used a GitHub noreply address. The release screenshots are generated locally using the fictional review fixture and exclude desktop and live game captures. These are bounded checks of the fetched refs and files. [Screenshot gallery](docs/screenshots/README.md)

## Publication gates

1. Obtain documented permission from Atelier 801 that covers the distributed behavior, including background capture and the scope of private-chat logging. Confirm any conditions on the Patreon link.
2. Complete final authorized gameplay verification on the installer that will be released.
3. Resolve the native advisory findings and verify exact fixed binaries. Rebuild and rerun the installer and recorder regressions if the native packages change.
4. Complete the exact corresponding-source and replacement review for the packaged native libraries. The installer includes archive notices, build provenance and supplemental license texts. Review Inno Setup's commercial-use guidance against project revenue and donations. [Third-party notices](eng/THIRD_PARTY_RUNTIME.md)

The executable and installer are unsigned. The checksum identifies the local artifact. A code-signing certificate and SmartScreen experience have not been verified.
