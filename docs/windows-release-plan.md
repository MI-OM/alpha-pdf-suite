# Windows first: the plan to a Windows release

**Written:** 2026-12-01.
**Decision Q25 (the maintainer's):** "prioritise Windows distribution first, and later Mac and Linux if development will be faster". The agent reads it as follows:
- Windows is the first release target.
- macOS and Linux keep compiling, and their tests keep running, so the code stays portable.
- Their packaging, printing and platform work waits until Windows has shipped.

## What changes now

- **CI** (decisions for review, Q25):
  - **On every push:** tests run on Windows and Ubuntu, and the Windows package is built, installed and launched. Ubuntu is quick, and it runs the Poppler independent-viewer checks.
  - **Weekly and on request:** the macOS tests, and the macOS and Linux packages and their install checks.
  - **Why:** macOS runner shortages and Ubuntu archive outages held up four of the last five pushes, and the Linux packages took up to 11 minutes a push.
- **Order of work:** Windows release blockers come first, then the v1 features a Windows alpha needs. macOS and Linux printing, the DMG's notarisation and the Linux packages' LGPL work move after a Windows release.
- **Licensing gets simpler for Windows.** qpdf's Windows build links OpenSSL 3 statically, under Apache-2.0, and bundles no LGPL code. So the LGPL source-offer work, which the Linux packages need, is not a Windows blocker (dependency inventory §1).

## The target: a Windows alpha

PRD §13 defines the alpha as a "stable reader, search, annotations, page operations, printing, automated tests". On Windows each of these now exists, as a prototype:
- printing through the Windows dialog;
- search;
- comments;
- every page operation;
- 182 automated tests.

What stands between that and a release is mostly not code.

## What a Windows alpha needs

| # | Item | Why | Who | State |
|---|---|---|---|---|
| 1 | **Product name** | "Alpha PDF Suite" was a working name, and "AlphaPDF" is taken (copy rules §1). The name goes into the MSIX identity, the Store listing and the About screen | Maintainer: trademark searches (USPTO, EUIPO, WIPO), domain | **Chosen 2026-12-01: fiypdf**, and used throughout (Q46). The trademark and domain searches are still open |
| 2 | **Microsoft Partner Center account** | Needed to reserve the name and publish in the Microsoft Store, which signs Store packages itself (Q5) | Maintainer, under their own identity | Open |
| 3 | **Signing for direct downloads** | Unsigned or test-signed packages are blocked or warned about by Windows SmartScreen | Maintainer: apply to SignPath Foundation (free for open source), or choose another certificate (Q5) | Open |
| 4 | **Third-party notices in the package** | Licence compliance: PDFium and its bundled libraries, qpdf and OpenSSL, Avalonia, SkiaSharp and HarfBuzz, the .NET runtime, the MSVC runtime | Agent, with the maintainer's approval of the downloads (2026-12-01) | **Done 2026-12-01:** `THIRD-PARTY-NOTICES.txt`, 24 components, built from `docs/licensing/notices` and checked by CI; About opens it. Needs a reviewer, as every licence row does. Before: **On disk already:** the .NET runtime's and NativeAOT's notices (their NuGet packages), SkiaSharp's and HarfBuzzSharp's licences and notices, ANGLE's licence, and the MIT copyright lines of Avalonia and MicroCom (package metadata). **Must be downloaded:** PDFium's licence and its bundled libraries' (Chromium's `chromium/8111` source and the repositories it pins); qpdf's own licence and notice and OpenSSL 3's licence, which the qpdf Windows release does not include. The project will not write licence texts from memory: exact copyright lines matter |
| 5 | **About screen** (copy rules §15) | Version, build, licence, and the way to the notices | Agent | **Built 2026-12-01:** Help, About shows the version and build, the licence, the engines' versions, and buttons for the licence, the notices, the source, the security policy and bug reports. LICENSE and NOTICE ship beside the app. The full notices wait on item 4 |
| 6 | **The package registers as a PDF handler** | So "Open with" lists the app, and the reader can choose it as their default. Windows does not let an app make itself the default | Agent | **Built and verified 2026-12-01.** CI confirms the installed package registers .pdf, and opens a PDF through the package's registered class, as "Open with" does: the app started with that PDF (passed at `e598319`; required from then on) |
| 7 | **Windows file details** | Name, version and copyright in the executables' properties | Agent | **Built 2026-12-01.** Checked on the local build; CI checks them on the NativeAOT executables |
| 8 | **A portable ZIP for testers** | Runs without installing, until signing exists. SmartScreen will warn, as it does for any unsigned download | Agent | **Built 2026-12-01.** CI builds it, and launches the app from it on a fresh runner |
| 9 | **A network check on Windows, on every push** | The PRD's "no network use while reading" was checked only on Linux, now weekly | Agent | **Built and passing since 2026-12-01** (`tools/package/network-check.ps1`): on the CI runner after installing the MSIX, Windows Filtering Platform auditing records every connection while the installed app reads 2,000 pages; the app and its worker must have none, and a control connection must be recorded. At `e598319`: none, with the control recorded |
| 10 | **A privacy statement** | The Store asks for one. The app collects nothing, and the statement should say so plainly | Agent drafts; maintainer publishes it at a URL they control | **Drafted 2026-12-01** (`docs/PRIVACY.md`), each claim tied to the code or check that supports it. Needs review, a contact, and a web address |
| 11 | **Icons** | The package had placeholder icons drawn by the build script | Agent drew an original mark, approved with the plan (A2) | **Built 2026-12-01** (Q48): the programs, window, MSIX, Linux and macOS packages and the installer use it |
| 12 | **Windows App Certification Kit** | The Store runs it; failures are cheaper to find first | Agent, with the Windows SDK | **Running in CI since 2026-12-01.** At `d46fdcd`: overall PASS, 23 tests passed and 1 failed, "Blocked executables", which desktop apps may fail. It names the app's use of CreateProcess (starting its own document engine, which the security design requires) and ShellExecuteEx (opening a link or file the reader chooses), and text in PDFium's and ANGLE's libraries. To be explained in the Store submission's notes if asked |
| 13 | **Narrator and NVDA check** | ADR-0001's condition, and the Milestone 2 gate | Maintainer, or a tester who uses a screen reader | Open |
| 14 | **A real printer** | Printing is verified with Microsoft Print to PDF only (S3) | Maintainer | Open |
| 15 | **Human review** of the agent's changes | PRD §12 | Maintainer, or another reviewer | Open |

## Features before a Windows alpha

The alpha's own list is met in prototype. Of the remaining v1 work, these matter most to a first Windows release, in this order:
1. **A menu bar** (File, Edit, View, Document, Annotate, Help; copy rules §3). Windows users expect Alt-key menus, and the toolbar has grown to three rows. **Built 2026-12-01,** with the toolbar slimmed to two rows, a start screen with the recent documents, and Help, Keyboard Shortcuts (Q26).
2. **Tabs** for several documents (Milestone 2). **Built 2026-12-01** (Q30).
3. **Split PDF** (built 2026-12-01, Q28) and **export pages as images** (built 2026-12-01, Q29) (Milestone 3).
4. **Drawing, shapes, text boxes and stamps** (Milestone 2). **Rectangles, ellipses and freehand drawing built 2026-12-01** (Q32); **text boxes built 2026-12-01** (Q33), for Western European text until fonts can be embedded; **stamps built 2026-12-01** (Q34). The item is built.
5. **Settings**, including the author name for comments, which is left out until a reader chooses one (Q16). **Built 2026-12-01** as Preferences (Q31).

Forms, OCR, redaction in the app, signatures and the command line stay in their milestones (4 and 5), as the roadmap orders them.

## After a Windows release

- **macOS:** printing through CUPS; Developer ID signing and notarisation (the Apple Developer Program, Q5); the DMG back on every push.
- **Linux:** printing through the desktop's print portal; the LGPL source offer for GnuTLS and its stack, or qpdf built with its native crypto only; Flathub.
