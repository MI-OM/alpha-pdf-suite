# Spike Results

Results of the technical spike in `docs/06-SPIKE-PLAN.md`. Each item records its outcome, measurements, and findings. Measurements are from the development machine (Intel i5-1235U, about 8 GB RAM, Windows 11 x64) unless stated otherwise.

| Item | Status | Outcome |
|---|---|---|
| S0 Skeleton, CI, fixtures | Done | **Pass.** CI is green on Windows, macOS (arm64), and Linux (first at `2d40760`, again at `7da2c2a`). Fixtures are byte-identical across OSes except where PDFium renders text: see findings 8 and 15 |
| S1 Tiled rendering | Windows done; Linux and macOS not measured | **Pass on Windows** against every target. The pipeline tests pass on all three OSes in CI (`7da2c2a`). Interactive measurements on Linux and macOS, and worker memory limits there, are still open |
| S2 Document-text accessibility | Built; verified on Windows through UI Automation | **Promising.** The tree and keyboard reading behave as designed, with one focus event per key, and there is no measurable frame-pacing cost (A/B benchmark). Real screen-reader checks (NVDA, Narrator) are pending with the maintainer; Orca and VoiceOver need Linux and a Mac |
| S3 Printing | Windows done; macOS and Linux planned and estimated | **Pass on Windows.** The worker prints with exact page geometry and vector output, but slowly: about 1 s and 256 KB per page with Print to PDF. macOS and Linux have a researched plan and estimates, not yet a proof of concept |
| S4 qpdf from .NET | Done | **Pass on all three OSes** (CI at `62a2efe`, run 41327508609): AES-256 encryption, decryption, Unicode metadata, and full rewrites, all checked with PDFium as an independent reader |
| S5 Redaction method | Done; runs in the worker since 2026-11-06; ADR-0006 proposed | **Pass on all three OSes** (CI at `29ed037`, run 41338226605). No canary survives in any of the 7 canary fixtures (13 canaries), and all 7 negative controls are rejected, each by the check meant for it. Glyph-level probe: **yes** for the three fonts tried, with caveats for real-world fonts (finding 36). Still to do: run it in the worker, and write ADR-0006 |
| S6 Packaging | Done; ADR-0005 proposed | **Pass on all three OSes** (Package workflow at `81ab077`, run 41356497705). The MSIX, DMG, AppImage and .deb each installed on a fresh runner and launched the S1 viewer, which rendered the 2,000-page fixture and loaded qpdf in the worker. Packages are NativeAOT and 18–24 MB. Over two runs, a first launch after installing reached the window in 0.07–0.62 s and the first page in 0.15–2.4 s; the AppImage took 1.7–3.6 s to the window. Not yet distributable: the MSIX has a test certificate, and Gatekeeper rejects the DMG, which is not notarised |

## Go/no-go (2026-11-01)
The spike ran from 2026-10-21 to 2026-11-01. This section applies the rules in spike plan §6 to each outcome. The ADRs in `docs/adr/` turn the outcomes into proposed decisions, which a maintainer accepts or changes.

| Item | Outcome | Rule (spike plan §6) | Result |
|---|---|---|---|
| S1 Tiled rendering | Pass on Windows. The pipeline tests pass on all three OSes, and the packaged builds render on all three. Interactive measurements on Linux and macOS are not done | S1 and S2 pass: commit to Avalonia | Rendering is not a blocker. The commitment to Avalonia waits on S2 |
| S2 Document text | Built, and verified through UI Automation on Windows. Real screen-reader checks are not done | As above. Windows only: the maintainer chooses. Fails on Windows: Qt 6 comparison | **Open.** The NVDA and Narrator checks decide it |
| S3 Printing | Pass on Windows. Estimated 2–3 days for Linux and 2–5 days for macOS | Too costly on macOS or Linux: use the OS default handler there | Not too costly on these estimates. Build the native routes in Milestone 1, with the default handler as the fallback (ADR-0001) |
| S4 qpdf from .NET | Pass on all three OSes | Fails: compare a PDFBox sidecar with an in-house writer | qpdf is the structural engine (ADR-0002) |
| S5 Redaction method | Pass on all three OSes; every negative control rejected | Fails: redaction moves to v2 | The rebuild method is v1's redaction (ADR-0006) |
| S6 Packaging | Pass on all three OSes | Fails on an OS: not supported there | Packaging blocks no platform (ADR-0005) |

**Overall:**
- **Ready for Milestone 1:** the engine, the worker, redaction and packaging.
- **Not yet ready:** Avalonia, the one framework choice the spike was run to test. That waits only on S2: until NVDA and Narrator read document text line by line, ADR-0001 should not be accepted.
- **No platform is declared supported yet.** PRD §6 also requires accessibility testing and native smoke tests, which are open for macOS and Linux.

