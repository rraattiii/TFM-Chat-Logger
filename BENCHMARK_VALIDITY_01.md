# Benchmark Validity Investigation 01

**The 0/15 result is reproducible on the original benchmark. It is a poor estimate of everyday recording.** The renderer made ordinary bracketed headers unusually difficult for Tesseract. A separate compact-layout control exposed a second problem in the release candidate. A stray footer glyph can push the viewport's last-known row below valid incoming messages. Both defects can prevent writes while recording still appears active.

## Comparison on identical inputs

The comparison used Private Beta 01 (`44ffe27`), the frozen release candidate (`ffef713`), and the spatial experiment (`746c3ba`). An offline harness used the same PNG bytes, pinned Tesseract package, raw TSV, independent source-color checks, private saving disabled, and disposable SQLite journals. The original suite uses annotated message-only crops and deliberately drops some OCR lines. The native-style controls use the existing WinForms fixture painter and the automatic locator's rectangles.

| Input | Beta 01 | Release candidate | Spatial |
| --- | ---: | ---: | ---: |
| Original spatial replay, intended messages saved | 1/15 | 0/15 | 2/15 |
| Original replay, historical saves during scrollback | 2 | 0 | 0 |
| Native-style 1280×720 replay, intended messages saved | 4/4 | 4/4 | 4/4 |
| Native-style 1000×590 replay, intended messages saved | 3/4 | 0/4 | 0/4 |
| Same compact fixture, footer removed in diagnostic crop, first three submissions saved | 3/3 | 3/3 | 2/3 |
| Authorized authentic fictional shaman crop, raw markers | 4/4 | 4/4 | 4/4 |
| Same authentic crop, verified room messages | 3/4 | 3/4 | 3/4 |

All three saved both intentional copies of the identical message in the 1280×720 replay. The static authentic screenshot established the recognition result only. All three used the same locator code, which returned no region on its full client image. The annotated crop yielded three exact usernames and two exact bodies. It cannot establish live capture coverage, scroll behavior, or the frequency of the compact-layout issue.

## Every release-candidate miss

Submission IDs are fictional markers. Repeated or reused markers are qualified by their replay sequence.

| Sequence | Submission | First decisive failure |
| --- | --- | --- |
| Ordinary | COPPER, first | Tesseract read the username's brackets as braces or a vertical bar. The parser rejected the header. |
| Ordinary | COPPER, second | Tesseract read the opening bracket as a brace and the closing bracket as a vertical bar or brace. Neither copy reached duplicate prevention. |
| Ordinary | MAPLE | Tesseract read the opening bracket as a brace. The parser rejected the header. |
| OCR dropout | LANTERN | Tesseract produced a brace followed by a space. The existing cyan-header repair did not validate that header, and parsing failed. |
| OCR dropout | PINE | The harness removed the initial usable row. Later reads either stayed inside another injected dropout or contained a malformed opening bracket and failed parsing. |
| OCR dropout | BRIDGE | Tesseract read the opening bracket as a vertical bar. The parser rejected the header. |
| OCR dropout | RIVER | The first appearance was removed by the injected blank read. The first usable read was classified Room, but established the positioned viewport baseline and generated no write. Spatial tracking retained the physical row and saved it. |
| OCR dropout | ISLAND | Tesseract read the opening bracket as a brace. The parser rejected the header. |
| Scrollback/return | POND | Tesseract corrupted the header and joined the marker with the following word. The later live frame still could not be parsed. |
| Scrollback/return | MAPLE | The live frame's opening bracket came back as a brace. Parsing failed. |
| Room transition | MAPLE | The opening bracket came back as a brace. Parsing failed. |
| Room transition | BRIDGE | The opening bracket came back as a vertical bar. Parsing failed. |
| Disjoint room transition | GLASS | Tesseract corrupted the opening bracket and parsing failed. The view was also disjoint and the tracker independently held it. |
| Wrapped/mixed | MARBLE | The bracketed name parsed. The original-color verification did not grant Room evidence. With private saving off, the recorder excluded the unclassified result. |
| Wrapped/mixed | MAPLE | The row parsed and was verified as Room. The viewport was still history-suspended. No write reached SQLite. The spatial run saved it. |

The original release-candidate replay attempted **zero writes**. No missed row reached the journal's insertion logic. SHA-256 matched the input PNG and output TSV across all three builds on **44 processed frames**. Production uses the unscaled crop and the same pinned OCR configuration. The actual locator found a crop on only **4 of the 26** original synthetic views, including the unchanged repeat. The original OCR benchmark bypassed that stage by supplying annotated crops.

### What the controlled variations showed

- **Synthetic typography.** The original four-row, 25 px Tahoma panel produced zero verified Room rows. Reducing font size to 18 px recovered two. Increasing only the per-word gap to 8 px recovered two. Applying both changes recovered three. The malformed brackets are visible in the raw TSV before parsing. The benchmark has value as a stress case, while its one renderer, scaling, and spacing substantially skew the headline result.
- **Compact fixture footer.** The 1000×590 locator crop contains an isolated OCR `-` near its lower edge. The baseline's true last message starts at crop y=82 and the isolated glyph starts at y=174. The first valid append starts at y=105. The release candidate uses the lowest positioned OCR line to project what was already visible and suppresses that append before SQLite. The old Beta uses textual overlap and does not apply that floor. The spatial prototype also incorporates the OCR tail as a safety bound. Removing the bottom 18 pixels of the synthetic crop recovered all three retained submissions in the release candidate. The 1280×720 fixture does not generate the stray footer token.
- **Privacy and limits.** The authorization settings were identical across runs. Neither a looser channel policy nor supplied ground-truth OCR was used to make the comparison pass. Native-style replay starts with a baseline, and the authorized gameplay evidence covers one static screenshot only. Live recurrence of the compact footer issue remains unverified.

## Reproduce and review

Build with the SDK in `global.json` using `dotnet restore TFMChatLogger.slnx -r win-x64 --locked-mode` and `dotnet build TFMChatLogger.slnx -c Release --no-restore`.

- Export synthetic inputs with `dotnet run --project TFMChatLogger.Tests -c Release --no-build -- --benchmark-validity-export <ignored-fixture-directory>`. To include the previously authorized fictional panel, pass the local annotation file before the output directory. Keep its image and metadata outside Git.
- Run with `--benchmark-validity-run <fixture-directory> <verified-ocr-directory> <local-output.json> spatial`. The command reads no installed journal. For the two frozen source comparisons, overlay only `BenchmarkValidityChecks.cs` and its CLI route into disposable source checkouts. Set the first line to `#define VALIDITY_BETA` for Beta 01 and omit it for the RC. Build and use `beta01` or `rc` as the final argument.
- The shared audit recorded raw TSV hashes, channel verdicts, capture geometry, write attempts, and a readback count from SQLite. The private repository carries source and this report. The raw trace, fixture pixels, authorized screenshot, local annotation, and database files stay local.

Keep the spatial prototype on its experimental branch. Use the original 0/15 result as an OCR stress test and the compact footer as a separate viewport regression case. This investigation changed the benchmark harness only. No app recognition or recording correction was applied.
