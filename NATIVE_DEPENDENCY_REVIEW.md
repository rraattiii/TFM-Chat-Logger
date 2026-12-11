# Native OCR dependency review

The old Windows worker packaged 42 files. The release worker ships as `tesseract.exe` and the unchanged `tessdata/eng.traineddata`. The app still passes in-memory PNGs over standard input and checks the worker and model SHA-256 values before launching the process. No OCR recognition source, model settings, parser, recorder, or interface code was changed.

| Advisory | Applicability to the reviewed app path | Release disposition |
| --- | --- | --- |
| Leptonica CVE-2026-137063 | The old dependency contained the affected byte-array stream reader. The app generates PNG frames locally and passes them to Tesseract's image reader, which is a different input path. The shipped library still required the fix. | Leptonica 1.87.0 with upstream fix `c493a776e6bc6cfb1d8d15152a0b74f3d15b33fd`. The build verifies the patch digest, checks that the affected source file changed, and verifies the resulting patch state. [Advisory](https://osv.dev/vulnerability/CVE-2026-137063) · [Upstream fix](https://github.com/DanBloomberg/leptonica/commit/c493a776e6bc6cfb1d8d15152a0b74f3d15b33fd) |
| libssh2, including CVE-2026-66032 | The old libcurl build loaded libssh2. The configured OCR command consumes PNGs on standard input and does not initiate SSH connections. The affected remote-server input is outside that command's use. | Curl is disabled in the release worker and libssh2 is absent from its dependency closure. [MSYS2 advisories](https://packages.msys2.org/base/mingw-w64-libssh2) · [libssh2 upstream security](https://libssh2.org/security/) |
| GIFLIB CVE-2026-26740 | The old Leptonica build loaded GIFLIB. The app supplies PNGs and requests OCR text. It does not call the affected GIF encoding operation. The fix is listed after the old GIFLIB release in the upstream history. | GIF support is disabled in Leptonica and GIFLIB is absent from the release worker. [Advisory](https://security-tracker.debian.org/tracker/CVE-2026-26740) · [GIFLIB history](https://github.com/aseprite/giflib/blob/master/NEWS) |

The build also excludes libarchive, TIFF, JPEG, JPEG 2000 and WebP. The PNG codec and zlib keep the versions used by the earlier candidate. The Leptonica patch is the only modification applied to dependency source. The application does not expose the native worker as a general image importer.

## Licenses and source

The replacement static worker uses the original permissive notices for Tesseract, Leptonica, libpng and zlib. It uses LLVM-MinGW, whose runtime notices are shipped with the installer. The new worker excludes the previous individually shipped LGPL and GPL libraries. The source bundle includes the checked archives, upstream patch, build script and toolchain provenance. The pinned package check remains in effect. [Native source instructions](eng/OCR_SOURCE.md) · [Third-party notices](eng/THIRD_PARTY_RUNTIME.md)
