# fiypdf

A free, open-source, cross-platform desktop PDF application for Windows, macOS, and Linux. It aims to be trustworthy first: verified redaction, honest signature status, offline by default, and an accessible reader. See `docs/01-PRD-AND-ARCHITECTURE.md`.

> **Status: technical spike, finished; decisions pending.** Nothing here is a usable application yet. The go/no-go spike in `docs/06-SPIKE-PLAN.md` has run. Its results and go/no-go outcomes are in `docs/research/spike-results.md`, and the decisions it proposes are in `docs/adr/`, waiting for review.
>
> The product is named **fiypdf**, always in lowercase (decisions for review, Q46). The C# projects keep their `PdfSuite` names.

## Install a preview (Windows)

Preview builds are published as GitHub pre-releases. Download `fiypdf-setup-<version>-x64.exe` and run it: it installs for you only, with no administrator prompt. It is not signed yet, so Windows shows "Windows protected your PC"; choose More info, then Run anyway. `fiypdf-win-x64-portable.zip` runs without installing. Every push to `main` also builds both, as artifacts of the Package workflow. See `docs/fiypdf-plan.md`, section 4.

## Build and test

Prerequisites: exactly the .NET SDK version pinned in `global.json` (`rollForward: disable`).

The SDK adds some packages itself, such as `Microsoft.NET.ILLink.Tasks`, at its own version. Those versions are recorded in the lock files, so any other SDK, even a newer patch, fails the locked restore. To move to a new SDK:
1. Install it.
2. Update `global.json`.
3. Run `dotnet restore PdfSuite.slnx --force-evaluate`.
4. Commit `global.json` and the lock files together.

Opt out of .NET SDK telemetry in your shell first. The repository itself disables the Avalonia build telemetry and the test-platform telemetry (see `docs/licensing/dependency-inventory.md` §3).

```bash
export DOTNET_CLI_TELEMETRY_OPTOUT=1
```

On Windows PowerShell, use `$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'` instead.

Fetch qpdf's native library once per machine. The script downloads the pinned official release and checks its SHA-256:

```bash
pwsh tools/qpdf/fetch-qpdf.ps1
```

Then:

```bash
dotnet build PdfSuite.slnx
dotnet test --solution PdfSuite.slnx
dotnet run --project tools/PdfSuite.FixtureGenerator
dotnet run --project src/PdfSuite.Pdf.Worker -- --self-test fixtures/generated/large-2000-pages.pdf
dotnet run --project src/PdfSuite.App
```

The fixture generator writes synthetic test PDFs and `manifest.json` to `fixtures/generated/`, which is not committed. Output is byte-for-byte reproducible on one OS; PDFium's output differs between OSes (spike results, finding 8).