**Before Milestone 1** (the roadmap's Milestone 0 gate):
- Run the S2 checklist with NVDA and Narrator (maintainer).
- Accept, change or reject ADR-0001 to ADR-0006.
- Decide the open questions the ADRs depend on (spike plan §9):
  - the project licence (ADR-0004)
  - the Apple Developer Program, and the Windows signing route (ADR-0005)
  - the product name

**Carried into Milestone 1 as work:**
- redaction and qpdf operations in the worker (finding 37): **done 2026-11-06**, see "After the spike"
- worker limits on Linux and macOS (finding 12)
- reading order (finding 16), and hiding hidden-layer text from screen readers (finding 32): **both done 2026-11-06** for what the document declares ("After the spike"). Reading order for untagged pages still needs a decision
- proofs of concept for macOS and Linux printing
- Orca and VoiceOver checks, and the S1 measurements on Linux and macOS
- locked publish restores (finding 42)

## S0 — Skeleton, CI, and fixtures (2026-10-21)

### Built
- `.NET 10.0.402` SDK, Avalonia 12.1.4, PDFium chromium/8111 (bblanchon 158.0.8111), xunit.v3 4.0.2 on Microsoft.Testing.Platform.
- Projects:
  - `PdfSuite.Pdf.Abstractions`
  - `PdfSuite.Pdf.Pdfium`: project-owned `LibraryImport` bindings, a thread-safe read adapter, and an authoring API.
  - `PdfSuite.Pdf.Worker`: a self-test host.
  - `PdfSuite.App`: an empty Avalonia shell.
  - `tools/PdfSuite.FixtureGenerator`
  - `tests/PdfSuite.Spike.Tests`
- Central package management, lock files, NuGet audit, warnings as errors.
- CI matrix workflow and packaging scaffold (`.github/workflows/`). These have not run yet, because the repository has not been pushed.
- `PdfSuite.Pdf.Qpdf` is not created yet. It has no code until S4.

### Evidence
- The CI steps were run locally from a clean checkout in this order, and all passed: locked restore, Release build, tests, fixtures, worker self-test.
- `dotnet build` succeeded with 0 warnings and 0 errors.
- `dotnet test` passed 15 of 15 tests in about 25 s.
- The fixture generator produces 8 fixtures and `manifest.json`. Two separate runs produced byte-identical files (SHA-256 compared).
- The worker self-test opened the 2,000-page fixture in its own process and printed `{"pageCount":2000,"firstPage":{"width":612,"height":792}}`. Its exit codes are 0 for success, 1 for an unreadable document, and 2 for a usage error.
- The App window opened. Time to window for a Release build, JIT, framework-dependent:
  - first launch: 11.7 s (probably Defender's first-run scan)
  - warm launches: 3.5 s and 2.9 s

  The PRD target is under 3 s. S6 measures NativeAOT and ReadyToRun builds.

### Findings
1. **`FPDFPage_GenerateContent` takes time proportional to the document's page count**, so writing content to every page of an N-page document is quadratic.

   | Pages appended (one rectangle each) | Time |
   |---|---|
   | 200 | 0.87 s |
   | 400 | 3.1 s |
   | 800 | 14.6 s |

   - Empty pages are not affected.
   - Inserting at the front does not help.
   - **Workaround:** build 100-page chunk documents and append them with `FPDF_ImportPages`. This gave 2,000 pages in 1.6 s in the probe, and cut the fixture generator from 94 s to about 10 s.
   - **Product impact:** whole-document operations that edit every page (OCR text layers, flattening, rasterising redaction, batch stamping) must use chunking or a similar approach. Single interactive edits cost about 50 ms each at 2,000 pages, which is acceptable.
   - Track this as an input to S5 and the OCR milestone.
2. **PDFium output is not reproducible as written.**
   - Every save gets a random `/ID`.
   - Every new document and embedded file gets the current `/CreationDate`.
   - PDFium has no API to set either. The generator overwrites both in place (they have a fixed length, so cross-reference offsets stay valid), and the fixtures are then byte-reproducible.
   - The app must not do this to user documents. It only matters for test fixtures.
3. **Telemetry in dependencies.** Avalonia.BuildServices sends build telemetry, and the test platform sends test telemetry. Both are now disabled at repository level and verified (`docs/licensing/dependency-inventory.md` §3). Earlier local builds probably sent Avalonia's anonymous build data.
4. **The PDFium NuGet packages ship no licence or notice files.** Notices must come from the matching release archive. This is a release blocker, tracked in the inventory.
5. **xunit.v3 4.x needs the Microsoft.Testing.Platform runner** (`global.json` → `test.runner`). The VSTest adapters are no longer needed.
6. **A local `dotnet publish -r` rewrites the committed lock files.**
   - It adds a RID section to the lock files, and CI's RID-less locked restore then fails with `NU1004`. That is what happened on the first CI run (2026-10-22, `d01bf8d`), on all three OSes: a `win-x64` publish made for the S6 check was committed.
   - Fixed by regenerating the lock files.
   - `Directory.Build.props` now sends RID restores to `obj/packages.<rid>.lock.json`. Verified by repeating the publish: the committed lock files were unchanged.
7. **The v4 GitHub Actions run on the deprecated Node 20.** They were moved to checkout v7, setup-dotnet v6, upload-artifact v7, and download-artifact v8 (all Node 24), with `persist-credentials: false`.
8. **PDFium output is not byte-identical across operating systems.**
   - At `2d40760`, every OS passed every step: locked restore, build, 15 tests, fixture generation, and the worker self-test. Job times: Windows 85 s, macOS arm64 52 s, Linux 34 s.
   - The informational comparison of fixture hashes failed, so at least one fixture differs between Linux and Windows or macOS.
   - The job log and hash artifacts need a GitHub sign-in to read. CI now also publishes each OS's hashes as public annotations, so the next run shows which fixtures differ.
   - **Explained in finding 15:** only the fixture rendered with PDFium differs, plus the manifest's line endings.

### Not yet covered by S0
- **Password-protected, metadata, JavaScript, bookmark, hidden-layer, and vector-art canary fixtures.** They need qpdf or raw object writing, and arrive with S4 and S5.

## S1 — Out-of-process tiled rendering (2026-10-31)

### Built
- **`PdfSuite.Pdf.Remote`** (new project):
  - A length-prefixed binary protocol over the worker's stdin and stdout.
  - `WorkerClient`, with a watchdog that kills a worker whose request takes longer than 15 s.
  - `DocumentSession`, which restarts a crashed worker and reopens the document. After 3 restarts within 30 s it gives up and enters a *Failed* state.
  - On Windows, a Job Object: committed-memory cap (default 1.5 GB), the worker killed when the app's handle closes (including when the app crashes), and no Windows Error Reporting dialog if the worker crashes.
- **Worker `--serve` mode:**
  - One thread makes every PDFium call, in arrival order.
  - A reader thread queues requests and drops cancelled ones that have not started.
  - It keeps 8 pages loaded and exits when stdin closes.
  - Tiles are capped at 4096 × 4096 px.
  - Errors carry codes, never document content.
- **`IPdfDocument.RenderRegion` and `PageSize.ToPixels`:** the worker and the view use the same pixel rounding, so the tile grid always matches what the engine draws.
- **App:**
  - `DocumentView` with a tile cache: least recently used tiles are dropped first, under a 384 MB budget, and tiles drawn in the current frame are never evicted.
  - Low-resolution page previews at 0.3 px/pt, drawn under missing tiles.
  - Requests in priority order: previews of visible pages, then visible tiles, then one viewport above and below. Requests for tiles that leave that range are cancelled, with at most 24 in flight.
  - **Open PDF…** through the native file dialog, a status bar, and error messages from the UI copy rules.
  - `--benchmark`, `--software`, `--tile`, and `--kill-worker` options.
- **10 new tests on a real worker process:**
  - page sizes, and the open error for invalid data
  - text drawn exactly where the page has it
  - tiles matching the full page
  - cancellation
  - worker kill, session restart, and giving up after repeated crashes
  - the Windows memory limit
  - the worker ending when the client is disposed

  The total is 25, all passing locally.

### Measurements (Windows)
Machine: i5-1235U, 12 logical cores, Windows 11 x64, scaling 1.0, 1000 × 701 DIP viewport, Release build, JIT. The document is `large-2000-pages.pdf`, and scrolling runs at a constant 3,000 DIP/s. Raw results are in `docs/research/s1-benchmarks/`.

| Target | GPU, 256 px tiles | GPU, 512 px tiles | Software, 256 px tiles |
|---|---|---|---|
| First page sharp after opening, < 2 s | **0.84 s** ✅ | **0.47 s** ✅ | **0.43 s** ✅ |
| Frame interval p95 ≤ 33 ms (100% / 25% / 400% / 800%) | 17.4 / 17.3 / 17.4 / 17.3 ms ✅ | 17.3 / 17.3 / 17.2 / 17.3 ms ✅ | 31.2 / 31.4 / 31.5 / 31.3 ms ✅ (barely) |
| No UI stall > 100 ms (worst frame) | 51 ms ✅ | 34 ms ✅ | 35 ms ✅ |
| App + worker < 1 GB (peak working set) | 641 MB ✅ | 636 MB ✅ | 468 MB ✅ |
| Frames with blank tiles while scrolling | 0% at 100%, 400%, 800% | 0.2% at 25% only | 0% |
| Killing the worker mid-scroll | App keeps running; recovered in **200 ms**; no blank frames | not run | not run |
| Tile latency p50 / p95 (request to drawn) | 2.3 / 7.3 ms | 3.2 / 8.5 ms | 1.9 / 8.0 ms |
| Worker render time p50 / p95 | 0.07 / 2.3 ms | 0.36 / 2.9 ms | 0.07 / 2.2 ms |

- **Drawing cost:** the UI thread spends under 0.2 ms per frame drawing (p95), so frame pacing is set by the compositor, not by the view.
- **Visual check:** a window capture shows correct pages, text, and images, with no seams.
- **Startup:** process start to window took 5.5 s on a cold first launch of a fresh Release build, against 2.9–3.5 s warm in S0. This is S6's problem: NativeAOT and ReadyToRun. S6 measured both (finding 39).
- **Re-measured after S2 (finding 19):** six further runs with the GPU and 256 px tiles met every S1 target. The worst frame was 36 ms and p95 17.6–18.5 ms at all zoom levels.

### Findings
9. **Tiles differ from a full-page render only where a glyph crosses a tile edge.**
   - PDFium snaps each glyph to whole pixels from the bitmap's origin, so a straddling glyph can be anti-aliased differently in two adjacent tiles.
   - At 1.5×: 0.25% of the page's pixels differ, all within 12 px of a tile edge, with per-channel deltas up to about 130.
   - A magnified side-by-side comparison shows no visible seam: a straddling stroke is marginally heavier.
   - The test now asserts identical pixels away from tile edges, and fewer than 1% differing in total.
10. **Software rendering is just within budget.** p95 31.2–31.5 ms against 33 ms: frames alternate between 16.7 ms and 33 ms. Machines and VMs without GPU acceleration will be close to the limit. This needs measuring on Linux (S1) and in remote-desktop sessions.
11. **The tile cache probably dominates app memory.** The app's working set is about 600 MB with GPU rendering, against 468 MB combined with software rendering. That fits the 384 MB tile budget plus GPU-side copies of the tiles, but this is inferred, not profiled. A smaller budget is an easy lever if memory matters more than revisiting pages.
12. **Worker memory limits exist on Windows only.** (Linux and macOS limits added 2026-11-06; see "After the spike".) The Job Object cap is verified by a test: a 512 MB allocation is refused under a 256 MB cap, and the worker keeps serving. No limit is applied yet on Linux or macOS. `RLIMIT_AS` is expected to conflict with the .NET runtime's large address-space reservations (not yet tested), so cgroups on Linux are the likely route; macOS is to be investigated.
13. **A cancelled open can leave a document open in the worker until it exits.** This is acceptable for the spike; it needs a close-on-late-arrival rule before Milestone 1. **Fixed 2026-11-06:** the client closes the document when the late answer arrives.
14. **A .NET patch release broke CI with no code change.**
    - On 2026-10-25, .NET 10.0.14 and SDK 10.0.403 were released.
    - With `global.json` set to `rollForward: latestFeature`, `actions/setup-dotnet` installs the newest 10.0 SDK.
    - That SDK implicitly references `Microsoft.NET.ILLink.Tasks` 10.0.14, while the lock files recorded 10.0.13. The locked restore then failed on all three OSes (run 41165944204, `59ef911`).
    - **Fix:** the SDK is pinned exactly (`rollForward: disable`). Moving to a new SDK is now a deliberate commit that updates `global.json` and the lock files together (README).
    - **Consequence:** .NET security patches arrive only when someone bumps the pin. That needs a routine, monthly after Patch Tuesday, because self-contained builds ship the pinned runtime.
15. **PDFium's writing is identical across operating systems; its rendering is not.**
    - CI at `7da2c2a` (run 41166246083) was green on all three OSes, with all 25 tests passing, including the 10 worker-pipeline tests on macOS and Linux.
    - The published hashes showed that 7 of the 8 fixture PDFs are byte-identical on Windows, macOS, and Linux.
    - The exception was `canary-image.pdf`, the only fixture made by *rendering* text into pixels. Its hash differed on all three OSes.
    - The cause is not yet investigated. The likely explanation is that non-embedded standard fonts (Helvetica) are substituted or rasterised differently on each OS.
    - `manifest.json` differed on Windows only, because of .NET's OS-dependent JSON line ending.
    - **Fixes:** the canary label is now drawn with a built-in 5×7 pixel font instead of PDFium rendering, and the manifest is written with `\n`. **Confirmed by CI at `e0e27b0` (run 41167292876): every fixture and the manifest are byte-identical on Windows, macOS, and Linux.**
    - **Consequence for testing:** tests that compare rendered pixels need a baseline per OS (or tolerances). Tests that compare written PDFs can compare bytes across OSes.
    - **Consequence for the product:** the same document can look slightly different on each OS when its fonts are not embedded. This is normal for PDF viewers, but it should be documented, and it matters for the visual-regression corpus.

### Still open for S1
- **Linux (X11 and XWayland) and macOS:** the interactive benchmark and a visual check. CI runs the pipeline tests on all three OSes.
- **Worker memory limits on Linux and macOS:** done 2026-11-06 and passing in CI ("After the spike").
- **Display scaling above 1.0:** tile size in device pixels is implemented, but not yet measured.

## S2 — Document-text accessibility (2026-10-31)

### Approach
Avalonia exposes no text pattern to assistive technology. Issue #22168 is still open with no comments. Upstream PR #22178, which only defines the shared text contract (+1,428 lines), is open with no reviews and labelled *api-needs-review*. The Windows TextPattern and AT-SPI text handlers would follow in later PRs, and nothing is listed for macOS.

So S2 does not wait for that work. It uses the one channel every screen reader on every OS supports, **keyboard focus**:
- **Engine:** `IPdfDocument.GetTextLines` returns each line's text and bounds. The worker serves it (`GetTextLines` request).
- **View:** `DocumentView` is exposed as a *Document* named after the file. It hosts a *Group* per page ("Page N of M") for the visible pages and the page being read, and inside each group a focusable *Text* element per line, drawn with a highlight while focused.
- **Pages without text:** the page group itself takes focus and is named "Page N of M, no text on this page", or "…, the text on this page could not be read" if extraction failed.
- **Keys:**
  - ↓/↑: next or previous line, across pages
  - PageDown/PageUp: next or previous page
  - Ctrl+Home/End: first or last page
  - Space: scroll

  The view scrolls to keep the focused line in sight. Tab enters the document once (`TabNavigation = Once`) and returns to the last reading position.

### Evidence (Windows, UI Automation)
`tools/spike/s2-uia-check.ps1` starts the app on `image-only-middle-page.pdf`, prints the UI Automation tree, presses keys, and logs the focused element and the UIA focus-changed events. Those events are what NVDA and Narrator announce.

```
Document: Document | image-only-middle-page.pdf
  Group: Page 1 of 3  (6 text lines)
      Text | Text page 1
      Text | document update report index policy account archive record s...
Down       -> Text | Text page 1                              (1 focus event)
Down       -> Text | document update report index policy...   (1 focus event)
Down       -> Text | section document update report index...  (1 focus event)
PageDown   -> Group | Page 2 of 3, no text on this page        (1 focus event)
Down       -> Text | Text page 2                              (1 focus event)
Up         -> Group | Page 2 of 3, no text on this page        (1 focus event)
Up         -> Text | analysis review table section...         (1 focus event)
Ctrl+End   -> Text | Text page 2                              (1 focus event)
Ctrl+Home  -> Text | Text page 1                              (1 focus event)
```

Against the S2 questions:

| Question | Windows (UIA) | Real screen reader |
|---|---|---|
| (a) Can the user hear the page text? | ✅ Each line is a named Text element and takes focus | NVDA and Narrator pending (checklist below) |
| (b) Can the user move line by line? | ✅ ↓/↑, one focus event per line, across page boundaries | Pending |
| (c) Can the user move to the next page? | ✅ PageDown; a text-less page is announced as such | Pending |
| (d) Can the user find their position after scrolling? | Focus stays on the reading line during mouse scrolling; the next ↓ continues from it and scrolls back to it. Each line sits in a group named "Page N of M" | Pending: does the reader announce the page group? |

Orca (Linux) and VoiceOver (macOS) are untested. They need a Linux environment and a Mac.

### Findings
16. **PDFium returns text lines in content-stream order, not visual reading order.**
    - In `canary-text.pdf`, the "CANARY-01" line is drawn above the filler but written after it, so it comes last. A test pins this behaviour.
    - For untagged PDFs, what a screen-reader user hears therefore depends on how the file was produced.
    - Sorting lines top-to-bottom would break multi-column pages, so the spike keeps the engine's order.
    - **v1 needs a reading-order decision:** use the structure tree for tagged PDFs, and layout analysis or a column-aware heuristic for untagged ones. PdfPig (Apache-2.0) has layout analysis and is a candidate.
    - **Tagged pages done 2026-11-06:** they are read in structure-tree order ("After the spike"). Untagged pages still follow the file, pending the layout-analysis decision.
17. **Keyboard focus is a viable route to document text without a text pattern.** It is cross-platform in principle, because it relies only on focus events. It has known limits, which the manual checks will size:
    - no continuous "say all" (each line is its own focus stop)
    - no character or word navigation through the document, beyond what a reader's review cursor offers on the focused line
    - no keyboard text selection
    - possible extra verbosity from announcing roles
    - These are what a real text pattern would add later. They do not block S2's pass criteria.
18. **Arrow keys now move a visible reading highlight instead of scrolling.** For sighted keyboard users the effect is similar (the view follows the line), and Space and the mouse wheel still scroll freely. Confirm this design in UI review.
19. **An S2 change caused 100–250 ms stalls; found by A/B benchmark and fixed.**
    - The first S2 build invalidated the view's layout on every scroll step and every tile arrival, even when there were no page elements to move.
    - In a first A/B round (4 runs with the reading elements and 4 without), 5 of 8 runs had a stall over 100 ms, the worst at 254 ms, in both variants. The view also ran up to about 900 extra render passes per second.
    - **Fix:** invalidate layout only when page elements are added or removed, or when existing ones need to move.
    - A second round (3 + 3 runs, `docs/research/s2-benchmarks/`) had **no frame over 50 ms in any of 24 phase runs** (worst 36 ms) and **no extra render passes**.
    - p95 was 17.6–18.5 ms in every phase, with or without the reading elements. **The reading elements have no measurable frame-pacing cost.** They add about 10 MB of allocation per 15 s scroll phase.
    - Garbage collection runs 1–6 full collections per phase in both variants (likely bitmap memory pressure), with 3–37 ms of total pause and no stalls.
20. **Avalonia's animation-frame callback also runs on render passes caused by invalidation**, not only once per display frame. The benchmark now counts callbacks under 2 ms apart as extra ticks rather than frames. Without that, the earlier statistics were diluted, for example a 0.14 ms median "frame" in one run.

### Manual screen-reader checklist (Windows)
Prerequisites: install NVDA (free, from nvaccess.org), and build the app (`dotnet build PdfSuite.slnx`). Then open the test document:

```bash
dotnet run --project src/PdfSuite.App -- fixtures/generated/image-only-middle-page.pdf
```

With NVDA running, then again with Narrator (Win + Ctrl + Enter):

1. Press **Tab** once from **Open PDF…**. Expected: the document name is announced.
2. Press **↓**. Expected: "Text page 1" is announced. This tests (a).
3. Press **↓** twice. Expected: the next two lines are read. This tests (b).
4. Press **PageDown**. Expected: "Page 2 of 3, no text on this page" is announced. This tests (c).
5. Press **↓**. Expected: "Text page 2" is announced. Note whether "Page 3 of 3" is announced as you enter the page. This tests (d).
6. Scroll away with the mouse wheel, then press **↓**. Expected: reading continues from the last line, and the view scrolls back to it. This tests (d).
7. Note anything distracting: repeated role words ("text", "grouping"), lag, or anything not read.

Pass: steps 2–5 work in both readers. Record what was heard for each step here.

## S3 — Printing (2026-10-31)

### Built (Windows)
- **Where the document is parsed:** only in the worker, as PRD §8 requires.
  - The app shows the Print dialog (`PrintDlgW`) and passes the chosen printer name, its DEVMODE settings (which carry copies and collation), and the page range to the worker.
  - The worker opens the printer (`CreateDC`) and draws each page with PDFium's Windows-only `FPDF_RenderPage`, so pages go out as GDI drawing commands, not bitmaps.
- **Placement:**
  - each page centred on the paper at actual size
  - shrunk only if larger than the printable area
  - turned a quarter if its orientation differs from the paper's
- **App:** a **Print…** button and Ctrl+P. Messages: "Sent N page(s) to <printer>.", "Printing was cancelled.", and "We couldn't print the document. Check the printer, then try again."
- **Code size:** about 300 lines of Windows interop (`GdiPrinter`, `WindowsPrintDialog`) plus about 70 lines of protocol and client code.
  - It took about half a day, including measurement and the dialog investigation.
  - The hang watchdog allows 30 s plus 10 s per page for a print request.

### Evidence
- **Worker test** (`Print_ToMicrosoftPrintToPdf_ProducesEveryPageAtTheRightSize`) prints `simple-text.pdf` to Microsoft Print to PDF with an output file. It checks three pages, 612 × 792 pt, ink where the heading is, and a blank margin. It is skipped where that printer is not installed.
  - It passes locally.
  - CI at `842f7f8` (run 41196193897) is green on all three OSes. Whether the test ran or skipped on the GitHub Windows runner is not visible without signing in to read the logs.
  - **Settled 2026-11-06:** the test summary in the Windows job at `2357e4e` shows 71 passed and only the 3 explicit probes skipped, so it runs and passes on the GitHub Windows runner.
- **Dialog check** (`tools/spike/s3-print-dialog-check.ps1`, passed):
  1. Ctrl+P opens the dialog.
  2. The script confirms "Microsoft Print to PDF" is selected (it never presses Print otherwise).
  3. Print starts a job: the driver's Save dialog appears.
  4. Cancelling the Save dialog makes the app report "Printing was cancelled."
- **Fidelity and cost:** measured by printing to Microsoft Print to PDF and comparing with the original, rendering page 1 at 2 px/pt.

| | simple-text (3 pages) | large-mixed (first 50 pages) |
|---|---|---|
| Time until the file was complete | 4.1 s | 48.1 s (about 1 s per page) |
| Output size | 683 KB (original: 3.5 KB) | 12.8 MB |
| Page 1 size | 612 × 792 pt, unchanged | unchanged |
| Page 1 content | 41 text objects → 2,259 vector paths, 0 images | 46 text → 2,541 paths; the image stays an image |
| Pixels differing by more than 25% luminance | 2.0% | 1.3% |

A side-by-side crop showed the printed text matching the original in position and shape, marginally heavier.

### Findings
21. **Windows printing works, but text is printed as glyph outlines.** Quality is vector and geometry is exact. The cost is about 1 s and about 256 KB of spool data per page with Microsoft Print to PDF, and print-to-PDF output has no extractable text.
    - PDFium can send real GDI text instead (`FPDF_SetPrintTextWithGDI`, as Chrome does), but **the prebuilt binaries do not export it**: it needs the `PDFIUM_PRINT_TEXT_WITH_GDI` build flag, checked against the DLL's export table.
    - So faster, smaller printing would need **our own PDFium build**. Flathub already requires building PDFium from source, so the two decisions should be made together.
    - Not yet measured on a physical printer. Printing real pages is your choice to make, not the spike's.
22. **On Windows 11 the classic `PrintDlgW` call shows the modern "Windows Print" dialog**, which is hosted by a system process. It says "This app doesn't support print preview".
    - Preview in that dialog needs the WinRT printing APIs (`Windows.Graphics.Printing`). This is a v1 UX decision.
    - The driver's Save dialog is parented to the app's window.
23. **Two robustness bugs found and fixed while building S3:**
    - The client's reader thread could crash the whole app if reading a dead worker's exit code threw (seen as `UnauthorizedAccessException` when it raced with disposal). That would have defeated S1's crash isolation; it is now caught.
    - The worker died on an exception type its request handler did not list (`EntryPointNotFoundException` for a missing PDFium export). Any unexpected exception now becomes an error response that names only its type, and the worker keeps serving.
24. **Cancelling a print-to-file Save dialog is a cancellation, not an error.** `StartDoc` fails with `ERROR_CANCELLED`; the worker returns 0 pages and the app says "Printing was cancelled."
25. **Printing needs the worker to reach the print spooler.** Any future OS sandbox for the worker must allow that, or printing moves to a small separate broker process. Record this in the process-isolation ADR.

### macOS and Linux: plan and estimates (researched, not built)
Same rule: the app never parses the document. Both OSes use CUPS, so one approach can cover both: **hand the original PDF to the OS print system**, which renders it in its own sandboxed filter processes.

| | Recommended route | Dialog | Estimate | Main risks |
|---|---|---|---|---|
| **Linux** | xdg-desktop-portal **Print** (`PreparePrint` shows the native dialog; `Print` takes a file descriptor of the PDF), over D-Bus with Tmds.DBus, which Avalonia already brings in. Works inside Flatpak too | The portal's (GTK or KDE) | 2–3 days | The portal is missing on minimal desktops (fall back to CUPS `lp`); CUPS filters render with Poppler or Ghostscript, so output can differ from PDFium |
| **macOS** | libcups (`cupsGetDests` and `cupsPrintFile`) with a small Avalonia print dialog. Later, `NSPrintPanel` through Objective-C interop for the native look | Own dialog first; native later (+3 days) | 2 days, or 5 with the native panel | Quartz renders the PDF, so output can differ from PDFium; Objective-C interop without a binding library is laborious |

**Fallback where none of this works:** render pages in the worker at printer resolution and send raster images to CUPS. This matches PDFium exactly, but jobs are large.

**Confidence: low to medium.** These are estimates from documentation, not measurements. Each route needs a 1-day proof of concept on a real machine (spike plan §9: Linux environment and Mac access).

## S4 — qpdf from .NET (2026-10-31)

### Built
- **`tools/qpdf/fetch-qpdf.ps1`:**
  - Downloads qpdf 12.4.2's official prebuilt archive for a runtime identifier: Windows x64 and arm64, Linux x64 and arm64, macOS arm64 and x64.
  - Checks it against a SHA-256 pinned in the script (from qpdf's published checksum list), and refuses and deletes it on a mismatch.
  - Copies the library files to `artifacts/qpdf/native/<rid>/`. A second run with the same version does nothing.
  - CI runs it before restore. A build without it fails with an instruction.
- **`PdfSuite.Pdf.Qpdf`:**
  - project-owned `LibraryImport` bindings to qpdf's C API
  - a resolver that loads the versioned library file by path, and on Linux first loads the libraries qpdf's archive bundles
  - `QpdfStructure`: AES-256 encryption (PDF 2.0, revision 6) with permissions; decryption; document information read and write through qpdf's object API; full rewrites, optionally "inspectable" (decoded streams, no object streams)
  - `PdfText.Contains`: searches raw bytes for text as a literal, as hex in either case, and as UTF-16BE
- **`PdfiumDocument.GetMetadata`,** so qpdf's output is checked by an independent reader.

### Evidence
CI at `62a2efe` (run 41327508609) passed on Windows x64, Linux x64, and macOS arm64. On every runner the pinned qpdf archive downloaded and verified (1–3 s), the native library loaded (on Linux, after preloading its bundled libraries), and all 39 tests passed. 8 of them are new:
- **Encryption:** AES-256 output has `/V 5 /R 6`. PDFium refuses it with no password and with a wrong one, and opens it with either the user or the owner password.
- **Decryption:** with the right password, the output opens unencrypted. With a wrong one, qpdf reports a password error (code 4).
- **Metadata:** "Résumé – naïve test ✓" round-trips through qpdf, and PDFium reads it identically, also after encryption. A null value removes a key.
- **Full rewrite:** keeps only the current revision, so the earlier revision's canary is gone. A negative control proves the search does find that canary in the first revision on its own.
- **Determinism:** unencrypted rewrites are byte-identical.
- **Invalid input:** raises `QpdfException`.

### Findings
26. **qpdf works from .NET with pinned, verified official binaries for all six targets.** No NuGet package was needed: the only one, `QPdf.RuntimeLibraries`, is a community package stuck on 11.9.1.
    - The Linux archive bundles **LGPL libraries** (GnuTLS and its dependencies), which brings distribution obligations; Windows and macOS do not.
    - Building qpdf with only its own crypto provider would remove them. Decide that together with building PDFium ourselves (findings 21 and Flathub).
27. **qpdf's `qpdf_set_info_key` stores the bytes it is given, not text.** A UTF-8 title came back intact through qpdf, but was stored as raw bytes (`<52c3a973…>`) that every other reader would show as "RÃ©sumÃ©". Metadata now goes through qpdf's object API (`qpdf_oh_new_unicode_string`), and the test checks with PDFium.
28. **Some of qpdf's C functions throw C++ exceptions instead of returning an error.**
    - Setting encryption while deterministic IDs are on raised `SEHException` on Windows. On Linux and macOS a C++ exception crossing into .NET aborts the process.
    - The code avoids that combination, and the bindings document the hazard.
    - **This is another reason qpdf must run only in the worker,** where a crash is contained.
29. **PDFium writes text as hex strings in `TJ` arrays,** for example `[<43414E4152592D3031>] TJ`. A literal byte search for a canary therefore never matches, and a leak check built on one passes vacuously.
    - `PdfText.Contains` searches all common forms, and every leak test now needs a negative control that proves the search can fail.
    - Font encodings that remap codes are still not covered; S5's verifier adds text extraction for those.

## S5 — Redaction method and verifier (2026-11-01)

### Built
- **`PdfSuite.Pdf.Redaction`:**
  - **`Redactor`** builds a new document and never edits the source:
    - Each page with an area is rendered at 216 dpi, annotations included, and the areas are filled black, rounding outwards. The page becomes a single image.
    - Every other page is copied unchanged, in runs.
    - qpdf then applies the scrub policy and writes the file once, as a single revision:
      - the catalog keeps only `/Type` and `/Pages`
      - `/Info` and the file ID are removed
      - page actions, page metadata, private application data and beads are removed from every page
      - annotation actions, page links, reply links, and links that lead outside the output are removed
    - The result goes through the verifier, and a file that fails is never returned.
  - **`RedactionVerifier`** is public and does not trust how the file was made. It runs 7 checks:
    - single revision, with nothing after the last `%%EOF`
    - pages match the source in number and size
    - no document-level content
    - no page objects outside the page tree
    - each redacted page is exactly one image, with no annotations
    - text removed
    - areas render solid black
  - **How the text check works:**
    - The secrets are the source's text under each area, plus any extra terms the caller gives.
    - Each secret is looked for in PDFium's text extraction of the output.
    - It is also looked for in every string, every content-stream string operand, and every other stream in the file. Unreferenced objects are included, through a qpdf rewrite that keeps them.
  - **`ContentStrings`**, a small content-stream lexer: literal and hex strings, comments, and inline images skipped.
- **qpdf:** `QpdfEdit`, an object-level editor (also used by the fixture generator), with `OpenEverything`, `AllObjects`, dictionary keys, string and stream reads, and stream replacement.
- **PDFium:**
  - `GetTextInArea`: the text runs whose character centres are inside a rectangle
  - page import by range
  - page sizes on the writer
  - a total object count
  - text-object and font bindings for the probe
- **Fixture `canary-document-level.pdf`:**
  - CANARY-07 drawn as vector rectangles, with no text
  - canaries in the Info title (08), XMP metadata (09), a JavaScript open action (10), a bookmark (11), structure-tree alt text (12), and a hidden layer (13)
  - a link from page 2 to page 1
- **`GlyphProbeTests`:** explicit-only tests for the v2 question.

### Evidence
CI at `29ed037` (run 41338226605) passed on Windows x64, Linux x64, and macOS arm64: locked restore, Release build, tests, fixture generation, and worker self-test. 61 tests pass, 22 of them new; the three probe tests are explicit-only and were run by hand on Windows. All 10 fixtures, including the qpdf-written `canary-document-level.pdf`, are byte-identical on the three OSes.
- **Every canary fixture**, redacted at its manifest target, loses every canary from page text, from the decoded bytes, and from attachments. The exception is CANARY-03, which by design stays on page 2, where its shared form XObject is still used. The verifier reports that as a warning.
- **Unaffected pages keep their text.** Output is byte-identical across runs.
- **Negative controls:** each must be rejected, by the check meant for it:

| Control | Rejected by |
|---|---|
| Black box drawn over the text, full save | text removed; redacted page is one image (and coverage passes, as it should) |
| Text object deleted and box drawn, saved incrementally | single revision. The current revision is clean, but cutting at the first `%%EOF` gives back the original |
| A correct redaction, then an incremental update | single revision, and nothing else |
| A correct redaction, then the canary set as `/Title` | document-level content; text removed |
| A correct redaction, then a note annotation with the canary | redacted page is one image; text removed |
| A correct redaction, then a link to a page outside the page tree | stray pages |
| A correct redaction, checked against an area that was never filled | areas covered |

- **PDF syntax is not reported as text:** "Page", "Type", "Resources", "Tf", "Do", "12" and "0" are all reported absent from a correct redaction.
- **Cost:**
  - Redacting 2 pages of the 2,000-page fixture takes 5.5 s: 0.8 s to rebuild and scrub, and 4.7 s to verify. The output grows from 4.9 MB to 6.0 MB.
  - A one-page text fixture grows from 1.3 KB to 229 KB.

### Findings
30. **The rebuild method held on every canary location in the plan,** with nothing found by either reader.
    - Rendering costs the redacted pages their text, links and sharpness. Each such page adds about 230–560 KB in these fixtures, more where it has images or colour.
    - UI copy must say this before the user applies a redaction (`docs/04-UI-COPY-AND-PRODUCT-RULES.md`).
31. **A raw byte search cannot verify redaction: it matches PDF syntax.**
    - A redacted "Page" would always be found in `/Type /Page`, and "12" in `12 Tf`. Decoded image data would match short secrets by chance.
    - So the verifier searches text-bearing places only: strings, content-stream string operands, and the data of other streams such as metadata, attachments and scripts. It skips images, font programs and ICC profiles. Images are checked by rendering instead.
    - **Known blind spots:**
      - text held in names or in inline image data
      - Type 3 glyph procedures, which are searched raw
      - fonts whose codes are not their characters (for drawn text, text extraction covers this)
32. **PDFium extracts text from hidden layers.** CANARY-13, in a layer that is off by default, comes back from `GetPageText`.
    - That makes the verifier and `GetTextInArea` more cautious, which is right.
    - But S2's reading elements would read hidden text aloud to screen-reader users when sighted users don't see it. Filter text by layer visibility before Milestone 1. **Done 2026-11-06,** with limits ("After the spike").
33. **PDFium's page copy drops references to pages it is not copying.** A link on a kept page to a redacted page arrives with no `/Dest`. This was checked directly, because a deep copy would have brought the whole original page back.
    - The redactor drops such links itself too, so it does not depend on PDFium's behaviour.
    - The stray-pages check catches the failure if either safeguard is lost.
34. **qpdf keeps the first half of an existing file ID, and PDFium's is random.** Redaction output was not reproducible until the scrub removed `/ID`, so that qpdf derives both halves from the content. The root cause is the same as finding 2.
35. **The verifier's limits are deliberate and fail closed:**
    - Only text with its character centre inside an area is a secret. Partly covered characters are still rendered away, but not checked.
    - A secret that also appears on a kept page is only a warning.
    - A secret that happens to match something on a kept page that is not page text, such as a form value, makes verification fail, and the redaction is refused.
36. **Glyph-level probe (v2): yes, for text PDFium can map back from Unicode.**
    - **Method:** remove "CANARY-01" from the middle of "Name: CANARY-01 Phone: 555-0100" by replacing its text object with two new ones, in the same font, size and matrix, placed at the original character origins.

    | Font | Text set | Kept characters moved | Pixels changed outside the area | Ink left inside | Secret in bytes |
    |---|---|---|---|---|---|
    | Helvetica (standard, not embedded) | yes | 0 pt | 0 | 0 | no |
    | Arial, embedded TrueType | yes | 0 pt | 0 | 0 | no |
    | Arial, embedded as a CID font (Identity-H) | yes | 0 pt | 0 | 0 | no |

    - **Caveats:**
      - PDFium can set a text object's character codes (`FPDFText_SetCharcodes`) but has no call to read them. So the probe went through Unicode, and depends on the font mapping each character back to one code. That holds for these fonts, but not for fonts without a ToUnicode map, ligatures, codes that share a character, or Type 3 fonts.
      - The test text has no kerning or character spacing (`TJ` offsets, `Tc`, `Tw`), so drift inside a kept run is untested.
      - Images and vector art under an area need separate handling.
    - **v2 route:** parse content streams ourselves (`ContentStrings` is a start) to get the codes and their positions, then rebuild with `FPDFText_SetCharcodes`.
    - **Side finding:** PDFium's own simple-TrueType embedding makes `-` extract as U+00AD (soft hyphen). The verifier normalises soft hyphens and no-break spaces.
37. **The spike runs redaction in-process; the product must run it in the worker.** It parses untrusted files with PDFium and qpdf, and on Linux and macOS a qpdf C++ exception ends the process (finding 28). Milestone 1 needs worker messages for redact and verify.

### Still open for S5
- ADR-0006, v1 redaction method and verification: proposed (`docs/adr/0006-v1-redaction-method.md`)
- moving redaction into the worker: done 2026-11-06 ("After the spike")

## S6 — Packaging in CI (2026-11-01)

### Built
- **`tools/package/`** (Windows PowerShell 5.1 and PowerShell 7, plus one POSIX sh script):
  - `publish.ps1`: publishes the app and the worker for one runtime identifier into one folder, as NativeAOT (for packages) or self-contained ReadyToRun (for comparison only). Symbols go to a separate folder. It fails if the worker, PDFium or qpdf is missing.
  - `package-windows.ps1`: an MSIX for a full-trust desktop app, with a `pdf-suite` execution alias. It is packed with `makeappx` and signed with `signtool`. The test certificate is created in memory on every run and never enters a certificate store; its public part is written next to the package.
  - `package-macos.ps1`: `PDF Suite.app` with an `Info.plist` and an icon. Every Mach-O file is signed ad hoc with the hardened runtime. The DMG has the usual link to Applications.
  - `package-linux.ps1`:
    - an AppImage, built with appimagetool and the AppImage runtime at pinned, SHA-256-verified versions
    - a .deb that installs to `/opt/pdf-suite`, declares the libraries the app loads at run time, and adds a `pdf-suite` command and a desktop entry
  - `smoke-test.ps1` and `smoke-test.sh`: launch the app several times with `--smoke-test` and report startup times as public annotations.
  - A placeholder icon drawn in code, with no image files or third-party art.
- **App:**
  - `--smoke-test` opens a file, waits until the first page is sharp, and asks the worker for qpdf's version. It writes startup times to JSON, and exits with 0 only if both worked.
  - The benchmark's JSON no longer uses reflection (finding 38). It has the same fields, plus the code generation mode.
  - `IsAotCompatible` runs the AOT and trimming analyzers on every build.
- **Worker:** loads qpdf, so packages carry it for each runtime identifier, as the product will need (finding 37). A new `GetEngineInfo` request returns qpdf's version, and `--self-test` prints it.
- **Package workflow** (`.github/workflows/package.yml`), on pushes that change code:
  - one job per OS: locked restore, fixtures, NativeAOT and ReadyToRun publishes, smoke tests of both folders, the packages, and a list of linked libraries
  - then each package installed on a fresh runner and launched:
    - the MSIX on Windows, after trusting the test certificate
    - the DMG on macOS, with a Gatekeeper assessment
    - the .deb in a bare `ubuntu:24.04` container
    - the AppImage on Ubuntu
- One new test: the worker reports the qpdf version it loaded.

### Evidence (Windows, development machine)
- **Build and tests:** the Release build has 0 warnings, and 62 tests pass (the 3 explicit probes are skipped). The worker self-test prints `"qpdfVersion":"12.4.2"`.
- **NativeAOT:** both programs publish with no AOT or trimming warnings, with warnings treated as errors.
- **MSIX:** built and signed, 22.4 MB. It was not installed on this machine: that needs the test certificate imported into the machine's TrustedPeople store, which is left to CI's throwaway runners.
- **Startup:** smoke tests on `large-2000-pages.pdf`, run back to back, 4 runs each. Times are from process start to the window, and to the first page sharp:

| Build | Folder | First run | Warm (runs 2–4) |
|---|---|---|---|
| NativeAOT (packages) | 53.6 MB, 15 files | 393 ms / 682 ms | 168–186 ms / 307–341 ms |
| Self-contained ReadyToRun | 133.8 MB, 238 files | 1,363 ms / 1,881 ms | 373–431 ms / 578–650 ms |
| Framework-dependent build output (JIT), as measured in S0 and S1 | Needs .NET installed | 1,118 ms / 1,615 ms | 641–646 ms / 951–958 ms |

- **What "first run" means here:** the first launch after publishing, with the files still in the OS cache. The very first NativeAOT launch, straight after compiling, took 525 ms / 1,176 ms. True cold starts are what the CI install jobs measure, on fresh runners.
- **The full S1 benchmark on the NativeAOT build** (two runs, GPU, 256 px tiles):
  - p95 frame interval of 17.4–18.5 ms at every zoom level, no blank tiles, and peak app plus worker memory of 541 MB. Scrolling is no worse than with the JIT.
  - The first run had one 238 ms stall at 400%. GC paused for only 12 ms in that whole phase, so GC does not explain it. The second run had no stall over 50 ms; its worst frame was 37 ms.
  - Treated as an outside interruption, not reproduced. Worth watching in Milestone 1.
- **What the NativeAOT folder holds (win-x64):**
  - the app: 18.0 MB
  - Skia: 11.1 MB
  - PDFium: 7.2 MB
  - qpdf: 7.1 MB, with OpenSSL linked statically
  - ANGLE: 5.1 MB
  - the worker: 1.8 MB
  - HarfBuzz: 1.7 MB
  - the MSVC runtime, from qpdf's archive: 1.6 MB

  Symbols kept out of packages: 184 MB.

### Evidence (CI)
The Package workflow at `81ab077` (run 41356497705) passed on all three OSes. The CI workflow on the same commit (run 41356497684) also passed: 62 tests, and all 10 fixtures byte-identical across the OSes. Both passed again at `63e874f` (runs 41357234415 and 41357234604), which gave a second set of first-launch times.

**Every package installed on a fresh runner and launched.** Each launch rendered the first page of the 2,000-page fixture and loaded qpdf 12.4.2 in the worker. The first launch after installing is a cold start. Times are from process start to the window, and to the first page sharp:

| Package and machine | Package | Installed | How it was installed | First launch, two runs | Warm (runs 2–3) |
|---|---|---|---|---|---|
| MSIX, Windows Server 2025 runner | 22.4 MB | 53.7 MB | Test certificate trusted, then `Add-AppxPackage`. Started through its `pdf-suite` alias, then uninstalled cleanly | 231 / 395 ms; 399 / 736 ms | 114–151 / 248–309 ms |
| DMG, macOS arm64 runner | 24.1 MB | 51 MB | Mounted, and the app copied to /Applications | 285 / 1,054 ms; 617 / 2,418 ms | 109–179 / 286–482 ms |
| .deb, bare `ubuntu:24.04` container | 18.4 MB | 55 MB | `apt install`, which pulled in 18 packages, ICU and DejaVu fonts among them. Removed cleanly | 71 / 146 ms; 105 / 194 ms | 54–91 / 128–179 ms |
| AppImage, Ubuntu 26.04 runner (`ubuntu-latest`) | 21.6 MB | Runs in place | None: it mounted itself with FUSE | 3,561 / 3,818 ms; 1,698 / 1,969 ms | 176–187 / 283–290 ms |

- **macOS signing:** the installed bundle verifies (`valid on disk`, `satisfies its Designated Requirement`), with the flags `adhoc,runtime` and no team identifier. Gatekeeper's assessment: `rejected`.
- **Published folders, in the packaging jobs** (first run at `81ab077`). These are not fresh machines: the files had just been written. Window / first page sharp:

| OS | NativeAOT folder | First run | Warm | ReadyToRun folder | First run | Warm |
|---|---|---|---|---|---|---|
| Windows x64 | 53.6 MB, 15 files | 91 / 212 ms | 82–93 / 196–199 ms | 133.8 MB, 238 files | 534 / 762 ms | 375–392 / 602–648 ms |
| macOS arm64 | 51.2 MB, 7 files | 398 / 722 ms | 151–155 / 409–417 ms | 142.6 MB, 229 files | 1,259 / 3,257 ms | 318–341 / 724–833 ms |
| Linux x64 | 54.6 MB, 15 files | 93 / 180 ms | 96–97 / 184–185 ms | 133.2 MB, 238 files | 2,022 / 2,179 ms | 378–401 / 523–564 ms |

- **Linked libraries on Linux (`ldd`):**
  - Both NativeAOT executables need only glibc (`libc`, `libm`).
  - Skia needs fontconfig, FreeType and their dependencies.
  - qpdf needs libstdc++, zlib, and GMP, through its bundled GnuTLS and Nettle.
- **Build time:** a packaging job takes 2–3.5 minutes. Compiling both programs with NativeAOT takes 37–73 s of that.

**Fixed after the first run,** and confirmed by the run at `63e874f`:
- **A false failure:** the Windows step that smoke-tests the published folders reported a failure although all six runs passed. `smoke-test.ps1` ended without setting an exit code, so the step read a stale `$LASTEXITCODE`. The step does not block, so the run still passed.
- **Two undeclared libraries:** the .deb now also declares `libgmp10` and `libfreetype6`, which `ldd` showed are linked (finding 47).

### Findings
38. **NativeAOT works for both programs.**
    - The worker already compiled cleanly.
    - The app's only blocker was the S1 benchmark, which serialised anonymous types by reflection (IL2026, IL3050). It now builds `JsonObject`s.
    - Avalonia 12.1.4, SkiaSharp, HarfBuzzSharp and the project's own bindings produced no AOT or trimming warnings, with warnings treated as errors.
    - **One trap:** a `JsonArray` collection initialiser calls the generic `Add<T>`, which is not AOT-safe, unless the elements are typed `JsonNode`. The analyzer caught it at build time.
39. **Startup meets the PRD target (under 3 s) with room to spare.** Warm, NativeAOT shows the first page sharp in about 0.3 s, against 0.6 s for ReadyToRun and 0.95 s for the plain build output.
    - S0's 2.9–3.5 s warm for the framework-dependent build did not reproduce: the same build took 0.64 s today.
    - Defender scanning a new build, or machine load, would explain it, but that is not verified.
40. **NativeAOT also makes the app smaller:** 53.6 MB in 15 files, against 133.8 MB in 238 files for ReadyToRun. About 32 MB of the folder is native libraries the project does not compile: Skia, PDFium, qpdf, ANGLE, HarfBuzz and the MSVC runtime.
41. **`PublishAot` in a project file makes the lock files depend on the OS.**
    - Restore then adds the build machine's runtime identifier (`win-x64` here). Lock files written on Windows would fail CI's locked restore on Linux and macOS (`NU1004`).
    - So `PublishAot` is passed at publish time, and `IsAotCompatible` runs the analyzers in ordinary builds.
42. **Publishes restore packages that no lock file checks.** For NativeAOT, that is the ILCompiler package for the runtime identifier (36 MB for `win-x64`), at the version the pinned SDK sets. Locking it needs one of:
    - declaring every runtime identifier in the projects, which adds all three ILCompiler packages to every restore
    - committing a lock file per runtime identifier for every project in the publish graph (15 files)

    Decide in Milestone 0, in ADR-0005. It is recorded in the inventory.
43. **Building NativeAOT locally on Windows needs `vswhere.exe` on PATH.** The ILCompiler build targets call it by name, but the Visual Studio installer does not put it on PATH. The error is misleading ("The filename, directory name, or volume label syntax is incorrect"). `publish.ps1` adds it.
44. **A trimmed fallback does not work with two programs in one folder.** Each is trimmed against its own code, which produces two different versions of the same framework files. So the comparison build is ReadyToRun and untrimmed. If NativeAOT ever had to be dropped, the worker would need its own folder and runtime.
45. **Every AppImage contains LGPL-2.1 code:** the AppImage runtime links libfuse statically. Shipping an AppImage brings the same kind of obligations as qpdf's Linux libraries (finding 26). The .deb does not add this.
46. **Ad hoc signing with the hardened runtime is enough to run, not to distribute.**
    - The app loads its own ad hoc signed libraries under the hardened runtime without the library-validation exception, and NativeAOT needs no JIT entitlement. So the bundle needs no entitlements at all.
    - But Gatekeeper rejects it, so a copy downloaded with a browser would not open normally. Distributing on macOS needs a Developer ID and notarisation, through the Apple Developer Program.
47. **A bare container checks a .deb's dependencies only as far as its base image goes.**
    - apt installed everything the package declares, and the app ran.
    - But `ldd` found two linked libraries the package did not declare directly. FreeType (Skia) came in through fontconfig, and GMP (qpdf's crypto) is part of every Ubuntu base image. Both are now declared.
    - So dependency lists should come from `ldd` plus the libraries loaded at run time, not from a passing install alone.
48. **The AppImage's first launch took 3.6 s and 1.7 s in two runs, against 0.07–0.62 s for the installed packages.**
    - Its warm launches took 0.18 s, still two to three times the .deb's 0.05–0.09 s.
    - The likely cause is reading the compressed image through FUSE, cold on the first launch. That is not investigated.
    - It is the only package measurement over the PRD's 3 s target, and it is a first launch on a CI runner.
49. **NativeAOT has the edge on every OS.**
    - Over two runs, a first launch after installing reached the first page in 0.15–2.4 s. The slowest was macOS, at 2.4 s in one run and 1.05 s in the other, so cold starts on CI runners vary a lot between runs.
    - In the packaging jobs, the ReadyToRun build's first runs took 1.3–3.3 s to the first page. That is 3.6 to 12 times as long as NativeAOT in the same job.
    - This supports NativeAOT as the v1 build mode (ADR-0005).

### Still open for S6
- **ADR-0005,** packaging and distribution channels: proposed (`docs/adr/0005-packaging-and-distribution.md`). It covers the build mode, formats, signing and notarisation, and locking publish restores (finding 42).
- **Signing:** notarisation, which needs the Apple Developer Program, and a real Windows signing route (spike plan §9).
- **The AppImage:** its slow first launch (finding 48), and the LGPL obligations it brings (finding 45).
- **A real Linux desktop:** the Linux packages ran under Xvfb only. A Wayland session with XWayland is still to be tried, together with the S1 Linux measurements.
- **Other architectures:** packages for Linux arm64, macOS x64 and Windows arm64 were not attempted.

## After the spike (2026-11-06)
Work done after the spike, which the go/no-go section carried into Milestone 1. It does not depend on any decision still open.

### Redaction and qpdf operations in the worker (findings 13, 28 and 37)
- **New worker requests:**
  - `Redact` returns the redacted file and the verifier's report. If verification fails, it returns the report and no file.
  - `Transform` covers encrypt, decrypt, set metadata and rewrite.
  - `GetMetadata` reads document information.
- **What travels:** each request carries the whole document, so it does not depend on what the worker has open.
- **Errors:**
  - A wrong or missing password is reported like a password-protected open.
  - Any other qpdf failure crosses the process boundary as its error code only, because qpdf's own message can quote the file.
- **Client:** `WorkerClient` has `RedactAsync`, `EncryptAsync`, `DecryptAsync`, `SetMetadataAsync`, `RewriteAsync` and `GetMetadataAsync`, with hang allowances sized for long operations.
  - The worker handles one request at a time, so a long redaction holds up rendering for any document open in the same worker. Whether heavy operations get their own worker is a Milestone 5 design question.
- **Shared types:** the redaction and permission types moved to `PdfSuite.Pdf.Abstractions`, so the app needs no engine reference to ask for these operations.
- **No document text in exception messages:** `RedactionFailedException`'s message now names only the failed checks, because exception messages end up in logs. The report holds the details, which can quote the document.
- **Finding 13 fixed:** when an open is cancelled after the worker has started it, the client closes the document as soon as the late answer arrives.

**Evidence (Windows, development machine):**
- **9 new tests,** each through a real worker process:
  - Redaction gives byte-identical output to redacting in-process, and returns the verifier's warnings.
  - A failing verification returns its failures and no file, and the exception message does not contain the secret.
  - Encryption needs the password in PDFium, and decryption removes it. A wrong password is a password error.
  - Metadata and rewrites match in-process output byte for byte.
  - Invalid data is a qpdf failure, and the worker keeps serving.
  - 30 opens cancelled at different moments leave no document open.
- **The finding 13 test was checked against the bug:** with the fix disabled, it failed in 3 runs out of 3, leaving 11–12 of the 30 documents open.
- **Totals:** 71 tests pass (3 explicit probes skipped), and the Release build has 0 warnings.
- **NativeAOT:** once the SDK was bumped (finding 50), the worker with these requests published with no warnings, and the smoke test passed.
- **CI at `97cefbe`** (runs 42162820337 and 42162820338) passed on all three OSes, with these requests and the patched runtime.
  - Every package was rebuilt on runtime 10.0.14. Each one passed NuGet's audit, installed on a fresh runner, and launched.
  - Launch times were in line with S6: the Windows NativeAOT folder reached the window in about 0.1 s, warm.
  - Two first launches were slower than in S6. The AppImage took 4.9 s to the window, its third first launch over 3 s (finding 48). The DMG took 2.8 s to the first page.

### Worker memory limits on Linux and macOS (finding 12)
- **Linux:** the worker caps its own memory with `RLIMIT_DATA` before it reads any request. The app passes the limit as `--memory-limit`.
  - `RLIMIT_DATA` counts private writable memory as it is committed (Linux 4.7 and later). Address space that is only reserved does not count, so the .NET runtime's large reservations are not a problem. They would be under `RLIMIT_AS`, which is why S1 expected trouble there.
  - The hard limit is lowered too, so a compromised worker cannot raise it again.
  - An allocation over the limit fails, and the worker reports OutOfMemory and keeps serving, as on Windows.
- **macOS:** neither limit is enforced for mapped memory there. So the client reads the worker's memory footprint (`proc_pid_rusage`, the figure Activity Monitor shows) every 250 ms, and stops the worker when it goes over.
  - This cap is softer: the worker is stopped rather than refused one allocation, and it can overshoot between checks.
  - Its session restarts it like any crash, and gives up after 3 restarts in 30 s.
- **Test:** the memory-limit test now runs on every OS, with the outcome each one should have.
  - Windows and Linux must refuse a 512 MB allocation under a 256 MB cap, then serve a 32 MB one.
  - macOS must stop a worker that holds 768 MB.
  - It passes on all three OSes (CI at `2357e4e`, run 42163460286). On Linux and macOS, 70 tests passed and 4 were skipped (the 3 explicit probes, and the Windows-only print test), so it ran there.

### Hidden-layer text and screen readers (finding 32)
- **The engine gap:** PDFium has no API for layer visibility. It does expose content marks: text inside `/OC /Layer BDC … EMC` carries an `OC` mark whose parameters are the layer's dictionary, so the layer's `/Name` is readable.
- **qpdf supplies the states:** `QpdfStructure.HiddenLayerNames` reads the default configuration (`/OCProperties /D`, with its `/BaseState`, `/ON` and `/OFF`) and returns the names of the layers that are off.
- **The reading lines use it:** `PdfiumDocument.GetTextLines`, which feeds the screen-reader elements, now builds each line from its visible characters only.
  - The worker asks qpdf for the hidden layer names only when a line first meets an `OC` mark. Documents without layers never touch qpdf here.
  - If qpdf cannot read a file that PDFium could, every layer counts as visible.
- **Unchanged on purpose:** `GetPageText` and `GetTextInArea` still include hidden text, because redaction must find and remove it.
- **Limits, all of which fail towards reading the text rather than hiding it:**
  - membership dictionaries (OCMDs), which have no `/Name`
  - form XObjects and images hidden by their own `/OC` entry
  - usage rules (`/AS`)
  - a name shared by a layer that is on and one that is off, which counts as visible

**Evidence (Windows):**
- **4 new tests:**
  - Through the worker, CANARY-13 is missing from the reading lines, while `GetPageText` still has it.
  - Negative control: the same file with the layer switched on is read in full, so the filtering is what removes it.
  - `HiddenLayerNames` handles both `/BaseState` modes.
  - A name shared with a visible layer is not hidden.
- **Totals:** 78 tests pass, and the fuzz test's results are unchanged.

### Reading order for tagged pages (finding 16)
- **What a tagged page declares:** the order it should be read in. Its structure tree lists marked content (`/P <</MCID n>> BDC … EMC`) by ID in that order.
- **What PDFium exposes:** the page's structure tree (`FPDF_StructTree_GetForPage`) and each text object's marked-content ID.
- **How the reading lines use it:** `GetTextLines` walks the tree depth-first to rank the IDs, gives each line the rank of its earliest tagged character, and sorts the lines by rank.
  - Lines with no tag, such as artifacts like running headers, stay right after the tagged line before them. Nothing is dropped.
  - The sort is stable, so lines of the same marked content keep their order on the page.
- **When it applies:** only when the file says it is tagged (`/MarkInfo /Marked true`); PDFium ignores the structure tree otherwise. Untagged pages keep the order the file draws them.
- **Evidence:**
  - A test page draws a running header, then paragraph 2, then paragraph 1, and its structure tree puts paragraph 1 first. It reads header, paragraph 1, paragraph 2.
  - Negative control: the same page without the tree reads in drawing order.
  - 80 tests pass.
- **Still open:** reading order for untagged pages, which needs layout analysis (a dependency decision). Whether artifacts such as running headers should be read at all is a product decision; PDF/UA says they are not content.

### No network use while reading (PRD §9; Milestone 1 acceptance)
- **The check:** the Package workflow runs the installed .deb's smoke test under `strace` in the bare Ubuntu container. It fails if the app or its worker opens an IPv4 or IPv6 socket while opening, rendering and loading qpdf. Local sockets, for X11 and D-Bus, are allowed.
- **Negative control:** bash connecting to a closed local port, under the same trace, must be caught, or the step fails as proving nothing.
- **Only Linux:** Windows and macOS would need their own tracing (ETW, `dtrace` or the network extension APIs). They are not covered yet.
- **First run (CI at `70680f1`, Package run 42204462613): passed.**
  - It traced 19 socket and connect calls while the app opened the fixture, rendered it and loaded qpdf. None was for an IP socket.
  - The control was caught.
  - The launch under the trace reached the window in 274 ms and the first page in 424 ms.

### Text search in the engine and the worker (Milestone 1)
- **The engine:** `IPdfDocument.FindText(page, query, matchCase, wholeWord)` returns each match's text and its rectangles, from PDFium's `FPDFText_Find*`.
- **The worker:** serves it one page per request, so tile requests are served between the pages of a long search. The client's method is `FindTextAsync`.
- **Hidden layers:** like the reading lines, the worker leaves out matches in text a sighted reader cannot see (finding 32).
- **Evidence:** 4 tests.
  - The match's text and position, against the known layout of `canary-text.pdf`.
  - The case and whole-word options.
  - The worker returns exactly the engine's matches and rectangles.
  - A hidden-layer canary is not found through the worker, but is found by the engine on its own, as a negative control.
- **Not built at first:** the search user interface, and searching a whole document as one request.
- **Added 2026-11-07: whole-document search and the search bar.**
  - **`DocumentSearch`** (in `PdfSuite.Pdf.Remote`, so it is tested without the UI) searches every page for one query, a page per worker request, starting at the page in view and wrapping round.
    - Next and previous move through matches in document order, wrapping at either end. A move that needs a page not searched yet has that page searched next.
    - A match's position ("3 of 12") is given once every page before it has been searched.
    - A page the engine cannot read counts as having no matches and is reported. A page that stops the worker twice ends the search, keeping what it found.
  - **The session asks again after a crash.** `DocumentSession.FindTextAsync` waits for the session to restart a worker that stopped mid-request, then asks the new one once.
    - Asking at once would fail: the client fails its requests up to 2 s before it raises `Exited`, so the session has not yet replaced the dead worker.
  - **The search bar** (`SearchPanel`), from the copy rules (§5): Ctrl+F or **Search** opens it. Enter or F3 finds the next match, Shift+Enter or Shift+F3 the previous one, and Escape or **Close** closes it.
    - Match case and whole words. Changing either searches again; typing a new query clears the old highlights.
    - Matches on visible pages are highlighted, and the current one also has an outline, so it does not rely on colour alone.
    - The status line is a polite live region, so screen readers can announce counts without moving focus.
    - Closing it moves keyboard focus to the reading line holding the current match, so reading carries on from there.
    - The copy rules' OCR hint is not shown, because the build has no OCR (§3: only show tools in the build). Messages the copy rules did not have are proposed in §5.
  - **The packaged smoke test searches too.** After the first page, it searches all pages for the last page's first line, moves to the match on the last page, and waits until it is drawn on a sharp page. So every package in CI checks search through its NativeAOT build. The run fails if it is not found or not shown.
  - **Evidence (Windows):**
    - **11 new tests,** all passing; 95 passed in all, with the 3 explicit probes skipped.
      - Scripted pages check the search order, finding the first match before earlier pages are searched, wrapping, searching a wanted page next, cancelling, a page the engine cannot read, and the worker giving up.
      - Through the worker: a 120-page document, against the engine's counts.
      - A worker killed after 10 of 200 pages: the search completes with the engine's count, on a new worker. **With the session's retry removed, this test failed three times out of three**, ending as Failed instead of Complete.
    - **The smoke test,** on the local Release build (JIT): all 2,000 pages searched in 4.5–5.4 s, about 2.5 ms a page; the match was drawn on a sharp page within 60 ms.
    - **Driven through UI Automation** (invoke, value and toggle patterns, no keystrokes):
      - "Match 1 of 1." for "Page 1500 of 2000", with the view on page 1500 and the match outlined.
      - "No matches found…" for QUARTERLY with match case, then 35,160 matches without it, from the match on the page in view (26,348).
      - Next and previous step by one and cross pages. After **Close**, focus is on the reading line "Page 1500 of 2000".
  - **CI at `42afa16`** (CI run 42435165541; Package run 42435165556): every job passed.
    - **Tests:** all 98 ran on each OS, the 11 new ones included. 95 passed on Windows; 94 on macOS and Linux, which also skip the Windows-only print test.
    - **Search worked in every package,** three runs each: one match, on page 2,000, drawn on a sharp page in 32–109 ms. Time to search all 2,000 pages:

    | Where | Search, 2,000 pages |
    |---|---|
    | NativeAOT folder, in the build job: Windows / Linux / macOS | 1.9–2.0 s / 2.4 s / 4.6–5.5 s |
    | MSIX, Windows | 2.6 s |
    | DMG, macOS | 2.6–3.4 s |
    | AppImage, Ubuntu 26.04 | 2.6 s |
    | .deb: Ubuntu 22.04 / 24.04 / 26.04 | 2.9 s / 1.8–1.9 s / 2.4 s |
    | .deb: Debian 12 / 13 | 3.0 s / 2.5 s |
    | .deb under `strace` (network check) | 3.3 s |

    - **The network check** passed with the search in the traced run: no IP socket while opening, rendering and searching.
    - The AppImage's first launch took 3.7 s to the window, so four of its ten runs were over 3 s (finding 48).
  - **Not verified:**
    - the keyboard shortcuts, which need keystrokes sent to the desktop
    - what a real screen reader announces
    - the search bar on macOS and Linux: CI checks the search and the highlight there, not the bar

### Password prompt (Milestone 1, 2026-11-07)
- **The viewer asks for a password** when the worker reports one is needed, with the copy rules' dialog (§6): heading, body, a Password field, **Unlock PDF** and **Cancel**.
  - A wrong password keeps the dialog open with "The password could not unlock this document. Check the password and try again.", announced at once to screen readers.
  - Cancel leaves whatever document was open before.
  - Any other failure closes the dialog and gets the usual "We couldn't open this PDF…" message.
- **The password** is held only by the session, in memory, so a restarted worker can reopen the document. It is never logged, saved or sent (decisions for review, D2).
- **Evidence (Windows):**
  - 2 tests: a session refuses no password and a wrong one, and opens with the right one; and it reopens a protected document after the worker is killed.
  - Through UI Automation, on an AES-256 file: the dialog appeared; a wrong password kept it open with the message; the right one opened the document on page 1 of 3; Cancel, in a second launch, left "No document open."

### Document properties (Milestone 1, 2026-11-07)
- **The engine and the worker** report a document's information keys, PDF version, encryption, permissions and whether it is tagged (`GetDocumentInfo`, a new worker request), read by PDFium from the open document.
  - **Permissions** are those the document was opened with: all of them for an unencrypted document or one opened with its owner password. The app uses "copy text" (decisions for review, D1).
  - **Tagged** follows ISO 32000-1 §14.8.1: `/MarkInfo << /Marked true >>` in the catalog. A structure tree alone, as in the document-level canary fixture, does not count.
  - **PDF dates** (`D:20261107143000+01'00'` and its shorter forms) are parsed by `PdfDate`, in the abstractions.
- **The Document Properties dialog** (button, or Ctrl+D) shows them with the file size and page size. Its wording is proposed in the copy rules (§5a).
- **Evidence (Windows):**
  - 17 tests:
    - non-ASCII metadata, the same through the worker as from the engine
    - tagged only with `/MarkInfo`, which a first test got wrong by expecting the structure tree to count
    - a copy-restricted document's permissions, lifted by its owner password
    - 14 date cases, valid and invalid
  - Through UI Automation:
    - On a copy-restricted file: "Encrypted", with Copying text, Changing the document and Page assembly "Not allowed".
    - On the 2,000-page fixture: 2,000 pages, and "pages differ in size".

### Page navigation and zoom (Milestone 1, 2026-11-07)
- **A second toolbar row**, from the copy rules' reader toolbar (§4) and View menu (§3):
  - Previous and next page, the current page out of the total (Ctrl+G focuses it; Enter goes to the typed page), and zoom out and in.
  - **Fit Width**, **Fit Page** and **Actual Size**, also Ctrl+2, Ctrl+0 and Ctrl+1 (decisions for review, D7). A fit is kept as the window is resized, without moving the reading position.
- **A layout bug, found and fixed:** in a document with wider pages elsewhere (this fixture's landscape pages), a fitted page was shown shifted and cut off. That happened because pages are centred across the widest page; a fit now also centres the view.
- **Evidence (Windows), through UI Automation:**
  - Next and previous changed the page by one, and the page box followed; Previous was disabled on page 1.
  - Fit Width gave 120%, Fit Page 61% and Actual Size 100%; zoom in and out stepped by 25%. A screenshot showed the fitted page whole.
  - **Not verified:** typing a page number, which needs Enter pressed.

### Text selection and copy (Milestone 1, 2026-11-07)
- **The worker sends a page's visible characters** with their boxes (`GetCharacters`, a new request). It uses PDFium's loose character boxes, so every character on a line has the same height. Text in hidden layers is left out, as for search and the reading lines.
- **The selection logic** is in the abstractions (`TextSelection`), so it is tested without the UI: the caret nearest a point (nearest line first), words, highlight rectangles joined per line, and the copied text with the engine's line breaks.
- **In the viewer:**
  - Drag to select, across pages too; double-click selects a word; a plain click or Escape clears.
  - Ctrl+A selects the page in view (decisions for review, D5). Ctrl+C or the **Copy** context menu copies.
  - With nothing selected, Ctrl+C copies the focused reading line, so keyboard and screen-reader users can copy.
  - **Copying honours the document's "copy text" permission** (D1). Messages are proposed in the copy rules (§5b).
- **A bug, found and fixed:** on Windows, copied text vanished from the clipboard when the app closed, because the data stayed the app's own. The app now flushes the clipboard after copying (`IClipboard.FlushAsync`).
- **The packaged smoke test** now also selects the text of the page it moved to and checks that it holds the search phrase.
- **Evidence (Windows):**
  - **7 tests:**
    - characters and boxes against the canary fixture's known layout
    - the same through the worker as from the engine
    - hidden-layer text left out, with the engine on its own as the negative control
    - a dragged word, a backwards drag and a drag past the line's end
    - a double-clicked word joined by a hyphen
    - a two-line selection highlighted line by line
    - the nearest-caret rules on synthetic characters
  - **Through the app's own window,** with mouse messages posted to it (the real cursor and focus untouched):
    - Dragging over "Simple text page 1" and choosing **Copy** put exactly that on the clipboard; a double-click copied the word "text".
    - On a copy-restricted file the app said "This document does not allow copying text." and left the clipboard as it was.
    - After closing the app normally, the copied text was still on the clipboard. Before the fix, it was gone.
  - **The smoke test,** locally: the 2,000th page's 3,109 characters selected, holding the search phrase.
  - **Not verified:** the keyboard shortcuts (they need keystrokes), and macOS and Linux, until CI runs.

### Close Document, and the open-close-reopen gate (Milestone 1, 2026-11-07)
- **Close Document** (button, or Ctrl+W) closes the document: its search, selection and worker go with it. The viewer never writes to the file it opened, so nothing needs saving.
- **The roadmap's gate,** "test documents can be opened, closed, and reopened without corruption", now has a test. A 30-page document is opened, a tile and a page's text are read, and it is closed. Then:
  - the worker process has ended
  - reopened, the same page renders the same pixels and gives the same text
  - the document's bytes hash the same as before
- **Through UI Automation:** after Close Document the status reads "No document open.", the document's worker process has gone, and the page and zoom controls are disabled.

### Platform command key (2026-11-07)
- **Shortcuts used Ctrl on every OS,** where macOS users expect Cmd (Cmd+C, Cmd+F and so on). PRD §6 asks for platform-appropriate keyboard conventions before a platform is supported.
- **They now use the platform's command key:** Cmd on macOS, Ctrl elsewhere. That covers the window's shortcuts, the view's keys and Ctrl + wheel zoom, the context menu's gestures, and the tooltips, which read "⌘W" on macOS.
- **Not verified on macOS:** nothing here sends keys, and CI does not test shortcuts. On Windows nothing changes, as the command key is Ctrl.

### Document outline (Milestone 2, 2026-11-07)
- **The engine reads the outline** (bookmarks) with each entry's page and point on the page, and the worker serves it (`GetOutline`).
  - Only destinations in this document count, direct or through a go-to action. Links to websites or other files are listed without a target and never followed (copy rules §12).
  - **A damaged or hostile outline cannot hang the reader.** Reading stops at an entry seen before, after 32 levels, or after 10,000 entries.
- **A sidebar** (the **Outline** button, "Show or hide the document sidebar") lists the outline. Choosing an entry, by click or with the arrow keys, goes to its page and position. Its wording is proposed in the copy rules (§5c).
- **Going to a page now also places it sideways.** When the view is narrower than the document's widest page, a page that fits is centred, and a wider one starts at the view's left edge. Before, going to a portrait page next to landscape ones left it shifted and cut off.
- **Evidence (Windows):**
  - **4 tests:**
    - the canary fixture's bookmark, the same through the worker
    - a nested outline with a positioned destination and a website link
    - no outline
    - two looping outlines, an entry that is its own sibling and one that is its own child, read once each. **With the visited-entry check removed, the loop test failed:** the self-child loop was followed 32 levels deep, until the depth limit stopped it.
  - **Through UI Automation:**
    - The entries' accessible names were their titles.
    - Part B went to page 41, and the second-level entry to page 25's lower half.
    - The website entry left the page as it was, and a document without an outline said so.
    - Two bugs were found this way and fixed: the entries first had no accessible names, and their titles were drawn in no colour.
- **Finding 55** below: Avalonia's tree items do not offer UI Automation's expand and collapse pattern. The top level is expanded by default.

### Recent documents (Milestone 2, 2026-11-07)
- **Open Recent** lists the last 10 documents opened from a file, newest first; **Clear recent history** forgets them.
  - Only full paths are kept, in `recent-files.json` in the user's application data folder. It is written to a temporary file and moved into place, so a crash cannot leave half a list (decisions for review, D8).
  - A document that has gone is opened as usual, gets the usual "We couldn't open this PDF…", and leaves the list.
  - Smoke tests and benchmarks add nothing. `PDF_SUITE_SETTINGS_DIR` points the list elsewhere, for tests.
- **Two Avalonia behaviours, worked around:**
  - A menu flyout with no items yet does not open, so it cannot be filled as it opens.
  - A flyout that has been shown keeps its first items when they are replaced, so a new one is made after each change.
  - Both were found through UI Automation.
- **The AOT analyzers caught a reflection path** in writing the JSON (`JsonArray.Add<T>`); the list is written with System.Text.Json's DOM, as the benchmark's results are.
- **Evidence (Windows), through UI Automation, with the list in a scratch folder:**
  - After three documents the file held three full paths, newest first.
  - Started with no document, Open Recent listed them; choosing one opened it and moved it to the top.
  - Choosing one that had been deleted gave the usual message and removed it.
  - Clear recent history left "No recent documents" and deleted the file. A smoke test added nothing.

### CI at `adc9836` (2026-11-07): the overnight features on all three OSes
- **CI run 42442164701 and Package run 42442164704:** every job passed.
- **Tests:** all 129 ran on each OS, the 31 added overnight included. 126 passed on Windows; 125 on macOS and Linux, which also skip the Windows-only print test.
- **Every package** searched all 2,000 pages, drew the match, and selected the shown page's text (3,109 characters), through its NativeAOT build. Searching took 1.8–3.3 s in the installed packages.
- **The network check** passed with search and selection in the traced run. The glibc floor stayed at 2.34.
- **Not covered by CI:** the dialogs, toolbar and sidebar on macOS and Linux, keyboard shortcuts, and real screen readers.

### Page editing and Save a Copy (Milestones 2 and 3, 2026-11-12)
- **One page operation does it all.** `QpdfPages.Rebuild`, in the worker, builds a document from a list of pages: a source document's page turned by quarter turns, or a blank page. Rotating, deleting, reordering, duplicating, extracting, inserting and merging are each such a list.
  - The first source's document information, metadata, outline, forms, structure tree and encryption are kept.
  - Pages from other documents are copied in with everything they use.
  - A duplicated page gets its own annotations; form-field widgets are left off the copy.
  - A bookmark to a removed page goes nowhere, and the outline lists it so.
- **Permissions are honoured:** a document whose permissions forbid assembly is refused, unless it was opened with its owner password.
  - qpdf's C API cannot tell the owner password from the user's, so the worker asks PDFium for the effective permission and tells qpdf (`OwnerAccess`).
  - The refusal is a `NotAllowed` error carrying the source's index.
- **In the app:**
  - Rotate Left, Rotate Right and Delete Page act on the page in view, and Undo and Redo keep 20 earlier versions.
  - Each change is built in the worker and shown at once. The file on disk is untouched until the reader saves.
  - **Save a Copy** suggests "<name> (edited).pdf". `SafeFile` writes a temporary file in the target's folder, flushes it to disk, reads it back and compares, then moves it over the target in one step. On any failure the target is unchanged, the temporary file is removed, and the copy rules' "Save failed" message is shown.
  - Closing, opening another document or quitting with unsaved changes asks "Save your changes?" (Save, Discard Changes, Cancel).
- **Found while checking it:** opening a large document on a heavily loaded machine (96% CPU) failed. Opening used the 15-second hang limit, and its clock starts before the new worker is ready, so a healthy worker was stopped and a valid file reported as unreadable. Opening now gets the size-scaled limit other whole-file operations have (30 s plus 1 s per MB).
- **Evidence (Windows):**
  - **14 tests:**
    - 11 for page operations: rotation adding up, delete, reorder, extract, duplicate with annotations, insertion from another document and a blank page, metadata kept, encryption kept, permissions with the owner password, a bookmark to a deleted page, and rejected requests. Every result was checked with PDFium.
    - 3 for `SafeFile`: exact bytes, a longer file replaced completely, and a failed save leaving the target and folder as they were.
  - **Through UI Automation:**
    - Rotate Right turned page 1, which Document Properties then gave as 11 × 8.5 in. Delete Page, Undo and Redo moved between 3 and 2 pages, with "(edited, not saved)" in the status.
    - Close Document asked "Save your changes?", and Cancel kept the document. Quitting with no edits exited at once; with edits it asked, and Discard Changes exited.
    - Save a Copy opened the Windows save dialog suggesting "simple-text (edited)".
  - **Not driven:** saving through that dialog to the end. Windows 11's save dialog shows its file name and Save button in a form this script could not operate. The write itself is `SafeFile`, which the tests cover.
  - **Start-up timings were not settled locally:** the machine was saturated by other work. Today's build seemed slower to reach the window when given a file, and faster without one; nothing that runs before the window differs with a file. CI's clean runners are the measure.
- **CI at `0f4986a`** (CI run 43209464982, Package run 43209465280): every job passed.
  - **Tests:** all 143 ran on each OS. 140 passed on Windows; 139 on macOS and Linux, which also skip the Windows-only print test. So the page operations, `SafeFile`, outline and the rest pass on all three.
  - **No start-up regression:** the window came in 73–81 ms (Windows NativeAOT folder), 68–121 ms (the .deb on five releases) and 149–283 ms (MSIX), the same as before. The slow local runs were the machine's load.
  - **Every package** searched 2,000 pages in 1.8–3.3 s, drew the match and selected the page's text. The network check passed, and the glibc floor stayed at 2.34.
  - The AppImage's first launch took 3.4 s to the window, over 3 s again (finding 48).

### Thumbnails and page tools (Milestones 2 and 3, 2026-12-01)
- **One sidebar, two tabs.** The **Sidebar** button (the copy rules' "Show or hide the document sidebar") opens Pages and Outline tabs (decisions for review, Q13).
- **The Pages tab** shows each page as a thumbnail with its number. Each item is named "Page N" for screen readers.
  - The list is virtualised: with 2,000 pages, three items existed at a time.
  - Thumbnails are rendered by the worker at small size, two at a time and only while still in view, so they do not hold up the main view's tiles. The last 400 are kept.
  - Choosing a page goes to it; Ctrl and Shift select several.
- **Page operations act on the selected pages, or else on the page in view** (Q14).
  - Rotate Left, Rotate Right and Delete Page; **Move Up** and **Move Down** to reorder.
  - **Insert…** adds another PDF's pages after the selection, asking for its password and honouring its permissions (Q15).
  - **Extract…** saves the selected pages as a new PDF and leaves the document as it was.
  - All of them go through the same Undo and Save a Copy, and the moved, inserted or remaining pages are selected afterwards.
- **A placement bug, found and fixed:** in a document with wider pages elsewhere, a freshly opened document showed its first page shifted and cut off, because the view started scrolled to the far left. Opening now places the first page as going to a page does.
- **Evidence (Windows), through UI Automation:**
  - The sidebar listed "Page 1" to "Page 3", with Pages and Outline tabs. A screenshot showed the thumbnails drawn.
  - Choosing page 3 went to it. **Move Up** then showed page 3's heading in the second place.
  - With two pages selected, Rotate Right said "Turned 2 pages to the right."; Delete Page left one page, and Undo brought back three.
  - The Outline tab said the document has no outline. With 2,000 pages, three list items existed at a time.
- **Not driven:** Insert… and Extract…, which open the Windows 11 file dialogs this script cannot operate. Their operations are covered by the page operation tests (insertion from another document, extraction).
- **Seen while checking, not explained:** on this machine, the app twice closed cleanly (exit code 0, no crash record) a few seconds after the sidebar opened on the 2,000-page document. It did not happen on demand afterwards: not after 10 or 20 seconds with the sidebar open, nor when the whole tree was read. The person using the machine closing the test windows would explain it; this was not confirmed. To watch.

- **CI at `2b8076d`** (CI run 46651727378, Package run 46651726592): not a clean run, for reasons outside the code.
  - **Passed:** the tests on Windows and Ubuntu; the Windows and macOS packages built; the MSIX installed and launched.
  - **Never ran:** the macOS tests and the DMG launch. Both jobs waited 15 minutes for a macOS runner, ran no step, and were cancelled.
  - **Failed before the code:** the Linux package job. `apt-get` failed (exit code 100) while installing the compiler into the Ubuntu 22.04 build container, so nothing of ours was built, and the AppImage and .deb jobs were skipped.
  - So the thumbnails are untested on macOS, and their Linux packages unbuilt. The next push runs everything again.

### Comments, and text where the page shows it (Milestone 2, 2026-12-01)
- **Highlight, Underline and Strikethrough** mark the selected text. With nothing selected, they mark the line being read with the keyboard, remembered when focus moves to the button, so they work without a mouse (decisions for review, Q17).
- **Add Note…** asks for the note's text and puts the note beside the selected text, or near the top-left of the part of the page in view.
- **The Comments tab,** the sidebar's third, lists every comment in page order: its kind, page, the text it marks, its comment, and the author and date the document gives.
  - Each entry is named for screen readers, for example "Highlight on page 1: “Simple text page 1”".
  - Choosing one goes to it and outlines it on the page.
  - **Edit Comment…** adds, changes or removes a comment's text. **Delete** (or the Delete key) deletes it, with its pop-up.
  - Links, form fields and pop-ups are not listed, and cannot be changed from here (Q18).
- **Every change is a new version,** as for pages: Undo and Redo, "(edited, not saved)", and Save a Copy. The view stays where it was, rather than jumping to the page's top.
- **How they are written** (`QpdfAnnotations`, in the worker; Q16):
  - qpdf writes each comment with an appearance stream of its own, and PDFium draws it from that, as another viewer would.
    - Highlights multiply with the page, so the text under them stays as dark as before.
    - Underlines and strikethroughs are lines along each line of text. Squiggly underlines are written too, with no button yet.
    - A note is a 20-point icon, turned back against the page's rotation so it is upright as the reader sees it.
  - /QuadPoints follow the reader's view of each line (upper left, upper right, lower left, lower right), whatever the page's rotation.
  - No author name; dates in UTC; a random /NM; the Print flag.
  - The document's permission to comment is honoured, as for pages: refused without it, unless opened with the owner password, which PDFium checks. Encryption is kept.
  - The list is read with qpdf, which does not parse page content, so a long document is cheap to list. PDFium then places each comment and finds the text it marks.
- **A bug found and fixed: text positions ignored the page's rotation and crop box** (finding 57).
- **An Avalonia problem found and worked around: replacing a list's items kept an old entry alive** (finding 56).
- **Evidence (Windows):**
  - **24 new tests:**
    - 14 for comments. Each kind is drawn in its colour; a highlight leaves the text dark and readable, and the page's text extraction unchanged. A note is where it was put and upright on pages turned 0 to 3 quarter turns. Comments survive three save-and-reopen cycles with additions, a changed comment and a deletion. Deleting removes the pop-up, and a link cannot be deleted. Encryption is kept and permissions honoured, directly and through the worker. Impossible changes are refused. The marked text comes back through the worker.
    - 10 for text positions: the geometry's conversions in each rotation, and characters, search matches and reading lines on rotated and cropped pages.
    - **The tests were checked by breaking the code:** with the note's counter-rotation removed, the rotated-note test failed; with the highlight's blend mode set to Normal, the highlight test failed.
  - **Through UI Automation,** on the simple text fixture:
    - With nothing selected and no line read, Highlight said "Select the text to highlight first, or move to a line with the arrow keys."
    - With the heading line focused, Highlight said "Highlighted text on page 1. Ctrl+Z undoes it." The Comments tab then listed "Highlight on page 1: “Simple text page 1”".
    - Add Note… opened its dialog; the note was listed with its comment. Edit Comment… changed it to "Figures checked.". Delete removed the highlight, and Undo brought it back.
    - A screenshot showed the highlight under readable text and the note's icon at the top-left of the page.
  - **Not done:** checking the saved comments in an independent viewer (the roadmap's gate), and with a screen reader. Saving goes through the Windows save dialog this script cannot operate; the tests cover the bytes saved.

### Editing document details (Milestone 3, 2026-12-01)
- **Edit Details…** in Document Properties edits the title, author, subject and keywords. The change is a new version, with Undo and Save a Copy, as for pages and comments.
  - When the document's permissions forbid changes, the button is unavailable and the dialog says why. The worker checks again.
- **Both places a document states them are changed together** (`QpdfMetadata`, in the worker; decisions for review, Q19):
  - the document information dictionary, which PDFium and most viewers read;
  - the XMP metadata, if the document has some, which other viewers and PDF/A read.
  - Properties written as XMP attributes or elements, on any description, are replaced. Everything else in the packet is kept, including its other properties and the xpacket wrapper. Keywords also go into dc:subject, one per item.
  - The modification date is set in both, in UTC. The creation date, application and producer are left as they were.
- **If the XMP cannot be read, nothing is changed:** too large, not well-formed, with a DTD (refused, not processed), or with no RDF. Changing the information alone would leave the two disagreeing.
- **Evidence (Windows):**
  - **10 new tests:** both places changed and read back by qpdf, PDFium and as XML; emptied details removed from both, surviving reopening; attribute-form properties replaced with the rest of the packet kept; a document without XMP gets none; unreadable XMP refused (broken XML, a DTD with nested entities, no RDF); encryption kept and the permission to modify honoured; long values trimmed; and the whole path through the worker, including its refusals.
  - **Through UI Automation:** Document Properties showed Title and Author "Not set". Edit Details… opened the editor; Update Details said "Updated the document's details. Ctrl+Z undoes it.". Document Properties then showed the new title, author and keywords, and a new modified date. Undo brought back "Not set". On a document whose permissions forbid changes, Edit Details… was unavailable and the dialog said so.
  - **Not done:** checking the edited details in an independent viewer, as the roadmap's gate asks.

### Duplicate, blank pages and Merge PDFs (Milestone 3, 2026-12-01)
- **Duplicate** adds copies of the selected pages after the last of them; **Insert Blank Page** adds a blank page there, the size of that page as shown (decisions for review, Q20). Both go through Undo and Save a Copy.
- **Merge PDFs…** (copy rules §8) combines files into a new one, in a worker of its own, so the open document is not touched (Q21).
  - The open document, as shown with any unsaved changes, starts the list. Add Files… asks for each protected file's password, as Insert… does; Remove, Move Up and Move Down arrange the list.
  - The status says how many files and pages, and how the result will be protected: like the first file. A file that forbids assembly is refused by name.
  - Merge and Save builds the file, then asks where to save it, through `SafeFile`. Cancel stops a merge in progress.
  - The first file's outline, metadata and forms carry over; the other files' outlines and form fields are not merged yet.
- **Found and handled:** the Comments tab's way of building a new list for each change is used here too, against finding 56.
- **Evidence (Windows):**
  - **1 new test:** through the worker, three files (one password-protected) merged in order into seven pages, and a refusal naming the third file when it forbids assembly. Duplication and blank pages were already covered by the page operation tests.
  - **Through UI Automation:** with pages 1 and 2 selected, Duplicate said "Added a copy of 2 pages. Ctrl+Z undoes it." and selected the copies, pages 3 and 4. Insert Blank Page after page 2 made six pages, and Undo five. Merge PDFs… listed the open document as "simple-text.pdf, 5 pages, file 1 of 1", with Merge and Save unavailable and the status "Add at least one more PDF file to merge."; Remove emptied the list; Cancel closed it and left the document as it was.
  - **Not driven:** Add Files… and the save, which open Windows 11 file dialogs this script cannot operate. The merge itself is the tested worker operation.
- **CI at `ad4f8af`** (comments; CI run 46660503368, Package run 46660503214):
  - **Tests:** passed on Windows and Ubuntu. The macOS test job never ran: GitHub's annotation says "The job was not acquired by Runner of type hosted even after multiple attempts", with the notice "Due to capacity constraints, jobs targeting macOS arm64 runners may experience longer queue times". The same happened to `2b8076d`'s two macOS jobs, so the tests have not run on macOS since `0d381cf`.
  - **Packages: every job passed.** Each package was built, and installed and launched on its OS: the MSIX, the DMG, the AppImage, and the .deb on Ubuntu 22.04, 24.04 and 26.04 and Debian 12 and 13. So the thumbnails and comments code starts and works in the shipped form on all three, though its tests did not run on macOS.
  - **Timings (NativeAOT, warm):** the window in 92–98 ms on Windows and Linux and 222–244 ms on macOS; the first page sharp in 178–639 ms; searching 2,000 pages in 2.4–3.8 s, then the match shown and the page's text selected. The glibc floor stayed at 2.34.

### Windows first: the menu bar, About, and the Windows package (2026-12-01)
- **The maintainer's decision (Q25):** Windows first. Every push now tests on Windows and Ubuntu and builds, installs and launches the Windows package. The macOS tests and the macOS and Linux packages run weekly and on request. `docs/windows-release-plan.md` lists what a Windows alpha needs, and who does each part.
- **CI at `4a4d154`** (CI run 46701490676, Package run 46701491007), before that change:
  - **Tests:** passed on Windows and Ubuntu; macOS got no runner again.
  - **The independent viewer:** on Ubuntu, 178 tests passed and 4 were skipped (the 3 explicit probes and the Windows-only print test). So both Poppler tests ran, with `pdftoppm` 26.01.0, and passed. Poppler drew the saved highlight, strikethrough and note in their colours, and read the edited details from the information and the XMP. That meets the roadmap's independent-viewer criteria for comments (Milestone 2) and metadata (Milestone 3).
  - **Packages:** the Windows and Linux packages built, and every Linux package installed and launched, the three Ubuntu releases included, now that apt retries. The macOS package got no runner.
- **The menu bar:** File, Edit, View, Document, Annotate and Help, with access keys. Each item runs its toolbar button's code. Items that need a document are unavailable without one, worked out as each menu opens. Shortcuts are shown beside items, and Ctrl+O now opens a PDF.
- **About** (Help, About): the version and build, the licence, the engines' versions (qpdf's comes from the worker), and buttons for the licence files, which now ship beside the app, and for the project's pages.
- **Found and fixed:** in the Open Recent menu, a file name was a string header, in which an underscore marks an access key, so "my_file.pdf" showed as "myfile.pdf". Names are now plain text.
- **The Windows package** (release plan items 6 to 8):
  - It registers as a PDF handler, so "Open with" lists the app.
  - The executables carry a name, version and copyright.
  - A portable ZIP is built, and launched from on a fresh runner.
  - CI also opens a PDF through the registration, as "Open with" does, using `tools/package/activate-for-file.ps1`; that is reported, not yet required. Locally, the script compiled, and the activation manager refused a made-up app, as it should.
- **Evidence (Windows), through UI Automation:** the menu bar listed File, Edit, View, Document, Annotate and Help, each with its items; Undo and Redo were unavailable until Document, Rotate Right turned page 1, after which Undo was available. Help, About showed "Version 0.1.0, local build", "PDFium (chromium/8111) · qpdf 12.4.2 · .NET 10.0.14 · Avalonia 12.1.4" and its six buttons. The local build's executables showed their file details. All 182 tests passed or were skipped as expected.
- **Not yet checked:** access keys with the keyboard (the script sends no keystrokes).
- **CI at `ca0a3c8`** (CI run 46713673654, Package run 46713673822): **both runs passed**, the first fully green pair since `0f4986a`. On a push, the macOS and Linux packages were skipped, as Q25 intends.
  - **Tests:** passed on Windows and Ubuntu.
  - **File details:** the NativeAOT executables carry them: "Alpha PDF Suite (working name) 0.1.0", and the worker's "Alpha PDF Suite document engine", with the copyright.
  - **The portable ZIP:** 25.2 MB. Unpacked on a fresh runner, the app opened, rendered, searched 2,000 pages in 3.7 s and selected text: the window in 104–123 ms.
  - **The PDF handler:** the installed package registers .pdf. Opening a PDF through it failed: Windows said "This app does not support the contract specified or is not installed". The activation manager used serves UWP contracts, not full-trust desktop apps. The check now opens the file through the package's registered file class, as "Open with" does.
  - **The MSIX:** installed and launched, the window in 164–264 ms, 59.9 MB on disk.
- **Added after it:**
  - **A network check on Windows** (`tools/package/network-check.ps1`, release plan item 9), run on the CI runner after the MSIX is installed. Windows Filtering Platform auditing records every connection made or tried, loopback included, while the installed app reads 2,000 pages. The app and its worker must have none, and a control connection from the script must be recorded, or the check fails. It changes the audit policy, so it runs only on CI's throwaway runner.
  - **A privacy statement draft** (`docs/PRIVACY.md`, release plan item 10). Each claim is tied to the code or check behind it.

### fiypdf, phase 1: the name, the mark and the installer (2026-12-01)
- **Approved plan** (`docs/fiypdf-plan.md`; the maintainer approved A1 to A8): the app is named fiypdf (decisions for review, Q46), has an original mark (Q48), and gets a per-user installer built by Inno Setup in the Package workflow, checked by installing, launching, reinstalling and uninstalling it on a fresh runner, and published as a pre-release from preview tags (Q47).
- **Evidence (Windows, local):** the Release build makes `fiypdf.exe` and `fiypdf-engine.exe`; all 297 tests pass (6 skipped, as before), with five new ones for the settings move (both files moved and the empty old folder removed; other files left; nothing done when the new folder exists or the old one does not; on a failed copy, the new folder removed, the old files kept, and the next start succeeding). Through UI Automation: with nothing open the window is named "fiypdf"; with simple-text.pdf, "simple-text.pdf – fiypdf", with the mark in the title bar; the engine runs as `fiypdf-engine.exe`; the process's file details say "fiypdf", product "fiypdf 0.1.0"; About shows "fiypdf" and "Version 0.1.0 (preview), local build". `tools/brand/make-icons.ps1` drew the PNG files, the ICO and the installer's pictures.
- **Not checked locally:** Inno Setup is not installed on this computer, so the installer is first built and tested by CI.
- **CI at `0605233`** (CI run 46787933463, Package run 46787933739): both passed, the new installer job too. The installer, 19.9 MB, installed for the current user in 67.5 MB (20 files); Settings, Apps showed "fiypdf (preview)", version 0.1.0, publisher "fiypdf"; fiypdf started (window in 110 ms, first page sharp in 621 ms on a warm run), "Open with" through the fiypdf.pdf class started it with the PDF, a second install over it kept the settings, and the uninstall removed the program, shortcut and every registry entry and kept the settings. The file details read "fiypdf; fiypdf 0.1.0; Copyright 2026 The fiypdf authors". The MSIX, portable ZIP and network check passed under the new names.
- **Pre-release:** the tag `v0.1.0-preview.1` on `0605233` ran the Package workflow again (run 46788850528), whose pre-release job published "fiypdf 0.1.0 preview 1" with `fiypdf-setup-0.1.0-x64.exe`, `fiypdf-win-x64-portable.zip` and `SHA256SUMS.txt` after both Windows install jobs passed (https://github.com/MI-OM/alpha-pdf-suite/releases/tag/v0.1.0-preview.1).

### fiypdf, phase 2: theme, contrast themes, Mica, font and icons (2026-12-01)
- **Built** (decisions for review, Q49): a palette per theme, brushes that follow the theme, Preferences, Appearance, Theme; Fluent's accent and its shades set to the brand teal; Windows contrast themes read from the system colours; Mica behind the chrome; Segoe UI Variable; the canvas, page shadow, selection and reading highlight redrawn; the 72 Fluent UI System Icons added, with their licence in THIRD-PARTY-NOTICES.txt.
- **Evidence (Windows):** ten new tests check every colour pair of both palettes against WCAG 2.2 AA, the contrast-theme palette, and the ratio formula against known values. Through UI Automation and screenshots: light and dark start screens and documents with the sidebar open, Mica showing behind the menus and sidebar in both; with "theme": "Dark" saved, the canvas is #161718 and pages white; choosing Dark in Edit, Preferences changed the canvas of the open window from #E9EAEC to #161718 at once, said "Preferences saved." and saved "theme": "Dark". A selected thumbnail's number first looked purple in a screenshot; magnified, it is black text with sub-pixel colour fringes, not a colour fiypdf sets.
- **Not checked:** contrast themes, which would mean changing a Windows setting on this computer; phase 5 checks them on a CI runner. The icons are not used yet.
- **CI at `888609d`** (CI run 46790300438, Package run 46790300425): both passed, the installer job included.

### fiypdf, phase 3: the window layout (2026-12-01)
- **Built** (decisions for review, Q50): menus File, Edit, View, Annotate, Pages, Protect, Help; tabs with +; the command bar with the Home, Comment, Organize and Protect tool sets, icon commands, a More menu, page navigation and a zoom menu; the panel rail with a named header; the find box floating over the page; the notice as a rounded bar.
- **Evidence (Windows), through UI Automation and screenshots,** in light and dark, on simple-text.pdf: the menu bar lists File, Edit, View, Annotate, Pages, Protect, Help; the tool sets are Home, Comment, Organize, Protect; Home shows Open PDF…, Save a Copy…, Print…, Undo, Redo and Copy, as icons where their labels do not fit; Comment shows Highlight, Underline, Strikethrough, Squiggly Underline, Add Note…, Draw, "Comment colour, Standard" and More commands; the Pages rail button opened the Pages panel, headed "Pages"; Find opened the find box with the query field named "Find in document". Resized to 760 pixels through UI Automation, the zoom buttons and Page Layout stepped aside and Organize's commands moved into More commands. Two faults were found and fixed on the way: the first tool set was empty (the tab strip selects its first item before the handler existed), and "of 3" was missing beside the page box at full width (finding 60's layout fault again; the rows are now asked to lay out again). All 307 tests pass.
- **Not checked:** the More menu's items were not invoked (a menu flyout's items appear in a separate popup); keyboard order across the new regions is phase 5.

### fiypdf, phase 4: start screen, drag and drop, panel tools, dialogs (2026-12-01)
- **Built** (decisions for review, Q51): the start screen of the mock-up, opening dropped PDFs, icon tools in the Pages and Comments panels, accent main actions in dialogs, and Remove Hidden Information's Remove no longer the default button. Two more Fluent icons (Arrow Up and Arrow Down, same commit) for Move Up and Move Down.
- **Evidence (Windows), through UI Automation and screenshots:** with three documents in the recent list, the start screen showed the mark, "Open a PDF to get started", "Open PDF…" with "Ctrl+O", "or drop a PDF anywhere in this window", the Recent card with each name and folder, and the privacy line; "Remove large-2000-pages.pdf from the list" took it off the saved list and said "Removed large-2000-pages.pdf from the list."; choosing simple-text.pdf there opened it; the Pages panel showed its nine tools as icons. All 307 tests pass.
- **Not checked:** dropping a file, which needs a mouse drag; the code takes only local paths and opens each with the same code as Open PDF….
- **CI at `49c1a63`** (phase 3; CI run 46792002263, Package run 46792002258): both passed.

### fiypdf, phase 5 (first part): F6 regions and the contrast-theme check (2026-12-01)
- **Built** (decisions for review, Q52): F6 and Shift+F6 between the tabs, command bar, rail, panel, page and find box; Keyboard Shortcuts lists them, and now says "Find" and "find box". `tools/package/contrast-check.ps1` and the informational Package job "Contrast theme (Windows, informational)".
- **Not checked locally:** F6 needs a key press, which these checks never send; the contrast theme changes a Windows setting, so it runs only on CI's runner. Its first results are recorded with the CI run.
- **CI at `33f88c7`** (phase 4; CI run 46792658558, Package run 46792658421): both passed.

- **CI at `7014652`** (CI run 46793017640, Package run 46793017650): both passed. The new informational job, Contrast theme, failed usefully: Windows turned on a contrast theme whose window colour is #202020, but none of fiypdf's window was that colour, so fiypdf had not seen the theme: Avalonia's contrast preference did not report one turned on with SPI_SETHIGHCONTRAST. fiypdf now also asks Windows itself (SPI_GETHIGHCONTRAST).
- **The check was at fault (2026-12-02, finding 64).** It went on failing with 0 %. Logging the window's most common colours showed #0000FF 46 % and #000020 31 %: the script built each pixel's colour by shifting PowerShell [byte] values, which PowerShell shifts as bytes, losing red and green. The theme's #202020 read as #000020 and the white page as #0000FF. So fiypdf had been following the contrast theme, with about 31 % of the window in its window colour, above the 20 % asked. The bytes are now widened first (checked here: the old formula gives #000020 for #202020, the new #202020).

### Prepare Form (2026-12-02)
- **Built** (decisions for review, Q82): `QpdfFormFields` (fields added with their appearances, radio groups made and joined, fields removed with their widgets), the worker's EditFormFields request, the click size of each kind in the view, `FormFieldDialog`, `RemoveFieldDialog` and the Add Form Field button and Prepare Form menu.
- **Evidence (Windows):** 3 new tests through the worker. A text field, a check box, two radio buttons in one group, a dropdown of three countries and a signature field on page 2 are added and read back by PDFium's form engine with the right kinds, names, choices and pages; the text field's border is drawn before it is filled; fiypdf's own Fill Form then fills the text field and ticks the check box. A second field named Email is refused; removing the radio group leaves only Email, and the buttons are no longer drawn. A name with a full stop is refused. Through UI Automation: Edit, Prepare Form lists the five kinds and Remove Field…; on the form fixture, Remove Field listed its seven fields and removed "name".
- **Not checked:** placing fields with the mouse (no input is sent); Acrobat's view of the fields.

### Replies, status, hiding and summarizing comments (2026-12-02)
- **Built** (decisions for review, Q81): `AddReply` and `SetReviewState` (with the comment made indirect for /IRT), /IRT and /State read into the comment list and carried by the worker, replies removed with their comment, threads in the Comments panel, tiles drawn without comments on request, and `CommentSummary`.
- **Evidence (Windows):** 3 new tests through the worker. A reply and an Accepted status are listed as replies to their rectangle, by Grace, and the page draws exactly as before them; deleting the rectangle leaves no comments. A rectangle's edge is drawn, and white with Hide Comments. A summary of 61 comments over three pages runs to more than one page, with the title, count, "Page 3", "Rectangle", "Accepted", "Reply from Grace: Agreed", the last note and the page numbers. Through UI Automation on stamps.pdf: Reply… and Set Status were enabled for the first comment, Summarize Comments opened "stamps comments.pdf", and Hide Comments said so.
- **Not checked:** Acrobat's view of the threads.

### Lines, arrows and callouts (2026-12-02)
- **Built** (decisions for review, Q80): `AddLine` and callouts in `AddTextBox` (with their appearances and on the wire), keeping callouts through text edits and resizing (`MakeCallout`, `UnwrapCallout`), and the Line, Arrow and Callout tools with their previews.
- **Evidence (Windows):** 3 new tests through the worker. An arrow is a /Line with /OpenArrow, drawn along its middle and at its head and nowhere else; it moves 50 points down with nothing left behind, and turns red when recoloured. A line half a point long is refused. A callout points at its spot (/CL), draws its leader and its box; after its text is edited and its box resized it still points at the same spot, and after a move it points 20 right and 30 up with nothing left at the old spot.
- **Not checked:** drawing them with the mouse (no input is sent).

### Export to Word (2026-12-02)
- **Built** (decisions for review, Q79): `PdfiumDocument.GetPageContent` (lines in runs of size, bold and italic, from PDFium's font size, weight and flags; top-level pictures' own pixels), `WordExport` in the worker (the .docx package, paragraphs, runs, inline PNG pictures, page breaks), the worker's ExportWord request, LibreOffice's PDF import when installed, and File, Export to Word….
- **Evidence (Windows):** 3 new tests, one explicit as it starts Word. The simple-text fixture's three pages give a document with its text, two page breaks, sizes 16 and 11 points, its title, and far fewer paragraphs than lines (wrapped lines flow). A picture page gives one PNG, embedded and related. Word opened the exported document and turned it back into a PDF holding all three pages' text, and left no process behind. Through UI Automation, Export to Word saved simple-text.docx and said what is kept.
- **Found on the way:** Microsoft Word asks before converting a PDF, and an unseen Word waits on that question; one such Word process was left on the test computer. Word is not used for this, and a conversion that times out now stops the windowless Office programs it started.
- **Not checked:** LibreOffice's export (not installed here); complex layouts (columns, tables).

### The Edit tool set (2026-12-02)
- **Built** (decisions for review, Q78): `ToolSet.Edit`, click-to-edit in the view (`ClickToEdit`, `LineClicked`), `AddPicture` (a stamp with the picture; on the wire), Add Image… and the messages for pages whose words are pictures.
- **Evidence (Windows):** 1 new test through the worker: a placed 120 by 60 picture draws where it was put (400, 600 to 520, 660), carries the comment "Picture", and after Flatten still draws with no comment left. Through UI Automation: choosing the Edit tool set turned Edit Text on with "Click a line of text to edit it. …", and Add Text, Add Image… and Recognize Text… were there.
- **Not checked:** clicking a line and placing a picture with the mouse (no input is sent).

### Sign with a picture (2026-12-02)
- **Built** (decisions for review, Q77): `PlacedPicture` (RGB and opacity), pictures in `AddSignature` (image and soft mask in the appearance; on the wire to the worker), `PictureLoader` (decoding, turning, paper made see-through, margins cut) and the Sign window's Image tab.
- **Evidence (Windows):** 1 new test through the worker: a 200 by 80 picture, its left half dark blue ink and its right half see-through, placed 180 points wide is 72 points high; the ink half draws dark blue and the page shows white through the other half. Through UI Automation with a 600 by 240 "photo" of a blue line on grey paper: the Image tab opened with it, "Your signature, with the paper around it made see-through.", Place on Page enabled; a picture shows the line on white, cut to its extent.
- **Not checked:** placing it by clicking (no input is sent); real phone photos.

### Compress PDF saves a copy (2026-12-02)
- **Built** (decisions for review, Q76): Compress PDF saves its result through the save window and opens it; the document shown is not changed.
- **Evidence:** through UI Automation (with the test save folder), the 10.9 MB photo document gave "Saved a compressed copy as photo (compressed).pdf: 10.9 MB down to 59.2 KB, 99% smaller. …", the file was 60,571 bytes, and it opened in its own tab.

### Redaction marks in the document (2026-12-02)
- **Built** (decisions for review, Q75): `AddRedactionMark` (a /Redact annotation with its appearance, on the wire to the worker), resizing of redaction marks, Flatten leaving them alone, and the window's redaction flow reading and writing marks as annotations; the window's own list of marks is gone.
- **Evidence (Windows):** 3 new tests through the worker: a mark is a Redact annotation where it was put, tints the page on screen and is not drawn for printing; it moves, resizes and is removed like a comment; applying it leaves the area black and no annotation behind. Through UI Automation: Mark Search Results for Redaction marked 48 areas on 3 pages ("Marked 48 areas … Ctrl+Z undoes the marking."), the Comments panel listed "Redaction mark on page 1", and Undo removed them all and cleared the edited state.
- **Not checked:** dragging a mark with the mouse (the checks send no input); Acrobat applying fiypdf's marks.

### A longer edit past the right edge (2026-12-02)
- **Built** (decisions for review, Q74): `TextReplacer` counts the changed pages' lines that reach further right than any line did before (`TextReplaceResult.PastMargin`, carried by the worker); Edit Text and Replace say so.
- **Evidence:** 1 new test: on a page whose longest line ends "ends here", "ends" made "finishes, at last," is counted once; "stop" is not, nor is a longer word on a shorter line. The 13 earlier Find and Replace tests still pass.
- **Not done:** re-wrapping (deferred, Q74).

### Office files (2026-12-02)
- **Built** (decisions for review, Q73): `OfficeConversion` (finds Word, Excel and PowerPoint by their registered automation names, or LibreOffice by its usual places; runs the conversion in a process of its own) and the app's Create PDF from Office File…, with Office files also opened by Open, drop and the command line.
- **Evidence (Windows 11, Microsoft 365 installed):** 4 tests, three of them explicit as they start Office: a hand-made .docx, an .rtf and an .xlsx each became a PDF holding their text, and no Office process was left running. Through UI Automation, starting fiypdf with letter.docx opened "letter.pdf" in a new tab with "Made a PDF of letter.docx with Microsoft Word. Save a copy to keep it.", and Word exited afterwards.
- **Found on the way:** Word's Quit takes its arguments by reference, which PowerShell will not pass as plain values, so `Quit(0)` failed and left Word running; Quit is now called without arguments, and every cleanup step is guarded so one failure cannot keep the program running. Excel refuses ordinary files when given a dummy write-reservation password, so only the open password is passed. Four hidden Word processes from the first, broken runs were left on the test computer.
- **Not checked:** PowerPoint (no sample presentation was made); LibreOffice (not installed here); a password-protected Office file; macOS and Linux.

### Compare with Older Version (2026-12-02)
- **Built** (decisions for review, Q72): `DocumentComparison` (words with boxes from a page's characters; lines then words, Myers' shortest edit script with common ends trimmed and at most 3,000 edits), the view's difference marks, `CompareWindow` and File, Compare with Older Version….
- **Evidence (Windows):** 6 new tests. On 300 random pairs of sequences, the matches are as many as the longest common subsequence (checked by dynamic programming) and in order. A changed word, an added phrase and a removed one are each found; a paragraph re-wrapped over different lines shows only its one changed word, on the right pages; removed lines are placed at the word after them, or before them at the end; identical documents show nothing; documents with nothing in common are refused. Through UI Automation, the simple-text fixture against a copy with three edits (a word changed on page 2, a word removed and a word changed on page 1): exactly those three were listed ("Page 1: “reviews” changed to “review”", "Page 1: added “quarterly”", "Page 2: “Plain” changed to “Simple”"), marked on the page, and choosing one outlined it.
- **Not checked:** long documents' timing (hundreds of pages); documents whose text is read in a different order.

### Recognize Text (2026-12-02)
- **Built** (decisions for review, Q71): `WindowsOcr` (Windows.Media.Ocr through raw WinRT interfaces; IDs and method order read from System32\WinMetadata, IMemoryBufferByteAccess's from the SDK's MemoryBuffer.h), the worker's RecognizeText and AddTextLayer requests, `QpdfTextLayer` (the invisible layer and its embedded font) and the app's Recognize Text window and hint.
- **Evidence (Windows 11):** 4 new tests. Windows read "Simple" and "page" from the simple-text fixture drawn at 200 pixels an inch, every word box inside the picture. Through the worker, the same page as a scan was read and given a text layer: PDFium then finds "page", and the page draws identically. Hand-placed words are found where they were placed (within a few points), accented words come back as written, the font is embedded, and on a page turned a quarter the words follow the page as shown. Through UI Automation with a three-page scan: the hint showed on opening; the window said "All 3 pages have no text, so they will be read." with English (United States) chosen; Recognize gave "Recognized 1026 words on 3 pages, in English (United States). …" and Find then found the words.
- **Found on the way:** PDFium measures a character by its glyph's outline, so an empty glyph gave highlights no height; the font's glyph is now a box from descent to ascent, never painted.
- **Not checked:** Acrobat's view of the text layer; languages other than English; skewed scans.

### Compress PDF (2026-12-02)
- **Built** (decisions for review, Q70): `QpdfCompress` (streams packed again with Flate at its smallest, thumbnails dropped, object streams unless PDF/A-1, safe pictures resampled), `SkiaPictureRecoder` in the worker (Skia's resampling with mipmaps and its JPEG encoder), the worker's Compress request, `CompressDialog` and File, Compress PDF….
- **Evidence (Windows):** 8 new tests. A 2400 by 1600 picture at 300 dpi becomes 1200 by 800, a JPEG, the file less than a third of its size, the page drawn within a mean difference of 6 levels in 255. Keep picture quality leaves the picture's samples byte for byte and the page drawn identically, the file smaller. Text pages keep their text, page by page, and gain object streams. A gray picture stays a one-component gray JPEG; a JPEG is resampled. A picture with a decode array is left alone. A password-protected document stays protected and opens with its password; one whose permissions forbid changes is refused. A PDF/A-1 document gets no object streams and keeps its XMP. Through the worker, the same result. Through UI Automation, a 10.9 MB document with a 2400 by 1600 photo-like picture became 59.2 KB with Balanced ("Compressed from 10.9 MB to 59.2 KB, 99% smaller. One picture was made smaller. …"), shown as edited, with Undo.
- **Found on the way:** qpdf's C interface has no switch to recompress Flate streams, so the engine does it itself with .NET's zlib, keeping a result only when smaller.
- **Not checked:** large real-world scans (timing); Acrobat's view of the result.

### Delete on the page (2026-12-02)
- **Built** (decisions for review, Q69): Delete and Backspace on the view remove the chosen comment through the same path as the Comments list's Delete (RemoveAnnotation, a new version with Undo); a signature or stamp just placed is chosen once the new version is read (`ChooseNewest`); a press elsewhere or Escape lets go.
- **Evidence:** builds; the full test suite passes. RemoveAnnotation itself is covered by the annotation tests.
- **Not checked:** a real Delete key press (the checks send no input to the desktop).

### Scrolling (2026-12-02)
- **Built** (decisions for review, Q68): `DocumentScrollBars` (bars beside the view, kept in step with it), the wheel handled even when a child handled it, arrow, Page, Home and End keys that scroll, Left and Right by page, F7 for reading line by line, `Appearance.ScreenReaderRunning`, and the Scroll pattern on the document.
- **Evidence (Windows, UI Automation, outline.pdf, 60 pages):** the document says it scrolls vertically, showing 0.8% of it. Three Scroll pattern screens down showed page 2; the vertical bar ("Vertical", a ScrollBar) set to half showed page 31, the document scrolled to 100% showed page 60 with the bar at its end; back to 0% showed page 1. No horizontal bar at 100% zoom. A picture shows the bar as Windows 11's thin line at the right edge.
- **Not checked:** real key presses and wheel turns (the checks send no input to the desktop); a screen reader's flag turning line-by-line reading on.

### Signing with a certificate (2026-12-02)
- **Built** (decisions for review, Q67): `CmsSignature` (PAdES B-B CMS with .NET's ASN.1 writer), `QpdfSign` (the incremental update, with qpdf's new `Unparse` for each object), the worker's PrepareSignature request, `CertificateSignDialog` and the signing flow.
- **Evidence (Windows):** 6 new tests. A shown RSA signature and a not-shown ECDSA one each check as intact with fiypdf's verifier, signed by the certificate's name, covering the whole document, the file starting with the original bytes; the shown one draws its box. A second signature over the first leaves both intact, the first no longer covering the whole document. A hand-written document with a cross-reference table gets one in its update. OpenSSL's `cms -verify` accepts the signature over the signed bytes. A password-protected document is refused. Through UI Automation, with a certificate file made for the test: the window listed it after the store's certificates, a reason was typed, Sign… with the signature not shown said "Signed by Ada Lovelace and saved as simple-text (signed).pdf. …" and opened that file in its own tab.
- **Found on the way:** the store on the test computer held a web-server certificate (localhost), device certificates and an expired one, which can technically sign; the list now keeps only certificates meant for signing documents and in date.
- **Not checked:** a smart card or token (its PIN prompt is Windows'); Acrobat's view of the signature (needs Acrobat).

### Flatten Form (2026-12-02)
- **Built** (decisions for review, Q66): `PdfiumDocument.SaveWithFieldAppearances`, `QpdfFlatten.FlattenFormFields` (Q39's method for widgets; signature fields kept), the flatten request's form option, and the commands.
- **Evidence (Windows):** a new test: the hand-written form, its text field without an appearance, flattens at least 6 fields; the result has no form, no widgets, and its page text holds "Jane" and "Kenya" but not the hidden field's "hidden". Through UI Automation on that form: Protect, Flatten Form…, then Flatten in "Flatten form?", said "Flattened 8 form fields into the pages. Ctrl+Z undoes it.". All 364 tests pass.

### Editing bookmarks (2026-12-02)
- **Built** (decisions for review, Q65): `QpdfOutline` (add, rename, delete; links and counts set again), the worker's EditOutline request, and the Outline panel's tools.
- **Evidence (Windows):** 2 new tests. On a document with no outline, adding "Introduction" (page 1) and "Results" (page 3), then "Method" (page 2) after the first, reads back from PDFium in that order with those pages; renaming the second gives "Methods"; deleting entries one by one leaves none, and renaming one that is not there is refused, as is an empty title. In a nested outline, a bookmark added after "Section 1.1" becomes its sibling under "Chapter 1", whose /Count becomes 2; deleting "Chapter 1" takes its sections with it. Through UI Automation on the 3-page fixture: Pages, Add Bookmark… with "Introduction" said "Added the bookmark “Introduction” for page 1."; the Outline panel listed it; Rename… to "Overview" and then Delete each said so, and the panel said "This document has no outline.". All 363 tests pass.

### Search Results panel (2026-12-02)
- **Built** (decisions for review, Q64): `SearchResultsPanel`, List All in the find box, Edit, Search Results, and the rail button.
- **Evidence (Windows), through UI Automation** on the browser-made invoice: finding "the" and List All said "4 matches for “the”."; the list held 4 entries, the first "Page 1: Dear Customer, thank you for your order. The total amount due", the third "Page 1: number when paying. Our bank details are on the second page"; selecting the third outlined that match on the page and the find box said "Match 3 of 4.". All 361 tests pass.
- **Not checked:** a search of thousands of matches (the list stops at 1,000 by design); screen readers.

### Images into PDFs (2026-12-02)
- **Built** (decisions for review, Q63): `JpegInfo` (start-of-frame, JFIF density, EXIF orientation), `QpdfImages.Build` (a small writer of image pages, then qpdf), the worker's ImagesToPdf request, the app's `ImageLoader` and commands, and drops on the Pages panel.
- **Evidence (Windows):** 4 new tests. Crafted JPEG headers give 640 by 480, 3 components, 300 dpi and orientation 6 (Intel byte order) or 8 (Motorola); a header cut short and other data give nothing. Two RGB images of 200 by 100 pixels at 100 dpi make pages of 144 by 72 points and, turned a quarter turn, 72 by 144, with red at the left of the first and at the top of the turned one. Windows' own wallpaper JPEG goes in within 4 KB of its own size (not decoded again), no side over 17 inches, and is drawn. Pixels that do not match the size are refused. Through UI Automation: opening a 300 by 200 PNG (half opaque teal, the other half red, half see-through, then clear) opened "sample.pdf" with "Made a PDF of 1 image, one to a page. Save a copy to keep it." and the see-through parts on white; opening the wallpaper JPEG opened "img0.pdf" the same way.
- **Not checked:** Insert Pages… and drops, which need the file picker or a mouse drag; HEIC (not decoded by Skia on Windows; refused with a message).

### Page numbers, headers and footers, watermarks (2026-12-02)
- **Built** (decisions for review, Q62): `QpdfPageMarks` (a content stream appended per page, the page's own wrapped in q … Q), the worker's AddPageMarks request, the two windows and the commands.
- **Evidence (Windows):** 6 new tests. "Page <<page>> of <<pages>>" at the foot of the 3-page fixture reads "Page 1 of 3" to "Page 3 of 3", centred to 1.5 points, its baseline 36 points above the bottom; "Draft" at the top right ends 36 points from the right; the page's own first word has not moved. On a page turned a quarter turn, "Folio 1" sits centred at the foot of the page as shown and reads across it. A watermark's text is near the centre and its opacity is 0.25. Through the worker, numbering from 5 gives "5/7" to "7/7", and a watermark is added. Characters Helvetica lacks are refused. A watermark after a header leaves the header in Helvetica (the regression found below). Through UI Automation on the browser-made invoice: Add Page Numbers… opened with "Page <<page>> of <<pages>>" in the footer's centre; a Chinese character in a box named it and turned Add off; "Draft <<date>>" at the top right and Add said "Added page numbers to 1 page."; Watermark… with its defaults said "Added the watermark “CONFIDENTIAL” to 1 page.".
- **Found on the way:** the first build named both fonts FiyMark, so adding a watermark (Helvetica Bold) after a header turned the header bold, seen in the picture. Names now say what they hold.
- **Not checked:** documents whose pages share one content stream (each page gets its own wrapper, which is correct but repeats the shared stream's reference).

### Edit Text (2026-12-02)
- **Built** (decisions for review, Q61): Edit, Edit Text… (Ctrl+E) and the page's context menu, on Replace's one-match path (Q58): the app finds which PDFium match of the selected text lies under the selection's first character and replaces that one.
- **Evidence (Windows):** the engine path is Replace's (`ReplacingOneMatch_ChangesOnlyThatOne` and the line-following tests). Through UI Automation on the browser-made invoice: Edit Text with nothing selected said "Select the text to edit, on one page, then choose Edit Text."; after Select All (several lines) it said "Select text on one line to edit it.". All 358 tests pass.
- **Not checked:** a selection made by dragging and the edit window, which need a mouse and typing.

### Redaction in the app (2026-12-02)
- **Built** (decisions for review, Q60): marking (selection, dragged areas, search results), marks drawn over the page, Apply Redactions… with a confirmation, through `DocumentSession.RedactAsync` to S5's redactor and verifier in the worker.
- **Evidence (Windows):** 2 new tests through the worker: a word on page 1 of the fixture, marked, leaves page 1 with no text at all (it is a picture) while page 2 keeps its text, and the verifier passes; the same from a password-protected copy, decrypted with its password first, gives a document that opens without one. Through UI Automation on the browser-made invoice: Mark Search Results with no search said "Find the text to redact first, then mark the results."; after finding "Customer" (2 matches), it said "Marked 2 areas for redaction on 1 page." (each match one area, though the browser drew the word in 3 pieces); Apply Redactions… asked "Apply redactions?" with the text above; Apply Redactions said "Redacted 2 areas on 1 page, and checked that nothing under them is left in the file."; the page showed two black boxes and the tab "edited, not saved".
- **Not checked:** dragging areas with the marking tool (needs a mouse; the tool is the rectangle tool's); a large document's time (S5 measured 5.5 s for 2 pages of a 2,000-page file).

### Filling in forms (2026-12-02)
- **Built** (decisions for review, Q59): PDFium's form environment for every document with a form; fields drawn with `FPDF_FFLDraw`; reading and filling fields through `PdfiumDocument.GetForm` and `FillForm` (worker requests GetForm and FillForm, on a copy of the document shown); printing flattens a copy; the Form panel, the tint on the page, and page clicks.
- **Found (finding 63):** `FPDF_RenderPageBitmap` and `FPDF_RenderPage` never draw form widgets, whatever their appearance streams say. A text field whose value is "Ada Lovelace" rendered as an empty box in fiypdf, and printed empty; so did every filled-in form a reader opened. A form whose fields have values but no appearances (common: such forms rely on the reader to draw them) printed empty even after flattening, until each page was first loaded with the form engine, which gives every field an appearance.
- **Evidence (Windows):** 5 new form tests and 1 print test. A hand-written form lists its text field ("Full name", "Jane", at 150, 42 to 400, 62 on the page as shown), check box (export "Yes"), radio group (Small, Large), drop-down (Kenya chosen of three), multiple-choice list, read-only field; a hidden field is left out; a field with a calculation script is flagged. Filling in all five kinds gives a file that starts with the original bytes (an incremental update), reads back with the new values, and draws "Ada Lovelace" (more than 40 dark pixels inside the field); a read-only field, clearing a radio button, a missing widget and a choice out of range are refused. Through the worker, the form is read (8 widgets) and filled. Printing it to Microsoft Print to PDF puts ink in the text field (it had none before). The worker fuzz test now reads the form of 300 mutated documents, the form among the seeds. All 356 tests pass.
- **Through UI Automation** on that form: on opening, "This document has a form. Click a field, or open the Form panel, to fill it in."; the Form panel showed "Full name" with "Jane"; typing "Ada Lovelace" and moving to the check box said "Filled in “Full name”. Ctrl+Z undoes it."; the check box, then "size: Large", each said "Filled in …"; the read-only field's box was disabled; the page showed the new text, the ticked box and the chosen radio button, with fillable fields tinted.
- **Not checked:** clicking fields on the page (needs a mouse; the code path is the panel's); screen readers on the panel; real-world forms from government or tax sites (none committed); right-to-left text in fields.

### Find and Replace (2026-12-02)
- **Asked for** by the maintainer ("No find and replace"). **Built** (decisions for review, Q58): a Replace row in the find box, Edit, Replace… and Ctrl+H; the engine is `TextReplacer` (in the content-level project with redaction), with `ContentParser`, `FontCodec` and `Encodings`.
- **Probe first (finding 62):** PDFium's `FPDFPage_GenerateContent` was the obvious way to write a changed text object. On a page whose text uses character spacing (`2 Tc`), word spacing (`3 Tw`), kerning (`TJ`), horizontal scaling (`150 Tz`) and rise (`5 Ts`), changing one line and regenerating the page moved **every character on the page** by up to 48 points: kerning, scaling and rise were kept (folded into `TJ` and `Tm`) but character and word spacing were dropped. So pages are not regenerated; only the operators that change are rewritten, and the rest of the content is copied byte for byte.
- **Evidence (Windows):** 13 new tests. Replacing one word on that page leaves every character of the other four lines exactly where it was (to 0.01 point) and the line starting where it did; a match across kerning drops only the numbers inside it; Replace changes only the chosen match; Replace All with match case and whole words on two pages; a subset font (named ABCDEF+Times-Bold) gets "z" from Times-Bold and switches back (`/FiyTimesBold 12 Tf <7A> Tj /F1 12 Tf`); a composite Identity-H font with a ToUnicode map gets its own two-byte codes, and Helvetica for a letter outside its map; text drawn with render mode 3 is left and counted; text drawn twice to look bold is changed in both copies; a font restored by Q is used; a document that forbids changes is refused, and its owner password allows it, keeping the encryption; a fixture word is replaced; through the worker, counts come back and nothing found means no new version. Line following: a word split as browsers split it (`(Cus) Tj 20.68 0 Td (tomer) Tj`) becomes "Client" with the comma moving to just after it, by Helvetica's widths to 0.01 point, while the line below does not move.
- **A browser-made PDF** (an invoice page printed to PDF by Edge on this computer: subset CID fonts Calibri, Georgia, Consolas, with ToUnicode maps; not committed): 7 of 8 replacements made, the eighth (a phrase across a line break) refused. "Customer" to "Client" (twice), "thirty" to "sixty", "$1,250.00" to "$2,000.00" (bold) and "résumé" to "resume" in the document's own fonts; "ACME-7731" to "ACME-9999", "2026-114" to "2026-115" and "Café" to "Bistro" took the 9, the 5 and the B from Courier, Times and Helvetica. Before the line-following step the picture showed gaps after shorter words and overlaps after longer ones; after it, the lines read as typed. `TextReplaceRealWorldTests` (explicit) repeats this on any PDF given by FIYPDF_REPLACE_SAMPLE.
- **Through UI Automation** on that PDF: the Replace toggle opened the row; Replace with nothing shown went to "Match 1 of 2"; Replace again said "Replaced 1 match. Ctrl+Z undoes it." and went to the next match ("Match 1 of 1"); Replace All of "thirty" said "Replaced 1 match."; "nowhere" said "No matches for “nowhere” to replace."; the tab showed "edited, not saved". All 350 tests pass.
- **Found on the way:** asking qpdf about an empty object handle recorded an error that the *next* qpdf call reported, failing it. `QpdfEdit`'s type checks now answer "no" for an empty handle without asking qpdf; older code in attachments, flattening and layers had the same latent pattern.
- **Not checked:** Ctrl+H and Enter, which need key presses; right-to-left and vertical text (refused or left by design); fonts whose /Widths disagree with their font program (the read-back check catches a wrong place).

### Attach and remove files (2026-12-01)
- **Asked for** by the maintainer ("I can not add … any other document from the sidebar"). **Built** (decisions for review, Q57): Attach File…, Save Attachment… and Remove in the Attachments panel, and Protect, Attach File…; the engine writes the file into the document's EmbeddedFiles name tree.
- **Evidence (Windows):** three new tests. Attaching "notes.txt" with a description, then "Notes.txt" and "..\evil.exe" lists "Notes (2).txt", "evil.exe" and "notes.txt" with the right sizes, data and description (the path is dropped, the second name made unique regardless of case); a file one byte over 64 MB is refused. Removing the first of three files leaves the other two; a file in a comment and a number past the end are refused. Through the worker, a file is attached and then removed. Through UI Automation on attach.pdf: Attach File… was enabled; Remove on the chosen file said "Removed “factur-x.xml” from the attached files. Ctrl+Z undoes it." and the list went from 2 entries to 1. All 335 tests pass.
- **Not checked:** the file picker, which needs keystrokes; the attach path is the worker test's.

### Sign: a drawn or typed signature (2026-12-01)
- **Asked for** by the maintainer ("I can not add signature"). **Built** (decisions for review, Q56): Protect, Sign… and the Sign window; the signature is placed as a stamp.
- **Evidence (Windows):** two new engine tests: a drawn zigzag 120 by 50 units becomes a stamp 180 by 76.75 points at the place asked, named /Signature with the comment "Signature", drawn in dark blue; a typed "Jane Q. Doe" is 180 points wide, says "Signature: Jane Q. Doe", uses Times-Italic, and is drawn; an empty name, a width under 24 points and characters the font lacks are refused; the edit's wire round trip. Through UI Automation: Place on Page was off until something was drawn or typed; typed "Jane Q. Doe" showed in an italic serif; with Remember ticked, Place on Page said "Click where your signature goes. Enter places it at the top left of the page in view. Escape cancels." and signature.json held the name. All 332 tests pass.
- **Not checked:** drawing on the pad and clicking the page, which need a mouse; the strokes path is the engine test's.

### fiypdf's Print window with a preview (2026-12-01)
- **Asked for** by the maintainer: Windows' Print dialog said "This app doesn't support print preview". **Built** (decisions for review, Q55): fiypdf's own Print window, with the placement shared by the preview and the printer.
- **Evidence (Windows):** 16 new tests of the placement (a page that fits is centred at actual size; a page larger than the printable area is shrunk to 576 by 745.41 points on Letter with quarter-inch margins, or printed at 612 by 792 with Actual size; Fit enlarges a small page to the printable width; a landscape page is turned only with automatic orientation) and of page ranges (in order, each once; 0, past the end, reversed, open and non-numbers refused). Printing for real to Microsoft Print to PDF through the engine: a landscape page was turned to fill the portrait sheet with automatic orientation, and without it kept upright, centred, with the top and bottom of the sheet empty. Through UI Automation on simple-text.pdf: the window listed the printers (Microsoft Print to PDF, Adobe PDF, OneNote, XPS, an HP LaserJet, Fax), the preview was named "Preview of sheet 1 of 3: page 1"; "Fit to the paper" redrew it; pages "2-3" gave "Sheet 1 of 2 · page 2", Next sheet "Sheet 2 of 2 · page 3"; "9" showed "Type pages from 1 to 3, such as 1–3, 5." and disabled Print; Print started the job, and Microsoft Print to PDF's own "Save Print Output As" window appeared under fiypdf's window.
- **Not checked:** saving through that window by automation (its file name field would not take a value), so the printed file from the window was not inspected; the engine tests above check printed output. A real paper printer is still the maintainer's to try (release plan, item 14).

### Automatic zoom and resizing comments (2026-12-01)
- **Asked for** by the maintainer after trying preview 1: the page opened too big and not well aligned, and drawings could not be made larger or smaller. **Built** (decisions for review, Q54): the Automatic zoom, the default for new documents, and resizing by handles on the page or Resize… in the Comments panel, with the document redrawing each kind to its new rectangle.
- **Evidence (Windows):** seven new tests: a rectangle resized on pages turned 0 to 3 quarter turns has the new rectangle as shown, its new edge drawn and the old one gone, and its 4-point line; a drawing's points stretched to the new rectangle exactly (100, 692 and 200, 652 in PDF space); a text box 260 points wide that needs fewer lines and is shorter, its text drawn in the new rectangle; a stamp doubled both ways from a doubled width; notes, highlights, sizes under 6 points and an undefined size refused; a rectangle asked to go off the page kept on it; the edit's wire round trip. Through UI Automation on text-box.pdf: it opened at "Zoom, 100%" centred (the window was wide enough), and kept 100 % with the Comments panel open; choosing the text box in the panel enabled Resize…; the dialog's Width went from 60 to 90 mm; "Resized the text box on page 1. Ctrl+Z undoes it."; the box was wider on the page and stayed chosen, with its eight handles. The first screenshot showed the handles invisible: their pen was made from the accent colour before it was set (static fields in another file of the class), which had also made the drag outline transparent since the theme change; the colour is now computed where it is used. All 313 tests pass.
- **Not checked:** dragging the handles, which needs a mouse; the drag uses the same rectangle the dialog's change does, and the drawing of the outline is the move's.

### fiypdf: Attachments and Signatures as panels (2026-12-01)
- **Built** (decisions for review, Q53): the two panels on the rail, opened by Protect's commands, the menus and the notice, each following the document and version shown.
- **Evidence (Windows), through UI Automation and screenshots:** on attach.pdf, the notice's Attachments… opened the panel, with its rail button on, the explanation, factur-x.xml ("attached to the document. The invoice's data") and setup.exe, and Save Attachment… enabled; on signed-later.pdf, the Signatures rail button showed the signature as "Intact, but the document was changed after this signature.", with View Signed Version enabled, which opened "signed-later (signed version 1).pdf" and said so. The first try found the panel's list showing two rows on the new tab, the old one drawn over the new; each document now gets a new list, and the panel then listed only "Intact: the document has not changed since it was signed." All tests pass.

### Line widths and the squiggly underline (2026-12-01)
- **Draw, Line Width** and **Annotate, Line Width** (decisions for review, Q45): Thin, Medium, Thick and Heavy (1, 2, 4 and 8 points) for rectangles, ellipses and freehand drawings, for the session; **Annotate, Squiggly Underline** marks the selected text or the line being read.
- **Evidence (Windows), through UI Automation,** on simple-text.pdf: Annotate, Line Width, Thick gave "Lines will be drawn thick (4 pt)."; a rectangle round the heading then had 2,130 red pixels round it, where the 2-point one had 1,192; Annotate, Squiggly Underline on the heading gave "Underlined text on page 1 with a squiggle. Ctrl+Z undoes it." (first worded "Underlined with a squiggle text on page 1", now fixed). The engine's widths and squiggles were already covered by tests.
- **CI at `9befb4c`** (Remove Hidden Information; CI run 46781485219, Package run 46781485111): both runs passed.
- **CI at `8d53821`** (View Signed Version; CI run 46781954323, Package run 46781954340): both runs passed.
- **CI at `ca6c236`** (line widths and squiggly underline; CI run 46782453919, Package run 46782453925): both runs passed.

### View Signed Version (2026-12-01)
- **In the Signatures dialog** (decisions for review, Q44): for a signature the document changed after, View Signed Version opens the file's first bytes up to the end of the signed range, the revision that was signed, in a new tab. Signatures carry that length from the worker now; the dialog reads them again for the version shown, so the bytes cut are the ones checked.
- **Evidence (Windows):** the signature test now checks that the length is the signed document's, that cutting the updated file there gives the signed document byte for byte, and that its signature then covers it all. Through UI Automation, on a signed copy of simple-text.pdf with bytes added after signing: the entry said "Intact, but the document was changed after this signature.", View Signed Version was on, and it opened a tab "signed-later (signed version 1).pdf" with "Opened the document as it was when signed by Test Signer. It is not saved anywhere."; there the signature read "Intact: the document has not changed since it was signed." and View Signed Version was off.

### Remove Hidden Information (2026-12-01)
- **Document, Remove Hidden Information…** (decisions for review, Q43; copy rules §5n): the dialog shows what was found and removes the kinds ticked, as one change with Undo; the notice bar is checked again afterwards, and after Undo and Redo.
- **The engine** (`QpdfSanitize`, worker messages `FindHiddenInformation` and `RemoveHiddenInformation`) finds and removes in one visit: the trailer's /Info; the embedded files and JavaScript name trees; markup annotations and their pop-ups, file attachment comments counted as attached files; and, on every reachable object, /Metadata, /PieceInfo, /Thumb, /AF, /AA, and /A, /OpenAction or /Next holding a script, launch, import, submit, other-file or media action. qpdf writes the result, so encryption is kept.
- **Evidence (Windows):**
  - **4 new tests:** a document holding details, XMP, private data, a thumbnail, three attached files (tree, comment, associated), seven comments and four scripts or actions has each found and counted; removing everything leaves none of them, no active content, no comments or attachments, and the website link, page link and form field, the script link without its action, and page text unchanged; removing one kind at a time leaves the others; encryption is kept, a document that forbids changes refused, and the worker finds and removes the same.
  - **Through UI Automation,** on active.pdf (a script and two attached files): the dialog showed "Document details and private data", "Attached files (2)" and "Scripts and actions (1)" ticked and "Comments (none found)" off; Remove gave "Removed the document's details and private data, 2 attached files and 1 script or action. Ctrl+Z undoes it." and the notice bar went; asking again said "This document has no hidden information to remove."; Undo brought the document and its notice back (the notice did not return before this was fixed).
- **CI at `e1a4bfd`** (signatures; CI run 46780357576, Package run 46780357728): both runs passed, with OpenSSL required for the signature tests on Windows and Ubuntu, and the NativeAOT packages built.

### Signatures (2026-12-01)
- **Document, Signatures…** (decisions for review, Q42; copy rules §5m), the notice bar's sentence and button for a signed document, and "Change a signed document?" before its first change.
- **Reading:** PDFium gives each signature's contents, byte range, subfilter, reason and time (`FPDF_GetSignatureObject` and the `FPDFSignatureObj_` functions, now bound). **Checking** (`PdfSignatures`, in the worker, message `GetSignatures`): the byte range must start at 0 and lie in order inside the file; the CMS is read with .NET's `AsnReader` (BER); the signer's certificate is found by issuer and serial number or by key identifier; the digest of the signed bytes is compared with the signed attributes' message digest, and the signature verified over the attributes' DER (RSA PKCS #1 v1.5, RSA-PSS with the hash's length of salt, ECDSA). For adbe.pkcs7.sha1 the SHA-1 of the signed bytes must equal the signed content. Anything unexpected gives "not checked" with a reason.
- **No new package:** System.Security.Cryptography.Pkcs is not part of .NET, so the parts of CMS needed are written on System.Formats.Asn1 and the inbox X.509, RSA and ECDSA classes.
- **Evidence (Windows):**
  - **6 new tests,** on documents signed by OpenSSL 3.5 (`openssl req` for a new self-signed key, `openssl cms -sign -binary` over the bytes around a placeholder qpdf wrote): RSA with signed attributes, RSA without them, and ECDSA P-256 all intact, naming "Test Signer", the reason, the time and the certificate's dates; one letter of the signed reason changed gives "broken"; bytes added after the signature give "intact" but not covering the whole document; an unsupported format, data that is not CMS and a byte range outside the file each say why they were not checked; and the worker returns the same. CI now requires OpenSSL on Windows and Ubuntu (`PDF_SUITE_REQUIRE_OPENSSL`); on macOS, whose `openssl` is LibreSSL, they skip.
  - **Through UI Automation,** on a copy of simple-text.pdf signed by OpenSSL: the notice read "This document is signed; Signatures… shows whether it has changed since."; the dialog's first line said trust is not checked, and the entry read "Signed by Test Signer. Signed Tuesday, December 1, 2026 9:04 PM. Reason: Approved. Intact: the document has not changed since it was signed. Certificate issued by Test Signer, valid from 12/1/2026 to 12/31/2026."; Rotate Right asked "Change a signed document?" with Cancel focused, Cancel left the document unedited, Change It rotated it, and Rotate Left did not ask again.
- **CI at `b7ad25b`** (two pages side by side; CI run 46778162445, Package run 46778162532) and **at `1743b89`** (full screen; CI run 46778884117, Package run 46778884178): all four runs passed.

### Full screen (2026-12-01)
- **View, Full Screen or F11** (decisions for review, Q41): the window goes full screen, every bar and panel is hidden, and one page is fitted; F11 and the page keys are caught before the page's own (Right, Down, Space, Page Down; Left, Up, Backspace, Page Up; Home, End). Escape, F11 or the Leave Full Screen button restores the window state, page layout, zoom or fit, and each bar's visibility, at the page reached.
- **The panel** at the top ("Full screen. Press Esc to leave; arrow keys go from page to page.") shows for four seconds on entering and again when the pointer reaches the top edge, staying while the pointer is over it; screen readers announce it.
- **Evidence (Windows), through UI Automation,** on outline.pdf: View, Full Screen made the window 1366 by 768, the screen's size, with the menu bar and the Sidebar button hidden and the panel and its button shown; the screenshot showed one page fitted. Leave Full Screen restored the 1000 by 749 window and the menu bar, with "Left full screen at page 1." and "Page 1 of 60   100%". The first screenshot showed the button's dark text on the dark panel; it now has light colours.
- **Not driven:** the page keys and Escape, which need keyboard input.

### Two pages side by side (2026-12-01)
- **View, Page Layout** (decisions for review, Q40): One Page, Two Pages, Two Pages with Cover, scrolling continuously.
- **The layout** (`PageLayout`, a calculation of its own, tested apart from the view): rows from the top a gap apart, pages in a row top-aligned; in two-page layouts a spine in the middle, each side as wide as the widest page, left pages ending at it and right pages starting a gap after; the cover alone on the right; a document with pages on one side only centred as one column. The view now takes every page's left edge from it, where it centred each page on its own before; a row's pages share a top, so finding the page in view steps back to the row's first page.
- **Fits** fit a whole spread (twice the widest page and three gaps), so every row keeps the zoom. **Next and Previous** move a row. **The status bar** reads "Pages 3–4 of 60".
- **Evidence (Windows):**
  - **6 new tests:** one page to a row as before; pairs at a middle spine with a wide page among them, the last page alone on the left, rows as tall as their taller page; a cover alone on the right then spreads, at scale 2; one-page and empty documents in every arrangement.
  - **Through UI Automation,** on outline.pdf (60 pages): Two Pages showed "Pages 1–2 of 60" and "Showing two pages side by side."; Next showed "Pages 3–4"; Fit Width gave 46% with the spread centred; Two Pages with Cover kept the place ("Pages 2–3"), Previous went to "Page 1" with page 1 alone on the right; One Page with Fit Width gave 120%, "Page 1 of 60". The drawing and tabs checks passed again unchanged.
  - **Found and fixed while checking:** with the spine at the widest left page, a wider page elsewhere pushed ordinary spreads to the left of the view; the spine is now in the middle.
- **CI at `bd067cc`** (flattening; CI run 46775825330, Package run 46775825027): both runs passed, Poppler's comparison of flattened and unflattened pages on Ubuntu included.

### Flattening comments (2026-12-01)
- **Annotate, Flatten Comments…** (decisions for review, Q39): after "Flatten comments?", every visible comment with an appearance becomes part of its page, as one change with Undo; the message says how many, and how many were left.
- **The engine** (`QpdfFlatten`): for each markup annotation not invisible, hidden or no-view, its normal appearance (or the one its /AS names) is placed by the standard's rule (the /BBox through the /Matrix, mapped onto the /Rect), drawn as a form XObject after the page's content, with an ExtGState for its /CA, and removed with its pop-up. The page's content is wrapped in q and Q; its resources, and their /XObject and /ExtGState, are its own copies. qpdf writes the result, so encryption is kept. Permissions: modify and comment, or the owner password. The worker message `FlattenComments` returns the counts with the document.
- **A difference found** (finding 61): PDFium draws comments ignoring their opacity (/CA); flattened, the same comment is drawn see-through, as the standard says. So in this app a see-through comment looks more solid before flattening than after; other viewers that honour /CA show it alike.
- **Evidence (Windows):**
  - **7 new tests and 1 for Poppler:** seven kinds of comment (highlight, strikethrough, note, rectangle, drawing, text box, stamp) flattened on pages turned 0 to 3 quarter turns, pages 1 and 2 rendered by PDFium the same before and after (at most 1 pixel in 500 off), no comments left, the text box's and stamp's words now page text; a link kept, a hidden highlight and a rectangle without an appearance left and counted; resources shared with page 2 not changed, page 2 the same, and a half see-through rectangle drawn see-through; encryption kept, a document that forbids changes refused, the owner password allowed, and the worker returning the counts. In CI, Poppler draws the flattened page as it drew the comments.
  - **Through UI Automation,** on stamps.pdf: "Flatten comments?" with Cancel focused; Flatten gave "Flattened 3 comments into the pages. Ctrl+Z undoes it.", the Comments tab said "No comments in this document." and the stamps were still drawn; Undo listed all three again. On simple-text.pdf: "There are no comments to flatten.", with nothing asked.
- **CI at `cf4e19c`** (moving comments; CI run 46774600631, Package run 46774600914): both runs passed.

### Moving comments (2026-12-01)
- **On the page** (decisions for review, Q38): with no tool chosen, a press on a comment that can move chooses it, in the Comments tab too, and a drag moves it with a dashed outline that stays on the page; Escape cancels; the pointer shows a move cursor over one. **Without dragging,** the Comments tab's Move… takes the distances from the page's left and top edges, in millimetres or inches by region.
- **The engine** (`MoveAnnotation`): the distance as shown is turned into PDF space by the page's rotation, shortened to keep the rectangle inside the page's box, and added to /Rect, /QuadPoints, /Vertices, /L, /CL and every /InkList stroke; a /Popup's rectangle moves too. Appearances are drawn in the rectangle, so they move with it. Highlights, underlines, strikethroughs and squiggly underlines are refused.
- **The page finds comments** from a list read once per version without the text they mark (`GetAnnotationPlacesAsync`; the worker skips reading characters when asked).
- **Evidence (Windows):**
  - **7 new tests:** a rectangle moved 50 and 30 points as shown on pages turned 0 to 3 quarter turns, listed and drawn at the new place, nothing left at the old one; a drawing, a text box, a note and a stamp moved together, the drawing's strokes shifted, two pushed past the page's corners kept on it, sizes kept, the text box's text drawn at its new place; a note's pop-up moving along; a highlight, no distance and a missing comment refused; and through the worker, a note moved and the places listed without marked text.
  - **Through UI Automation,** on stamps.pdf: Move… was off until a stamp was chosen; its dialog said "Where its top-left corner is on page 1, in millimetres. It stays on the page." with "From the left edge (mm)" 155.2 and "From the top edge (mm)" 21.2 (the fields first had no names for screen readers, now fixed); setting both to 20 gave "Moved the stamp on page 1. Ctrl+Z undoes it.", the stamp stayed chosen, and the screenshot showed it 20 mm from the page's left and top.
  - **Not driven:** dragging on the page, which needs mouse input.
- **CI at `aac7e58`** (attachments; CI run 46773550062, Package run 46773550126): both runs passed.

### Attachments (2026-12-01)
- **Document, Attachments…** (decisions for review, Q37; copy rules §5k), and Attachments… on the notice bar: the attached files, with name, declared size, where each is and its description; Save Attachment… saves the one chosen. Nothing is opened.
- **The engine** (`QpdfAttachments`) lists file specifications with an embedded file from the embedded files name tree, in tree order, walked once per node within 100,000 nodes and 32 levels, then from file attachment comments page by page; at most 10,000. Data is decoded only to save it, and refused over 256 MB, before decoding when the declared size says so. The worker's messages `GetAttachments` and `GetAttachmentData` carry them; the app checks the list's order, count, pages and lengths.
- **Saving** (`AttachmentName`): the suggested name is the last part of the document's, without characters Windows forbids or control and Unicode format characters, at most 120 characters keeping the extension, never a device name. Programs, scripts and macro-enabled files (from Outlook's blocked list, in part) need "Save a program or script?". The file is written through `SafeFile`, then marked with a Zone.Identifier stream, zone 3.
- **Evidence (Windows):**
  - **15 new tests:** attachments listed from a two-level name tree whose root lists itself among its kids, a file specification without data left out, and a comment's attachment on page 2, in order, with names, descriptions and declared sizes; data read exactly, a missing one and one declared over 256 MB refused; through the worker, encrypted; eleven names made safe (paths, forbidden characters, trailing dots, CON and COM1, a right-to-left override, control characters); a long name keeping its extension; programs recognised, a right-to-left disguise included.
  - **Through UI Automation,** on a copy of simple-text.pdf with factur-x.xml and setup.exe attached: the notice read "This document has 2 attached files. For your safety, they do not run or open here." with an Attachments… button; the dialog listed "factur-x.xml, attached to the document. The invoice's data" (chosen, Save Attachment… on) and "setup.exe, attached to the document"; saving setup.exe asked "Save a program or script?" with Cancel focused, and Cancel saved nothing. simple-text.pdf's dialog said "This document has no attached files."
  - **Not driven:** Windows' save dialog, which UI Automation cannot drive here, and so the mark of the web on a saved file.
- **CI at `2e8ef3c`** (the notice; CI run 46772423184, Package run 46772423160): both runs passed.

### A notice for content that does not run here (2026-12-01)
- **What it does** (decisions for review, Q36; copy rules §5j): once a document shows, the worker looks through its structure with qpdf (message `GetActiveContent`) and the app shows a bar under the tabs naming what never runs or opens here, with Details… and Dismiss. It is kept for each tab, and comes back after inserting pages only if something new is found.
- **How it looks** (`QpdfActiveContent`): from the trailer, every dictionary, array and stream dictionary a viewer can reach, each indirect object once, at most 2,000,000 and 100 deep, no stream data read. Scripts: JavaScript or ECMAScript actions, or a /JS entry. Other files or programs: Launch, GoToR, GoToE, GoToDp and ImportData actions. Forms that send data: SubmitForm. XFA: a form dictionary with /XFA. Media: Rendition, Movie, Sound, 3D-view and rich-media actions, and Movie, Sound, Screen, 3D and RichMedia annotations. Attached files: file specifications with an /EF stream, so one attached file is counted once however many places refer to it.
- **A bug found and fixed** (finding 60): the status bar was cut off after a document opened ("simple-text.pdf Pag"). Avalonia measured the new text but did not lay its row out again. The status is now also worked out once per round of the dispatcher rather than for every tile that arrives.
- **Evidence (Windows):**
  - **10 new tests:** a plain document has nothing to report; each of seven placements found and only its kind (document-level JavaScript in the names tree, a link's script, a launch open action, a page's submit-form action, two attached files in two places, an XFA form, a rich-media annotation); all together, through an object referring to itself and two referring to each other, and in an encrypted copy; and through the worker, encrypted and plain.
  - **Through UI Automation,** on a copy of simple-text.pdf with a script and two attached files: the bar read "This document has scripts and 2 attached files. For your safety, they do not run or open here."; Details… listed "Scripts do not run, so some buttons or form calculations may not work." and "Its 2 attached files are not opened."; Dismiss hid it. simple-text.pdf showed no bar. After the status fix, the status text measured 220 pixels wide, its full text, where it had been 124; the tabs check passed again.
- **CI at `6038614`** (links; CI run 46764124229, Package run 46764124379): both runs passed.

### Links in documents (2026-12-01)
- **Following links** (decisions for review, Q35; copy rules §5i): a click, without a drag, follows a link, with a hand over one; a line being read with links says where they go, and Enter or a screen reader's activate command follows them. Pages here are gone to; web and email addresses open after "Open this link?"; nothing else is followed.
- **The engine** reads each page's links with PDFium (`FPDFLink_Enumerate`, now bound), at most 1,000 a page, where they are on the page as shown, and what each does: a page here and the point on it as shown, an address, or something not followed. The worker sends them (message `GetLinks`), and the app checks each again: a page the document lacks, or a place that is not a number, is read as a link not followed.
- **Addresses** (`LinkAddress`): only http and https with a website and no user name before it, and mailto. They are shown and opened ASCII only, an international website in punycode. Everything else, file:, javascript:, data:, ms-settings: and all other schemes included, is refused.
- **A bug found and fixed** (finding 59): PDFium's destination for a link or outline entry pointing into *another* file names a page of that file, but was read as a page of this one. A link, or an outline entry, to page 2 of another.pdf went to page 2 here. The outline had this since it was built.
- **Evidence (Windows):**
  - **21 new tests:** every kind of link read with where it goes (a page with a point, a page by a go-to action, a named destination, a website, javascript:, a program, another file, no action); on pages turned a quarter, a half and three quarters, each link where the page shows it and its target point as shown; through the worker, the same links, and what a worker might send read safely; web and email addresses offered ASCII only, a website and a recipient named; 11 other kinds of address never offered; and an outline entry into another file going to no page here.
  - **Through UI Automation,** on a copy of simple-text.pdf whose first three lines are links: the lines with links offer Invoke and say "Link to page 3. Press Enter to follow it.", "Link to example.com. …" and "Link to something this app does not open."; a line without one offers neither. Activating the website line showed "Open this link?", "It opens in your web browser, on the website example.com:" and the address, with Cancel focused; Cancel closed it and opened nothing. The javascript: line gave "This link was not followed: “javascript:alert(1)” is not a web or email address this app opens." The heading's link gave "Went to page 3.", the status bar said page 3, and reading went on from page 3's first line below the link's point.
  - **Not driven:** clicking a link with the mouse, and opening the browser, which would send the test to a website.
- **CI at `64b62ef`** (stamps; CI run 46752770910, Package run 46752770896): both runs passed, Ubuntu's included, so the font test now holds on both systems.

### Stamps (Milestone 2, 2026-12-01)
- **Draw, Stamp** and Annotate, Add Stamp (decisions for review, Q34): Approved, Not Approved, Draft, Final, Confidential and For Comment. A click places one, its top-left corner there; Enter at the top left of the page in view. Choosing another stamp while one waits replaces it.
- **The engine** writes a /Stamp with its standard /Name and its title as /Contents, sized to its label: Helvetica-Bold 16 points, measured with PDFium's widths, 10 points of padding across and 7 up, a 2-point border with 4-point rounded corners, upright on a turned page, kept on the page. Text boxes' font support now covers both standard fonts (`AnnotationFonts`).
- **Evidence (Windows):**
  - **3 new tests and 2 extended:** a stamp where it was put, sized to its label, green, its border on every side and its label across it, on pages turned 0 to 3 quarter turns, with /Name /Approved and Helvetica-Bold; every stamp's name among ISO 32000-2's, its label its title in capitals, its colour at least 4.5:1 against white, all six in order on one page, one put past the corner kept on the page, an unknown stamp, no place and no fonts refused; through the worker, added and listed with its title and author; the worker's message carrying one. Poppler draws a Draft stamp in blue in CI.
  - **Through UI Automation:** Draw, Stamp listed the six; Approved chose the tool ("Click where the Approved stamp goes. …"), the Draw button pressed. Annotate, Add Stamp, Not Approved replaced it, and Finish Drawing ended it. On a PDF with three stamps, they were drawn green, red and blue, and the Comments tab listed "Stamp on page 1. Comment: Approved", "… Not Approved" and "… Draft", with Change Colour off.
  - **Not driven:** placing a stamp by clicking or pressing Enter.
- **CI at `47590da`** (text boxes; CI run 46750429519, Package run 46750429560): Windows, packaging and the certification kit passed; **Ubuntu failed** one test, which expected the euro sign to be 556 thousandths of an em wide, as PDFium gives it on Windows. On Linux PDFium gives 667 (finding 58). The test now checks the widths that agree, and that € has one; fixed in the next commit.

### Text boxes (Milestone 2, 2026-12-01)
- **Draw, Text Box…** and Annotate, Add Text Box… (decisions for review, Q33): a click places a box 200 points wide, a drag sets its width, Enter places one at the top left of the page in view; the window then asks for the text, with the box's place shown meanwhile. Edit Comment… on a text box asks for its new text, and the box is drawn again.
- **The font:** Helvetica, not embedded, in WinAnsiEncoding (code page 1252). PDFium gives its widths by Unicode character (`FPDFFont_GetGlyphWidth`, now bound): i 222, W 944, A 667, € 556, em dash 1000, as Helvetica's are. For a character Helvetica lacks it gives a stand-in width (278 for 中), so what can be drawn is decided by the encoding, not by PDFium. Text with other characters is refused in the dialog, naming them.
- **The engine** lays the text out in lines wrapped at words, a word wider than the box broken at its edge, 1.2 times the size apart, and writes /FreeText with /DA "/Helv 12 Tf 0 g", /Q 0, a 1-point border, and an appearance drawn upright as the reader sees the page, with Helvetica and its /Widths written into its resources. The box grows down to its text and is kept on the page. Text is written as escaped literal strings, ASCII only.
- **Editing another application's text box** keeps its size from /DA, removes its old rich text (/RC) and default style (/DS), and draws it in Helvetica; a callout (/CL) is refused.
- **Evidence (Windows):**
  - **5 new tests and 2 extended:** the font's widths, wrapping and the characters it cannot draw; a text box where it was put and upright on pages turned 0 to 3 quarter turns, its text running across it in two lines; one growing to four lines and kept on the page, with brackets, a backslash, é, € and curly quotes escaped in its content; text, sizes and lengths it cannot hold refused, and no font refused; editing drawing the new text and growing the box, another application's box losing its rich text and keeping its size, a callout refused; through the worker, added, listed with its author and edited; and the worker's message carrying a text box. Poppler draws it in CI, its text as wide as Helvetica's widths say.
  - **Through UI Automation:** Draw, Text Box… chose the tool ("Click where the text box goes, …"), and Finish Drawing ended it. On a PDF with a text box, the Comments tab listed "Text box on page 1. Comment: Box text", with Change Colour off. Edit Comment… opened "Edit Text Box" with the text in its "Text" field; typing "Café 中文" showed "A text box can show the letters of Western European languages only, for now. Remove: 中 文. …" and turned Update Text Box off; a longer text turned it on, and updating showed "Updated the text box." and the new text, drawn in three lines inside the red border.
  - **Not driven:** placing a box by clicking or pressing Enter, which needs mouse or keyboard input sent to the desktop.
- **CI at `d3a637e`** (drawing tools; CI run 46744261637, Package run 46744261552): both runs passed.

### Drawing tools (Milestone 2, 2026-12-01)
- **Rectangles, ellipses and freehand drawings** (decisions for review, Q32), from Draw on the edit bar and the Annotate menu:
  - **Rectangle and Ellipse** go round the selected text, or the line being read, at once. Otherwise the tool waits for a drag, a click (a shape 144 by 72 points) or Enter (one near the top left of the page in view); Escape cancels.
  - **Freehand** collects strokes on one page into one drawing, added with Enter, Escape, Finish Drawing, choosing Freehand again, or starting on another page. Undo takes back the last stroke until then.
  - **A drawing in progress is added before anything that reads or leaves the document:** another edit, Redo, saving, printing, exporting, splitting, merging, extracting, another tab, opening, closing and quitting. Quitting counts it as an unsaved change.
- **The engine** writes /Square and /Circle annotations with /BS and an appearance drawn inside the rectangle, the ellipse as four Bezier curves, and /Ink with /InkList and round-capped lines. Shapes are kept on the page; lines are more than 0 and at most 20 points wide; a drawing has at most 10,000 points, also checked when the worker reads the request.
- **Change Colour** redraws rectangles, ellipses and drawings, keeping another application's fill (/IC), dashes and inset (/RD); one with a cloud border is refused, since redrawing it plainly would change it.
- **Two improvements to every change, found while building this:**
  - **Changes are made one at a time.** Two changes started together, such as a second shape added while the first was still being written, both started from the same version, so the second replaced the first. Edits, Undo and Redo now wait for the one before; switching documents, saving and printing wait too.
  - **No more white flash after a change.** A new version used to clear the page until its tiles arrived. When its pages are laid out as before, the old version's tiles in view now stay on screen until the new ones replace them, and a shape or drawing being added stays drawn over them, so nothing flickers.
- **Evidence (Windows):**
  - **6 new tests and 2 extended:** rectangles and ellipses outlined inside where they were drawn on pages turned 0 to 3 quarter turns (pixel checks of edges, corners and middle); a drawing following its strokes with round ends, a single point drawn as a dot; shapes and drawings recoloured with their line widths kept, and another application's filled, dashed rectangle redrawn; impossible shapes and drawings refused, and one past the page's edge kept on it; shapes and drawings through the worker, listed with their kinds, comments and authors; the worker's message refusing a drawing of over 10,000 points. A foreign line annotation is still refused for recolouring, and Poppler draws the rectangle, the ellipse and the drawing in CI on Linux.
  - **Through UI Automation:** with the heading being read, Draw, Rectangle drew a red rectangle round it ("Added a rectangle on page 1. Ctrl+Z undoes it.") and Draw, Ellipse an ellipse. With nothing being read, Ellipse waited ("Drag on the page to draw an ellipse, …"), the Draw button pressed and the menu showing Ellipse chosen; Finish Drawing ended it. Annotate, Draw Freehand chose Freehand, and choosing it again ended it. The Comments tab listed "Rectangle on page 1" and "Ellipse on page 1"; Change Colour, Blue turned the rectangle blue; three Undos removed all three changes. The Draw button sits on the first row beside the colour list at the window's first size.
  - **Not driven:** drawing by dragging, clicking on the page, and Enter and Escape, as these need mouse or keyboard input sent to the desktop. The tests cover what they produce.
- **Not built yet:** moving or resizing shapes on the page, choosing the line width, lines and arrows, polygons, text boxes and stamps.

### Preferences (2026-12-01)
- **Edit, Preferences…** (copy rules §14; decisions for review, Q31) holds only what is built:
  - the reader's name on new comments, empty by default, so no name is written unless the reader enters one (Q16);
  - whether Open Recent remembers documents: on by default; turning it off clears the list, and no open or save adds to it after;
  - the zoom new documents open at: actual size by default, as before, or fit width, or fit page.
- **The author name** reaches the document as each new comment's /T, trimmed, without control characters, at most 200 characters; through the worker, the edits now carry it.
- **Storage:** `preferences.json` beside the recent list, in the same folder; a file that cannot be read gives the defaults, which change nothing.
- **CI at `ba32789`** (preferences; CI run 46736807993, Package run 46736808144): both runs passed, on Windows and Ubuntu, with the MSIX installed and launched and the certification kit's job passing.
- **Evidence (Windows):**
  - **1 new test and 1 extended:** an author written only when given, trimmed and cut to 200 characters, and none on a comment without one; and authors carried through the worker for a highlight and a note.
  - **Through UI Automation:** in Preferences, "Test Reviewer" as the name, Fit width, and the recent list off, then Save: "Preferences saved.", `preferences.json` holding all three, and the recent list's file gone. A new highlight was listed as "Highlight on page 1: “Simple text page 1”. By Test Reviewer". Started again on outline.pdf, the app opened it at 120% (fit width) and did not add it to the recent list.

### Document tabs (Milestone 2, 2026-12-01)
- **Documents open in tabs** (decisions for review, Q30). Opening adds a tab; opening a document already open shows its tab. Each tab keeps its own worker, its versions and undo history, and its zoom and place, which come back when it is shown again. The window holds the shown tab's state; switching stores it in the tab and loads the other.
- **Unsaved changes:** a tab with them is marked "•", named "…, edited, not saved" for screen readers. Closing it asks "Save your changes?"; quitting asks for each such document in turn, the shown one first.
- **Keys:** Ctrl+Tab and Ctrl+Shift+Tab, caught before Avalonia uses Tab for focus, and View, Next Document and Previous Document; Ctrl+W, Ctrl+F4 or a tab's × closes.
- **Found:** Avalonia's tab strip reports itself to UI Automation as a list of list items, not a tab list. Screen readers will say "list item"; to report upstream, and to check with NVDA.
- **Evidence (Windows), through UI Automation:**
  - simple-text.pdf open; File, Open Recent, outline.pdf added a second tab and showed it. View, Previous Document showed the first again.
  - Document, Rotate Right marked the first tab "simple-text.pdf, edited, not saved". Choosing the other tab, then View, Next Document, came back to it with the edit and Undo still there.
  - Opening outline.pdf again from Open Recent showed its tab: still two tabs.
  - The edited tab's × asked "Save your changes?"; Cancel kept it; Discard Changes closed it and showed outline.pdf.
  - A screenshot showed the strip: "simple-text.pdf •" with its ×, and "outline.pdf".
- **CI at `f23cb97`** (export; CI run 46733564132, Package run 46733564133): both runs passed, the certification kit's job included.
- **CI at `c09172b`** (tabs; CI run 46735321844, Package run 46735322233): both runs passed.

### Export pages as images (2026-12-01)
- **File, Export Pages as Images…** (decisions for review, Q29) saves PNG images of all pages, the selected pages or the page in view, at 72, 150 or 300 dpi, into a folder the reader chooses. A preview gives the number and size of the images; no file is replaced; a partial failure says what was saved.
- **Rendering:** the worker renders each page as one tile up to 4,096 pixels each way, the most it allows, which covers Letter and A4 at 300 dpi. Larger pages are rendered in tiles, written straight into the image's own buffer, and joined. Images over 100 million pixels (400 MB while made) are refused, with a suggestion to lower the resolution.
- **Found while testing:**
  - **Joined tiles differ from one render** in a few anti-aliased pixels: 0.07% of bytes for the simple-text page in 500-pixel tiles, not only at the seams. The worker's own whole-page render matched the in-process one exactly, so the difference is tiling itself. The view, which renders in tiles, shows the same; for exports, ordinary pages are now one render.
  - **A pixel too many:** 792 points at 150 dpi came out 1,651 pixels tall, as 792 × 150/72 is 1650.0000000000002 in floating point and sizes round up. `PageSize.ToPixels`, shared by the renderer, the view's tile grid and the export, now rounds to a millionth first. Every test still passed after the change.
- **Evidence (Windows):**
  - **3 new tests:** image sizes at each resolution and the size limit; tiles covering an image exactly once; and the page rendered through the worker as one tile identical to a whole render, and in 500-pixel tiles within 0.1% of it.
  - **Through UI Automation:** File, Export Pages as Images… previewed "This makes 3 PNG images, 1,275 × 1,650 pixels each.", with "The selected pages" unavailable until pages are selected.
  - **Not driven:** saving. Windows 11's folder picker does not expose its folder box to UI Automation (tried here), so neither this export's nor Split PDF's saving could be scripted. The rendering, joining and naming are what the tests cover; the PNG encoding is Avalonia's.
- **CI at `d46fdcd`** (Split PDF; CI run 46732042656, Package run 46732043292): both runs passed. **The certification kit's first run:** overall PASS, 23 tests passed, 1 failed: "Blocked executables", which a desktop app may fail. It names `CreateProcessW` (the app starting its document engine, which the security design requires), `ShellExecuteExW` (opening a link or file the reader chooses), and strings in PDFium's and ANGLE's libraries.

### Split PDF, and the certification kit in CI (2026-12-01)
- **Split PDF…** (Document menu; copy rules §8; decisions for review, Q28) divides the document as shown, every N pages or at each top-level bookmark, into a folder the reader chooses.
  - A preview says how many files and which pages each holds.
  - Names come from the pages or the bookmark, are made safe on every OS (separators, wildcards, control characters, trailing dots, reserved Windows names), and never replace a file: " (2)" is added.
  - Each part is a page rebuild in the worker, so it keeps the document's protection, and is written through `SafeFile`.
  - Cancel stops a split in progress. If a part fails, the parts already saved stay, and the dialog says how many.
- **The Windows App Certification Kit** (release plan item 12) runs on the MSIX in a CI job of its own. Failed tests become error annotations and warnings warning annotations, but the job does not fail the run, while the package still has a test identity and placeholder icons.
- **Evidence (Windows):**
  - **4 new tests:** parts every N pages; parts at top-level bookmarks (unordered, repeated, pointless and out-of-range bookmarks, and the pages before the first); safe names and never-replacing paths; and parts built through the worker, each with its pages.
  - **Through UI Automation,** on the 60-page outline fixture: Document, Split PDF… previewed "This makes 6 files: pages 1-10, pages 11-20, pages 21-30, pages 31-40, and 2 more."; at 1 page, 60 files; by bookmarks, "pages 1-10, pages 11-40 (Part A), pages 41-60 (Part B)". Cancel closed it and left the document as it was.
  - **Not driven:** choosing a folder and saving: Windows 11's folder dialog cannot be operated by the script. The parts and the writing are what the tests cover.

### Third-party notices for the Windows package (2026-12-01)
- **With the maintainer's approval,** 22 licence files were downloaded (about 415 KB): PDFium's and its libraries' from PDFium at `chromium/8111` and the revisions its DEPS pins, FreeType's README for its version, and qpdf's and OpenSSL's licences from their repositories. Each file's address and SHA-256 are in `docs/licensing/notices/SOURCES.md`.
- **What the build contains** was taken from bblanchon/pdfium-binaries' own `08-licenses.sh` at `chromium/8111`. It lists the licences of the libraries a build links. Every one a Windows build without V8 can link is included (Q27).
- **Found on the way:**
  - The qpdf Windows release has no licence text for qpdf or for the OpenSSL it embeds. The OpenSSL in it is 3.5 or later: it has SLH-DSA, new in 3.5. OpenSSL 3's licence is Apache-2.0.
  - qpdf's NOTICE carries a notice of its own, for its SHA-2 code (MIT, sphlib), which Apache-2.0 §4(d) requires to be passed on.
  - FreeType's licence and the IJG's ask for a credit line in the documentation; both are at the top of the notices and in `NOTICE`.
- **The result:** `THIRD-PARTY-NOTICES.txt`, 366 KB, 24 components, built by `tools/licensing/build-notices.ps1`. It ships beside the app and opens from About, Third-Party Licences. CI fails if it differs from what the script builds, and the Windows package fails without it.
- **Found and fixed:** Windows PowerShell 5.1 read the script as ANSI and turned "©" into "Â©", while PowerShell 7 in CI would not have, so the check would have failed. The script is now ASCII, with the sign written by its code.
- **Not covered:** the macOS and Linux packages, whose native libraries differ (GnuTLS on Linux); their lists wait until after the Windows release (Q25).
- **CI at `229bced`** (the start screen and toolbar; CI run 46720304049, Package run 46720304480): both runs passed, with the "Open with" check now required, and the network check passing again.
- **CI at `4de653e`** (the notices; CI run 46729883391, Package run 46729883523): both runs passed. On Windows, PowerShell 7 rebuilt `THIRD-PARTY-NOTICES.txt` identical to the committed copy, and the Windows package contained it.

### CI at `e598319` (2026-12-01): no network use on Windows; "Open with" works
- **Both runs passed** (CI run 46718783380, Package run 46718782643).
- **Network (Windows):** with connection auditing on, the installed app read 2,000 pages, searched and selected text, and neither it nor its worker made or tried any connection. The script's control connection was in the log, so the audit was working. The PRD's "no network use while reading" is now checked on Windows on every push.
- **"Open with":** the PDF opened through the package's registered class (`AppXvg54z405…`), and the app started with it as its argument. That check is now required.
- **Timings, first run on fresh runners:** the window in 130 ms from the portable ZIP, and 302 ms as the installed MSIX; 2,000 pages searched in 3.2–3.3 s.

### A start screen, a two-row toolbar and a shortcut list (2026-12-01)
- **With no document open,** the window shows a start screen (copy rules §2): "Start with a document", Open PDF…, the recent documents, each of which opens its document, and the privacy promise. Before, it showed an empty grey area.
- **The toolbar** went from three rows to two (decisions for review, Q26). The first row holds files, history and comments; the second holds Sidebar and Search beside page navigation and zoom. Rotate Left, Rotate Right and Delete moved to the Pages tab; Open Recent, Merge PDFs…, Close Document and Document Properties are in the File menu.
- **Help, Keyboard Shortcuts** lists every shortcut in groups, written for the platform. Each shortcut is labelled by what it does. Every one listed was checked against the key handling in the code.
- **Evidence (Windows), through UI Automation:**
  - On a first run, the start screen showed its heading and "Documents you open will be listed here.", and the status said "No document open."
  - After a document had been opened, the next start listed it, with its full path as help text, and choosing it opened it and hid the start screen.
  - The toolbar's buttons came in the new order; screenshots showed two rows with nothing wrapped at 1,000 pixels.
  - Keyboard Shortcuts opened from the Help menu and listed Ctrl+O, Ctrl+Shift+S, Ctrl+G and the rest.
- **Not driven:** the scripts of earlier sections that pressed Rotate Right, Delete Page, Document Properties or Merge PDFs… on the toolbar. Those commands now live in the Pages tab or the menus, and run the same code there.

### CI at `518d9ce` (2026-12-01): every test on every OS; packages hit by GitHub and Ubuntu outages
- **Tests (CI run 46664955989): all passed on Windows, macOS and Ubuntu.** macOS got a runner this time, so the thumbnails, comments, document details and merge are now tested on all three OSes.
- **Packages (run 46664955975):** all three built. The MSIX, the AppImage and the .deb on Debian 12 and 13 installed and launched.
  - **The DMG launch never ran:** no macOS runner picked it up, as before ("capacity constraints").
  - **The .deb failed on Ubuntu 22.04, 24.04 and 26.04,** with "Depends: libfreetype6 but it is not installable". The package was not at fault: in those containers, `apt-get update` could not fetch Ubuntu's indexes (`Ign: … noble-updates InRelease`, and the same for the other suites) yet exited successfully, so apt did not know libfreetype6. The same package installed on both Debian releases, and on all five releases at `ad4f8af`.
  - **Changed:** the install step now retries downloads (`Acquire::Retries=5`), runs `apt-get update` again when an index is missing, and after three tries says in a warning that a refusal may be the archive's fault. The Poppler install in CI retries the same way.

### Comment colours, the status bar, and an independent viewer in CI (Milestones 2 and 3, 2026-12-01)
- **Comment colour** (decisions for review, Q22): a list beside Add Note… sets the colour of new highlights, underlines, strikethroughs and notes. Each named colour has a light shade for highlights and notes, so black text stays readable, and a dark one for the thin lines. Standard keeps each kind's usual colour.
  - **Found and fixed:** UI Automation reported the closed list's value as the colour record's debug text ("CommentColour { Name = Blue, … }"), which a screen reader would have read out. It now reports "Blue".
- **A status bar** along the bottom (Q23). Messages had been cut off at the end of the grown toolbar. They now have the window's width and are a polite live region, so screen readers announce confirmations such as "Highlighted text on page 1. Ctrl+Z undoes it." The page and zoom beside them are not announced. Before, the window's messages were not a live region at all: only the search bar's and the dialogs' were.
- **Change Colour** in the Comments tab gives a highlight, underline, strikethrough or note another of the named colours. The comment is redrawn from its own /QuadPoints or rectangle, so one written by another application, even without an appearance stream, is drawn too. Other kinds are refused; the button is unavailable for them.
- **The edit bar wraps** in a narrow window instead of cutting tools off.
- **An independent viewer, in CI** (Q24): the roadmap's gates ask for saved comments and edited details to be checked in an independent viewer. Two tests use Poppler, which shares no code with PDFium or qpdf:
  - `pdftoppm` renders a page with a highlight, a strikethrough and a note, and the test finds yellow under the still-dark heading, red across the struck line and blue where the note was put, none of which are there before.
  - `pdfinfo` reads the edited title, author, subject and keywords, and `pdfinfo -meta` the XMP, with the old XMP title gone.
  - CI installs Poppler on Ubuntu and sets `PDF_SUITE_REQUIRE_POPPLER`, so there the tests fail if Poppler is missing rather than skip. Elsewhere, as on this Windows machine, they skip. Checked: with the variable set and no Poppler, both fail.
- **Evidence (Windows):**
  - **2 new tests, and one extended:** a highlight and a note recoloured and redrawn, with their rectangles unchanged; another application's highlight with no appearance stream drawn in its new colour, and a square and a missing comment refused; recolouring through the worker.
  - **Through UI Automation:** the Comment colour list offered Standard, Yellow, Green, Blue, Pink and Red. Choosing Blue, then highlighting the heading, gave 564 light-blue pixels on it in a picture of the window, against 0 before and 0 yellow. Then Change Colour, Green, in the Comments tab said "Made the highlight on page 1 green. Ctrl+Z undoes it.", with 563 light-green pixels and no light blue left. The comments check ran again with the status bar: every step passed, with the page status shown beside each message. A screenshot showed the bar.
- **Not yet run:** the Poppler tests, until CI runs them after the next push.

### Fuzz tests, and a weekly audit
- **`FuzzTests`, using a fixed seed** so every run tries the same cases:
  - **The content-stream lexer:** 20,000 random inputs, biased towards its special characters. It never throws, and never returns more bytes than it was given.
  - **A round trip:** 5,000 random strings, written as literal and hex strings, come back exactly.
  - **300 mutated fixtures through a real worker:** each is opened, rendered, read for text, then rewritten with qpdf.
    - An open must end in a document or a `PdfOpenException`.
    - Errors on a page are allowed, because the view handles them.
    - Worker crashes are counted, not failed: they would be engine bugs, contained by the worker.
- **Weekly runs:** CI and the Package workflow also run every Monday, so NuGet's audit sees new advisories when nothing has changed. GitHub disables schedules in a repository with no activity for 60 days.

**Evidence (Windows):**
- **Mutated fixtures:** 204 of 300 opened and 96 were refused as damaged. One first page could not be drawn. qpdf rewrote 237 and refused 63.
- **No worker crashed.**
- **The fuzz tests take 2–4 s.**

### CI at `70680f1` (2026-11-06)
The CI workflow (run 42204462513) and the Package workflow (run 42204462613) passed on all three OSes, with the fuzz tests, hidden-layer filtering, tagged reading order, search and the network check.
- **Tests:** on Windows 84 passed, and the 3 explicit probes were skipped. On Linux and macOS 83 passed and 4 were skipped, adding the Windows-only print test. So every test added since `2357e4e` passed on all three OSes.
- **Runners:** `windows-2025-vs2026`, `macos-26-arm64` and `ubuntu-26.04`. `ubuntu-latest` has been Ubuntu 26.04 since S6, which the S6 table had wrong.
- **Fixtures:** all 10 were byte-identical across the OSes.
- **The fuzz test's counts are not visible in CI:**
  - It writes how many mutated files opened, were refused or crashed the worker to test output, which CI does not show for passing tests.
  - On Linux and macOS it is known that every open ended in a document or a clean refusal. It is not known whether a worker crashed there.
- **No network use:** passed its first run (see above).
- **Every package installed on a fresh runner and launched again** (window / first page sharp):

| Package | First launch | Warm (runs 2–3) |
|---|---|---|
| MSIX, Windows | 265 / 462 ms | 154–162 / 319–403 ms |
| DMG, macOS | 1,008 / 3,527 ms | 257–286 / 779–781 ms |
| .deb, bare `ubuntu:24.04` container | 117 / 188 ms | 75–86 / 163–174 ms |
| AppImage, Ubuntu 26.04 | 632 / 847 ms | 123–128 / 207–218 ms |

- **The AppImage's first launch** reached the window in 0.6 s, against 1.5–4.9 s in the four runs before (finding 48). Its first launches vary more than any other package's.
- **The DMG's first launch took 3.5 s to the first page, its slowest yet** (finding 52). The PRD's 3 s target is for the window, which took 1.0 s.

### Linux releases for the .deb (findings 53 and 54)
- **The glibc floor is measured from the files:**
  - `package-linux.ps1` reads every ELF file's version references (`.gnu.version_r`), which the dynamic loader checks before a program starts. It reads them directly, so packaging needs no binutils.
  - The newest glibc version needed becomes the package's `libc6 (>= …)` dependency. apt then refuses the package on an older system, instead of installing one that cannot start.
  - The newest libstdc++ and libgcc versions are reported, not declared: their package versions do not map simply onto symbol versions. The install jobs check them instead.
  - Each floor is a public annotation, with the files that set it.
- **The .deb is installed and launched on every release whose ICU it accepts:** bare `ubuntu:22.04`, `ubuntu:24.04`, `ubuntu:26.04`, `debian:12` and `debian:13` containers.
  - If apt refuses the package, the annotation gives apt's reason.
  - The network check stays on Ubuntu 24.04 only, because what it checks is the app, not the system.
- **ICU 78 is now accepted** (finding 54).
- **Evidence (Windows):** the reader was run on PDFium, Skia, HarfBuzz and qpdf's Linux libraries, from the NuGet cache and qpdf's pinned archive. For every file, it found the same newest versions as a plain search of the binary. The prebuilt libraries need:
  - glibc 2.34, set by the GnuTLS stack bundled with qpdf (`libgnutls`, `libp11-kit` and `libunistring`)
  - `GLIBCXX_3.4.29` and `CXXABI_1.3.9`, for qpdf

  So the prebuilt libraries fit Ubuntu 22.04 (glibc 2.35) and Debian 12 (glibc 2.36). The NativeAOT executables, linked on the runner, can be measured only in CI.
- **CI at `6d625fb`** (Package run 42209442962; CI run 42209443001 passed, with the same test counts as `70680f1`):
  - **The floor is glibc 2.38, set by `PdfSuite.App` alone.** The worker and every prebuilt library need less. The libstdc++ floor is `GLIBCXX_3.4.29`, from qpdf.
  - **Ubuntu 24.04 and 26.04 and Debian 13:** installed and launched. Ubuntu 26.04 installed `libicu78`, so finding 54 is fixed.
  - **Ubuntu 22.04 and Debian 12:** apt refused the package (`libc6 (>= 2.38)`, against 2.35 and 2.36). Before this change it would have installed and then failed to start, so finding 53 was real.
  - **So the Package workflow now fails** until it is decided whether the .deb supports those two releases. Supporting them means lowering the app's floor; dropping them means removing their ICU versions and install jobs.
  - **What needs 2.38** was not known yet, so the annotation was extended to name the symbols behind each floor.
    - The symbol names were checked on the prebuilt libraries. They give the expected functions: `__libc_single_threaded` at 2.32, `stat` at 2.33, the pthread and `dl` functions at 2.34.
- **CI at `b186887`** (Package run 42215059863; CI run 42215059896 passed): **one symbol sets the floor: `fmod`, in `PdfSuite.App`.**
  - glibc 2.38 gave `fmod` a new default version, so a program linked against glibc 2.38 or later needs it. The runner has glibc 2.43. The old version stays in every glibc.
  - The app probably calls it through the remainder operator on doubles, which NativeAOT compiles to a call to C's `fmod`. The worker does not use it.
  - **So the floor comes from where the app is linked, not from what it needs.** Linked against an older glibc, the app would need only what the bundled libraries need: glibc 2.34, which Ubuntu 22.04 and Debian 12 have.
  - It also means a newer runner image can raise the floor again. The annotation and the install jobs would now show it.
  - The results otherwise matched `6d625fb`: Ubuntu 24.04 and 26.04 and Debian 13 passed, and Ubuntu 22.04 and Debian 12 refused the package.
  - PowerShell 7 on the runner found the same libstdc++ and libgcc floors as Windows PowerShell 5.1 here, so the reader works the same in both.
  - **The AppImage's first launch** took 4.5 s to the window. That is over the PRD's 3 s target in three of its six runs (finding 48).
- **Decided 2026-11-06: keep Ubuntu 22.04 and Debian 12, by linking against an older glibc.**
  - The Package workflow's Linux NativeAOT build now runs in an Ubuntu 22.04 container (glibc 2.35), pinned by digest.
    - The runner's SDK and PowerShell are mounted at their own paths, and the build runs as the runner's user.
    - The job's other steps stay on the runner: the ReadyToRun comparison build, the smoke tests and the packaging.
  - **Why not GitHub's `ubuntu-22.04` runner instead:** GitHub keeps two generally available Ubuntu images. 24.04 and 26.04 both are, so 22.04 is likely to be retired next. A Docker Hub image stays available.
- **CI at `3ed4dc6`** (Package run 42255035086, second attempt; CI run 42255035328 passed): **the floor is glibc 2.34, and the .deb installs and launches on all five releases.**
  - The build container reported glibc `2.35-0ubuntu3.15`.
  - **The floor is glibc 2.34,** set by the bundled GnuTLS stack and now by both executables too. Every program linked against glibc 2.34 or later needs that version, for `__libc_start_main`. `fmod` no longer appears. The libstdc++ floor is unchanged: `GLIBCXX_3.4.29`, from qpdf.
  - **The .deb installed and launched in a bare container of every release it accepts,** with 55 MB on disk each time (window / first page sharp):

| Release | glibc | ICU | First launch | Warm (runs 2–3) |
|---|---|---|---|---|
| Ubuntu 22.04 | 2.35 | 70 | 67 / 142 ms | 62–64 / 138–140 ms |
| Debian 12 | 2.36 | 72 | 66 / 139 ms | 60–65 / 137–138 ms |
| Ubuntu 24.04 | 2.39 | 74 | 131 / 236 ms | 85–98 / 189 ms |
| Debian 13 | 2.41 | 76 | 109 / 200 ms | 79–93 / 168–178 ms |
| Ubuntu 26.04 | 2.43 | 78 | 97 / 186 ms | 69–76 / 142–149 ms |

  - **The network check** passed again on Ubuntu 24.04.
  - **The AppImage** launched on the Ubuntu 26.04 runner, reaching the window in 0.73 s on its first launch. That makes three of its seven runs over 3 s (finding 48). It now needs the same glibc as the .deb, but it is launched only on the runner, so older systems are not checked for it.
  - **Start times did not change noticeably.** The NativeAOT folder on the runner reached the first page in 151–157 ms, against 138–144 ms at `70680f1`, when it was linked on the runner.
  - **The cost is build time:**
    - The container step took 98 s: about 35 s to build the image (clang and its dependencies from Ubuntu's archive) and 63 s to publish.
    - The NativeAOT publish on the runner took 46–69 s in the three runs before.
    - **Caching the image was considered and not done** (2026-11-06). A cached image would still be downloaded and loaded: the clang and LLVM toolchain, several hundred MB by estimate, which takes a good part of the 30–35 s it saves. It would also keep an unpinned toolchain until the cache key changed, and add a cached image that release builds trust.
  - **Two small faults,** fixed at `3d36614`:
    - The publish script's size notice did not become an annotation, because `GITHUB_ACTIONS` was not passed into the container. The log has it: 54.9 MB in 15 files.
    - Reading the container's glibc version printed a harmless "broken pipe" message, because `head` closed the pipe while `docker run` was still writing.
  - **A macOS runner shortage blocked the Linux checks.**
    - In the first attempt, no macOS arm64 runner took the macOS package job, and GitHub cancelled it after 15 minutes.
    - Every install job needs the whole package matrix, so all of them were skipped, the Linux ones included.
    - Re-running the failed jobs passed.
    - **Split at `1744531`:** each OS's package is now its own job, calling a reusable workflow (`package-build.yml`) with its runner and runtime identifier. Each install job waits only for its own OS's package. The steps are unchanged.
    - **First run at `2a4214d`** (Package run 42285696842; CI run 42285696741 passed): every job passed.
      - Each install job started within 2–3 s of its own OS's package finishing. The MSIX job no longer waited for the Linux package, and the DMG job waited 2 minutes for a macOS runner without holding anything else up.
      - The rest matched `3d36614`: glibc 2.34, the .deb on all five releases, and the network check.
      - The AppImage's first launch took 1.6 s to the window, so three of its nine runs were over 3 s (finding 48).
- **CI at `3d36614`** (Package run 42263377962 and CI run 42263377931, both passed at the first attempt):
  - **Both fixes work.** The AOT size is an annotation (54.9 MB in 15 files), and the broken-pipe message is gone.
  - **The same floor,** glibc 2.34. The .deb installed and launched on all five releases again, each reaching the first page in 0.16–0.21 s on its first launch.
  - **The network check** passed again.
  - **The container step took 105 s,** 32 s of it building the image. The other OSes' NativeAOT publishes were slower too: 77–81 s, against 44–65 s in the run before.
  - **The AppImage's first launch** took 1.9 s to the window, so three of its eight runs were over 3 s (finding 48).
  - **The DMG's first launch** took 1.4 s to the window and 3.75 s to the first page, the slowest of both so far (finding 52).

### Findings
50. **NuGet's audit stopped the NativeAOT publish: the pinned runtime has a high-severity vulnerability.**
    - CVE-2026-111497 is an out-of-bounds write in .NET's Brotli decoder, published as an advisory on 2026-11-03. It affects .NET 10 before 10.0.14, which shipped with SDK 10.0.403 on 2026-10-25.
    - The pin is SDK 10.0.402, runtime 10.0.13.
    - **The audit caught it** because a publish restores the ILCompiler package, and NuGet audit warnings are errors.
    - **The CI build does not reach this audit,** because its locked restore has no runtime packages. So the next Package workflow run would fail, and every package built from the current pin ships the vulnerable runtime.
    - This is the monthly SDK bump that finding 14 asks for, made urgent.
    - **Fixed 2026-11-06:** the pin moved to SDK 10.0.403 (runtime 10.0.14), which also fixes CVE-2026-70197, CVE-2026-102870 and CVE-2026-114148.
      - Only `Microsoft.NET.ILLink.Tasks` changed in the lock files.
      - The audit then passed, and so did the NativeAOT publish, all 71 tests, and the smoke test.
      - Local launch times were slower than in S6 (0.26–0.40 s to the window, warm), on a busy machine waiting for a restart after the install. The Package workflow on clean runners is the comparison.
51. **The fuzzer found damaged documents that could have crashed the app at open.**
    - **What happens:** for 23 of the 300 mutated fixtures, PDFium loaded the file but could not read a page's size.
    - **The bug:** the worker threw a generic error, which reached the app as a `WorkerException`. The app's open handler did not catch that type, so the exception would have escaped an async event handler.
    - **Fixed:**
      - The worker now reports such a document as damaged (`Format`), which the app already explains.
      - The app also treats any worker error at open as a file it could not use.
    - **The test guards it:** with the worker fix removed, the fuzz test fails on this case.
    - **Open design question:** other viewers show the pages they can read. Refusing the whole document is the safe choice for now. Showing readable pages is a UX decision for the reader milestones.
52. **Start times on macOS rose over five Package runs, while Windows and Linux held steady. Mostly runner variation.**
    - Window / first page sharp, in ms, on `macos-26-arm64` runners:

    | Commit | DMG, first launch | DMG, warm | NativeAOT folder, warm | ReadyToRun folder, warm |
    |---|---|---|---|---|
    | `81ab077` (S6) | 285 / 1,054 | 109–117 / 286–339 | 151–155 / 409–417 | 318–341 / 724–833 |
    | `63e874f` (S6) | 617 / 2,418 | 158–179 / 475–482 | 151–152 / 400–473 | 317–350 / 693–761 |
    | `97cefbe` | 631 / 2,759 | 179–283 / 442–662 | 230–278 / 564–666 | 532–566 / 1,069–1,183 |
    | `2357e4e` | 739 / 2,909 | 283–383 / 735–814 | 166–171 / 470–485 | 473–731 / 984–1,361 |
    | `70680f1` | 1,008 / 3,527 | 257–286 / 779–781 | 276–336 / 1,855–2,017 | 479–727 / 1,136–1,381 |
    | `6d625fb` (same app code) | 859 / 2,782 | 249–296 / 640–737 | 279–384 / 995–1,258 | 482–1,092 / 1,082–1,809 |
    | `b186887` (same app code) | 1,048 / 3,271 | 206–263 / 574–691 | 135–144 / 345–376 | 334–359 / 671–753 |
    | `3ed4dc6` (same app code) | 1,026 / 3,538 | 402–491 / 1,107–1,743 | 167–182 / 467–471 | 296–332 / 627–749 |
    | `3d36614` (same app code) | 1,442 / 3,754 | 271–275 / 656–764 | 234–332 / 671–760 | 394–607 / 912–1,141 |
    | `2a4214d` (same app code) | 990 / 4,070 | 348–424 / 1,019–1,097 | 434–687 / 1,277–1,440 | 1,778–1,891 / 3,340–4,131 |
    | `42afa16` (search added) | 999 / 3,624 | 387–884 / 795–2,418 | 459–584 / 1,287–1,334 | 732–970 / 2,013–2,258 |

    - **On the other OSes, nothing moved.** At `70680f1`, the NativeAOT folder's warm launches reached the first page in 191–211 ms on Windows and 138–144 ms on Linux, against 196–199 ms and 184–185 ms in S6.
    - **Evidence against a cause in this push:**
      - The only macOS-specific code since S6 is the app's watch on the worker's memory (`2357e4e`), which reads one counter every 250 ms.
      - The NativeAOT folder was four times slower than at `2357e4e`. Yet the DMG holding the same files, launched on another fresh runner, was no slower than at `2357e4e` (779–781 ms against 735–814 ms, warm).
      - The runner image versions do not line up with the times. The slowest folder launches ran on image 20261021.618, the same image as S6's fastest.
      - `6d625fb` changed only Linux packaging, so it rebuilt the same app. Its warm folder launches took 1.0–1.3 s, against 1.9–2.0 s at `70680f1`, and the DMG's first launch took 2.8 s, against 3.5 s. Runner variation alone is that large.
    - **Mostly settled at `b186887`,** a third build of the same app code. Its warm folder launches reached the first page in 0.35–0.38 s, as fast as in S6.
      - So identical code took 0.35, 1.0–1.3 and 1.9–2.0 s warm on these runners: the folder slowdown was the runners, not the code.
      - `3ed4dc6`, a fourth build of the same app code, turned it around: the folder was close to S6 again, while the installed DMG's warm launches were the slowest yet, at 1.1–1.7 s.
    - **The DMG's first launch** reached the first page in 2.6–4.1 s in the twelve runs since S6, the A/B re-runs below included, against 1.05–2.4 s in S6. Its window took 0.6–1.4 s, within the PRD's 3 s target.
    - **A/B re-runs (2026-11-06)** of the Package runs at `97cefbe` (run 42162820338) and `3d36614` (run 42263377962), alternately, twice each:

    | Order | Commit | DMG, first launch | DMG, warm | NativeAOT folder, first run | NativeAOT folder, warm |
    |---|---|---|---|---|---|
    | 1 | `97cefbe` | 1,359 / 4,133 | 369–373 / 944–1,086 | 811 / 3,153 | 281–550 / 895–1,124 |
    | 2 | `3d36614` | 1,074 / 3,690 | 207–324 / 613–785 | 355 / 776 | 168–256 / 466–573 |
    | 3 | `97cefbe` | 785 / 2,634 | 222–234 / 544–727 | 628 / 3,278 | 395–701 / 979–1,418 |
    | 4 | `3d36614` | 920 / 3,680 | 267–398 / 721–941 | 422 / 835 | 154–158 / 407–429 |

      - **No regression since `97cefbe`.** Over three runs each, its DMG first launches reached the first page in 2.6–4.1 s, and `3d36614`'s in 3.7–3.75 s.
        - One commit's first launches spread over 1.5 s. So a single run per commit could never have shown a smaller change.
      - **The published folders were slower at `97cefbe`, in both re-runs:** 3.2–3.3 s to the first page on the first run, against 0.8 s. Its ReadyToRun folder was slower too.
        - The installed DMG holds the same files and showed no such gap, on fresh runners. Nor did `97cefbe`'s original run (564–666 ms warm).
        - So it is probably not the app's code. The macOS build steps on those runners were not slower either, so this comparison does not explain it.
        - **Confirmed at `2a4214d`,** the same app code as `3d36614`: its folder took 2.5 s to the first page on the first run, and its ReadyToRun folder 13.3 s. So slow folder launches happen at the latest code too. They come from the package job's runner, not from `97cefbe`.
    - **Still unexplained: the rise since S6.** Either the runner images drifted, or the cost came in between S6 and `97cefbe`, with the worker operations of `ba0966e` or the SDK bump to 10.0.403.
      - S6's commits cannot be rebuilt as they are: their pinned runtime now fails NuGet's audit (finding 50).
      - S6's app code could be rebuilt with SDK 10.0.403 on a throwaway branch, which would separate the two.
      - A Mac to measure on would settle it.
53. **The .deb accepts older distributions than CI checks, and may not start on them.**
    - Its dependencies accept ICU from Ubuntu 22.04 (`libicu70`) and Debian 12 (`libicu72`), and any version of `libc6`.
    - The NativeAOT executables are linked on the runner, which is Ubuntu 26.04. They can need a newer glibc than the systems the package accepts.
    - They do run on Ubuntu 24.04 (glibc 2.39), where the install job runs. Nothing has been measured below that.
    - If the files need a newer glibc than a system has, apt installs the package and it then fails to start.
    - **Confirmed** at `6d625fb`: the app needs glibc 2.38, above Ubuntu 22.04's 2.35 and Debian 12's 2.36. The floor is now declared, so apt refuses the package there instead of installing one that cannot start (see "Linux releases for the .deb").
    - **The cause** (`b186887`): one function, `fmod`, which the runner's glibc 2.43 binds to its 2.38 version at link time.
    - **Decided 2026-11-06: link against an older glibc**, so both releases stay supported. The options were:
      - **Stop accepting them:** remove `libicu70` and `libicu72` and their install jobs. No cost now, and the .deb supports Ubuntu 24.04 and Debian 13 onwards.
      - **Link against an older glibc:** publish the Linux build in a pinned older image, or with a sysroot, as .NET's own builds do. The floor drops to the bundled libraries' 2.34. It stops depending on the runner image, and the AppImage, whose point is to run on many systems, reaches older ones too. It changes the Linux packaging job, and is an ADR-0005 decision.
      - **Pin `fmod` to its old version** with a linker wrapper: a few lines of C. A stopgap, which the floor annotation would show failing as soon as another function moves.
    - Which distributions to support is a product decision. The PRD asks for the major ones, with a support matrix.
    - **Fixed and verified at `3ed4dc6`:** linked in an Ubuntu 22.04 container, the app needs glibc 2.34, and the .deb installs and launches on Ubuntu 22.04 and Debian 12 (see "Linux releases for the .deb").
54. **The .deb could not be installed on Ubuntu 26.04, the current LTS.**
    - Ubuntu 26.04 ships only ICU 78 (`libicu78`), and the package accepted ICU 70, 72, 74 or 76, so apt would have refused it.
    - From the package lists on packages.ubuntu.com and packages.debian.org (2026-11-06). Debian 13 has `libicu76`, so it was not affected.
    - **Nothing caught it.** The install job ran in an Ubuntu 24.04 container. The AppImage ran on Ubuntu 26.04, but it declares no dependencies.
    - **The fix:** `libicu78` is now accepted. The NativeAOT app already runs with ICU 78: the packaging job's smoke tests run on the Ubuntu 26.04 runner.
    - **Keeping it fixed:** a hand-written ICU list goes stale with each release. So the install jobs now cover every release whose ICU the package accepts, and a comment in `package-linux.ps1` ties the two lists together.
55. **Avalonia's tree items do not offer UI Automation's expand and collapse pattern** (Avalonia 12.1.4, Windows).
    - Asking an outline entry for it fails with "Unsupported Pattern".
    - So assistive technology cannot expand an entry or learn whether it is expanded through the pattern. Keyboard users can still expand with the arrow keys; not checked with a screen reader.
    - **Mitigation:** the outline's top level is expanded by default, so second-level entries are reachable at once.
    - **To do:** report it upstream, and check NVDA's behaviour with the outline in the S2 screen-reader session.
56. **Replacing an Avalonia list's items kept an old entry alive** (Avalonia 12.1.4, Windows).
    - After the Comments list's items were replaced with the next version's, UI Automation still listed the old first entry beside its replacement, at the same place on screen and still selected. Selecting any other entry then did nothing.
    - It happened whether the items were records, which compare by value, or plain objects; so it is not about equality.
    - A screen-reader user would hear the comment twice, and could not choose another after an edit.
    - **Workaround:** the Comments tab builds a new list for each version, and puts keyboard focus back on the selected entry. The probe then showed exactly the new entries, and selection worked.
    - The Pages list replaces its items the same way, and showed no stale entry in its checks. **To do:** find the cause, report it upstream, and check the Pages list with a screen reader.
57. **Text positions ignored the page's rotation and crop box.**
    - The engine adapter turned PDF coordinates into the view's by flipping the page's height alone. On a page with /Rotate, or a crop box away from the origin, the selection, search matches, reading lines, and the text redaction looks under an area were in the wrong place. A page turned with Rotate Right was enough.
    - **The fix:** `PageGeometry` converts with the page's box and rotation, read from PDFium, everywhere the adapter reports a position. Annotations use its inverse to go back to PDF space.
    - **Tested:** on pages turned 1 to 3 quarter turns, each character is where the turned page shows it; a match and a reading line on a turned page are taller than wide; a cropped page measures from its crop box.
    - **Still open:** an outline entry's position on such a page. Reading a page's rotation means loading the page, too slow for an outline of thousands of entries; such an entry still goes to the right page.
    - PDFium also orders a turned page's lines differently, so reading order there can differ from the upright page's.
58. **PDFium's widths for Helvetica can differ by system** (PDFium in pdfium-binaries, Windows and Ubuntu).
    - `FPDFFont_GetGlyphWidth` on the standard font Helvetica gave the euro sign 556 on Windows and 667 on Ubuntu. Every other width checked (i, W, space, a, A, and the "WWWW" Poppler measures) agreed. PDFium likely draws the standard fonts with a system font where one fits, and its built-in font otherwise.
    - **Why it does no harm:** text boxes and stamps write the widths they were laid out with into the font's /Widths, so every viewer spaces the text as laid out, whichever system made the file. A text box made on Linux may wrap a line with € a little earlier than one made on Windows.
    - **To do:** if text must lay out the same everywhere, ship Helvetica-compatible widths with the app instead of reading them, from a source whose licence allows it.
59. **PDFium gives a destination for links and outline entries that point into another file** (PDFium in pdfium-binaries).
    - `FPDFLink_GetDest` and `FPDFBookmark_GetDest` fall back to the action's destination when there is no /Dest. For a go-to-remote action that is a page number in the *other* file, which `FPDFDest_GetDestPageIndex` then reads as a page of this one.
    - **Effect before the fix:** an outline entry pointing to page 2 of another file went to page 2 of the document open; links would have done the same.
    - **The fix:** the action decides. Only a go-to action's destination, or for an entry or link without an action its own /Dest, is used; any other action goes nowhere here.
    - **Tested:** a link with a go-to-remote action is read as not followed; an outline entry with one has no page.
60. **The status bar kept the width of its first text** (Avalonia 12.1.4, Windows).
    - After a document opened, the status bar showed "simple-text.pdf Pag": the text was measured anew (244 pixels wanted) but its row, a DockPanel, kept laying it out 124 pixels wide, the width of "No document open.". It was right again only after a later change, such as an edit.
    - **Workaround:** when the status text changes, its row is asked to measure again. Measured afterwards: 220 pixels, the whole text.
    - **To do:** reduce it to a small case, and report it upstream.
61. **PDFium draws comments ignoring their opacity** (PDFium in pdfium-binaries, Windows).
    - A rectangle comment with /CA 0.5 was drawn solid red (209, 26, 26) by PDFium. The standard says /CA applies to everything the annotation draws (ISO 32000-2 Table 166).
    - Flattened, the same rectangle is drawn half see-through, as the standard says, so it looks lighter in this app after flattening than before.
    - **To do:** check other viewers, and report it upstream if it is not already known. Comments this app writes have no /CA, so only other applications' see-through comments are affected.
62. **PDFium's page rewriting drops character and word spacing** (PDFium in pdfium-binaries, chromium/8111, Windows).
    - `FPDFPage_GenerateContent` writes each text object with its matrix, font and `TJ` kerning, folding horizontal scaling and rise into `Tm`, but writes no `Tc` or `Tw`. On a page that uses them, regenerating moved every character of every line, the furthest by 48 points.
    - **Effect here:** Find and Replace (Q58) does not regenerate pages. It rewrites only the operators that change, and checks the result with PDFium.
    - **To do:** check whether this is known upstream, and report it with the probe's page if not.
63. **PDFium's page rendering never draws form fields** (PDFium in pdfium-binaries, chromium/8111).
    - `FPDF_RenderPageBitmap` with `FPDF_ANNOT` draws annotations but skips widgets: its code passes `bShowWidget = false`, leaving widgets to the form layer, `FPDF_FFLDraw`, which needs a form environment. `FPDF_RenderPage` on a printer does the same.
    - **Effect before the fix:** every form field fiypdf showed or printed was blank, filled in or not.
    - **The fix (Q59):** a form environment for each document with a form, `FPDF_FFLDraw` after each render, and printing from a copy flattened after its fields were given appearances.
64. **PowerShell shifts a [byte] as a byte** (Windows PowerShell 5.1 and PowerShell 7).
    - `($c.R -shl 16)` with `$c.R` a [byte] gives 0 for every value: the result keeps the operand's type. The contrast-theme check built colours this way, so it never saw the theme's window colour and failed for every run since it was added.
    - **The fix:** `[int]$c.R -shl 16`. Fiypdf itself needed no change.