Every command is in the menu bar (File, Edit, View, Annotate, Pages, Protect, Help; Alt opens it on Windows), and the most-used ones are also on the command bar, in four tool sets: Home, Comment, Organize and Protect. Each document opens in its own tab (Ctrl+Tab and Ctrl+Shift+Tab switch between them, Ctrl+W closes one). With no document open, the window offers Open PDF… and the recent documents. Edit, Preferences… sets your name on new comments (none by default), whether Open Recent remembers documents, and the zoom documents open at. Edit, **Edit Text…** (Ctrl+E) changes the selected text in place, and Edit, **Replace…** (Ctrl+H) replaces a word or phrase once or everywhere, in the document's own font where it has the letters, with the rest of the line moving to fit (Undo takes it back). Help, Keyboard Shortcuts lists every shortcut, and Help, About shows the version and the licences. The app opens a PDF given on the command line or through **Open PDF…** (Ctrl+O) or **Open Recent**, which remembers the last 10 documents on this device. On macOS, the shortcuts below use Cmd instead of Ctrl. Scroll with the wheel or Space, and zoom with Ctrl + wheel or Ctrl + plus/minus. View, Page Layout shows one page at a time, two side by side, or two after a cover page; View, **Full Screen** (F11) presents one page at a time, the arrow keys moving between pages and Escape leaving. The right of the command bar goes to the previous, next or a typed page (Ctrl+G), and zooms, with a menu of Fit Width (Ctrl+2), Fit Page (Ctrl+0), Actual Size (Ctrl+1) and set percentages. ↓/↑ move a reading highlight line by line, PageDown/PageUp move by page, and Ctrl+Home/End jump to the first or last page. Screen readers announce each line (spike S2). **Find** or Ctrl+F opens the find box over the page: Enter or F3 finds the next match, Shift+Enter or Shift+F3 the previous one, and Escape closes it, leaving the reading position on the match's line. Drag to select text, double-click a word, or press Ctrl+A for the page in view; Ctrl+C or the context menu copies it, where the document allows copying. **Document Properties** or Ctrl+D shows what the document says about itself, and **Edit Details…** there changes its title, author, subject and keywords. **Close Document** or Ctrl+W closes it. **Rotate Left**, **Rotate Right** and **Delete Page** change the page in view, **Undo** and **Redo** (Ctrl+Z, Ctrl+Y) step through the changes, and **Save a Copy…** (Ctrl+Shift+S) writes them to a new file; the original is not touched until you save. The rail at the left opens the Pages, Outline, Comments, Attachments and Signatures panels; choosing a thumbnail or an outline entry goes to that page. In the Pages panel, select pages (Ctrl, Shift) to rotate (Rotate Left, Rotate Right), delete, move (Move Up, Move Down), copy (Duplicate) or save them as a new file (Extract…), or insert a blank page (Insert Blank Page) or another PDF's pages (Insert…) after them. Pages, **Add Page Numbers…**, **Header & Footer…** and **Watermark…** add text to every page, and **Create PDF from Images…** makes a PDF of photos or scans (opening an image does the same); drop PDFs or images on the Pages panel to insert them. **Merge PDFs…** combines files into a new one, and Pages, **Split PDF…** divides the document into new files every so many pages or at each top-level bookmark. File, **Export Pages as Images…** saves pages as PNG images. **Highlight**, **Underline** and **Strikethrough** mark the selected text, or the line being read with the arrow keys, **Add Note…** adds a note, and **Draw** draws a rectangle or an ellipse (round the selected text or the line being read, or on the page) or freehand, or adds a text box or a stamp; the Comments panel lists every comment, goes to it, and edits, moves or deletes it, all with Undo; on the page, drag a note, shape, text box or stamp to move it, and drag the handles of a chosen shape, drawing, text box or stamp to resize it (or use Resize… in the Comments panel). Annotate, **Flatten Comments…** makes them part of the pages. Protect, **Sign…** places a signature you draw or type (not a digital signature), and the **Form** panel (Protect, Fill In Form…) fills in a PDF form: click a field on the page or use the panel, with Undo; form scripts never run. Links in a document work: a click (or Enter on a line being read) goes to the page it names, and a link to a website or email address opens only after you confirm the full address; links to files or programs are never followed. A document holding scripts, attached files or other content that never runs here says so in a bar under the tabs, with Details…; Protect, **Attachments…** opens the panel listing attached files, which saves one (never opening it), attaches files from your device and removes one; Protect, **Signatures…** opens the panel that says whether each signature is intact (trust in the signer is not checked); Protect, **Mark for Redaction** marks text, areas or search results, and **Apply Redactions…** removes what is under them for good, checking the file afterwards. Protect, **Remove Hidden Information…** removes details, attached files, comments or scripts before you share a document. A password-protected document asks for its password. **Print…** or Ctrl+P opens fiypdf's Print window, with a preview of each sheet; printing is Windows-only for now (S3). Every document is parsed in a separate worker process. To rerun the S1 measurements (the window must stay visible):

```bash
dotnet run --project src/PdfSuite.App -c Release -- fixtures/generated/large-2000-pages.pdf --benchmark --kill-worker
```

Options: `--tile 256|512`, `--software`, `--out results.json`. Results go to `artifacts/benchmarks/`.

### Packages (spike S6)

`tools/package/` builds installable packages from a NativeAOT publish. Each packaging script runs on its own OS:

```bash
pwsh tools/package/publish.ps1 -Rid win-x64
pwsh tools/package/package-windows.ps1 -Layout artifacts/package/win-x64-aot/app -Output artifacts/package/fiypdf-win-x64.msix
pwsh tools/package/package-installer.ps1 -Layout artifacts/package/win-x64-aot/app -OutputDirectory artifacts/package
pwsh tools/package/package-macos.ps1 -Layout artifacts/package/osx-arm64-aot/app -Output artifacts/package/fiypdf-osx-arm64.dmg
pwsh tools/package/package-linux.ps1 -Layout artifacts/package/linux-x64-aot/app -OutputDirectory artifacts/package
```

- **Toolchain:** NativeAOT needs the platform's C and C++ toolchain: Visual Studio's C++ build tools on Windows, Xcode's command-line tools on macOS, and `clang` and `zlib1g-dev` on Linux.
- **Comparison build:** `publish.ps1 -Mode r2r` makes a self-contained ReadyToRun build, which is only used to compare size and startup.
- **Installer:** `package-installer.ps1` builds `fiypdf-setup-<version>-x64.exe` with Inno Setup 6 (`tools/package/fiypdf.iss`), for the current user, with no administrator prompt (Q47).
- **Icons:** `assets/brand` holds the fiypdf mark, drawn by `tools/brand/make-icons.ps1` (Q48).
- **Signing:** the installer is not signed. The MSIX is signed with a throwaway test certificate. The DMG is signed ad hoc and not notarised. So neither installs as a trusted app on an ordinary machine.
- **Smoke test:** `--smoke-test` (with `--out results.json`) opens the file, waits for the first page, and asks the worker for qpdf's version. It exits with 0 only if both work. `tools/package/smoke-test.ps1` (Windows) and `smoke-test.sh` (macOS, Linux) run it several times and report startup times.
- **CI:** the Package workflow builds all of this, then installs each package on a fresh runner and launches it. The installer is also installed over itself and uninstalled (`tools/package/installer-check.ps1`), and a tag such as `v0.1.0-preview.1` publishes a pre-release.

## Layout

| Path | Contents |
|---|---|
| `src/PdfSuite.Pdf.Abstractions` | Engine-neutral interfaces used by the application layers |
| `src/PdfSuite.Pdf.Pdfium` | PDFium bindings, the engine adapter, and an authoring API |
| `src/PdfSuite.Pdf.Qpdf` | qpdf bindings: AES-256 encryption, metadata, full rewrites (spike S4), object-level editing, page operations and comments |
| `src/PdfSuite.Pdf.Redaction` | Redaction by rebuilding the document, and an independent verifier (spike S5) |
| `src/PdfSuite.Pdf.Remote` | The app-to-worker protocol, worker client, crash-restarting document session, and Windows Job Object |
| `src/PdfSuite.Pdf.Worker` | The out-of-process engine host (`--serve`), plus `--self-test` for CI. It parses documents with PDFium and qpdf, and runs redaction and qpdf operations |
| `src/PdfSuite.App` | The Avalonia desktop shell: tiled document view and S1 benchmark |
| `tools/PdfSuite.FixtureGenerator` | Synthetic, legally distributable test documents |
| `tools/package` | NativeAOT publish, MSIX, DMG, AppImage and .deb packaging, and the launch smoke test (spike S6) |
| `tests/PdfSuite.Spike.Tests` | Spike tests |
| `docs/` | PRD, roadmap, agent playbook, UI copy, checklists, spike plan, feature matrix, ADRs, research, licensing |

## What works today

`docs/07-FEATURE-MATRIX.md` lists every planned capability, its target release, and its status today, including what does not work yet.

## Contributing and security

`CONTRIBUTING.md` describes how contributions work: Apache-2.0, signed off under the Developer Certificate of Origin. Outside contributions open once the maintainer publishes the conduct contact (`CODE_OF_CONDUCT.md`).

Report security problems privately, as `SECURITY.md` describes, never in a public issue.

## Licence

The project's own code is licensed under the [Apache License 2.0](LICENSE) (adopted 2026-11-11; ADR-0004). Third-party components keep their own licences; their notices are in `THIRD-PARTY-NOTICES.txt` (the Windows package), summarised in `NOTICE`, and recorded in `docs/licensing/dependency-inventory.md`. Test documents and other assets carry their own terms too (engineering checklists §1).

## AI-assisted development

See `AI-USAGE.md`.
