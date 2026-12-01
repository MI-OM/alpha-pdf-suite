# Decisions for review

**Started:** 2026-11-07, when the maintainer asked the agent to work unattended, make decisions and leave them for review.
**Status of everything here:** provisional. Each decision can be reversed; none has been pushed or published. Where a decision needs money, a legal identity or a human tester, it stays open with a recommendation.

**Not legal advice.** Each decision notes the rules it was checked against. That is a careful reading of well-known requirements, not a legal opinion. Anything with legal weight should be confirmed by a qualified reviewer before release.

## What was built on 2026-11-07, for review

Eight local commits, none pushed (`git log origin/main..HEAD`). Each is one feature, with its tests and records. The details are in the spike results, "After the spike".

| Commit | Feature | Checked by |
|---|---|---|
| `0e8c296` | Password prompt, and this log | 2 tests; UI Automation |
| `049aff3` | Document Properties (Ctrl+D) | 17 tests; UI Automation |
| `ff80535` | Page navigation, Fit Width, Fit Page and Actual Size | UI Automation |
| `fbaa569` | Text selection and copy, honouring copy permissions | 7 tests; posted mouse messages; smoke test |
| `4874a20` | Close Document, and the open-close-reopen gate | 1 test; UI Automation |
| `99665d0` | Cmd for shortcuts on macOS | Not verifiable here |
| `f338569` | Document outline sidebar, safe against looping outlines | 4 tests; UI Automation |
| `623ce3c` | Recent documents, stored locally, clearable | UI Automation |

- **On Windows:**
  - All 129 tests ran: 126 passed, and the 3 explicit probes were skipped.
  - A local NativeAOT publish built with no warnings, passed the smoke test, and passed every UI check above.
- **Bugs found and fixed while checking:**
  - copied text lost from the clipboard when the app closed
  - fitted and navigated-to pages shown shifted next to wider pages
  - outline entries without accessible names, and drawn in no colour
  - two Avalonia menu flyout behaviours
- **New finding 55:** Avalonia's tree items lack UI Automation's expand and collapse pattern.
- **Pushed 2026-11-07 after review; CI at `adc9836`** (CI run 42442164701, Package run 42442164704): every job passed.
  - All 129 tests ran on each OS: 126 passed on Windows, 125 on macOS and Linux (which also skip the Windows-only print test).
  - Every package searched all 2,000 pages and selected the shown page's text (3,109 characters), through its NativeAOT build. The network check passed with both in the traced run, and the glibc floor stayed at 2.34.
- **Not verified:**
  - the new UI on macOS and Linux: CI checks the engine and worker features, search and selection there, not the dialogs, toolbar or sidebar
  - keyboard shortcuts, as no keystrokes were sent to the desktop
  - real screen readers
- **To push:** this machine's active GitHub account is `ININ-Org`, which cannot push to the repository. Push as `MI-OM`, or switch the default account first.

## Decided (provisional)

| # | Decision | Why | Rules checked |
|---|---|---|---|
| D1 | **Honour a document's "copy text" permission.** Copying is disabled for documents that forbid it, and the app says why. | The conservative reading of PDF permissions. Other viewers differ, but ignoring the flag gains little and could look like working around a protection measure | ISO 32000 permission flags (§7.6.4); anti-circumvention law: US 17 U.S.C. §1201, EU Directive 2001/29/EC Art. 6 |
| D2 | **A document password stays in memory only,** for as long as the document is open, so a crashed worker can reopen it. It is never logged, saved to disk or sent anywhere. | Needed to recover from crashes without asking again. The copy rules already say never to log or transmit it (§6) | GDPR data minimisation and storage limitation (Art. 5(1)(c), (e)); UI copy rules §6 |
| D3 | **Keep refusing documents whose pages cannot be read** (finding 51's open question), rather than showing the readable pages. | Refusing is the safe default until the reader milestones design partial display, with a clear warning | PRD §9 (no silent data problems) |
| D4 | **No layout-analysis dependency (PdfPig) for now.** Untagged pages keep PDFium's reading order (finding 16). | No measured need yet, and every dependency adds licence and update work. PdfPig is Apache-2.0, so adding it later stays possible | Licence compatibility (ADR-0004) |
| D5 | **Select All selects the text of the page in view, not the whole document.** | A 2,000-page document's text on the clipboard is slow and rarely wanted. Whole-document copy can come with export (Milestone 3) | — |
| D7 | **Zoom keys follow the common PDF reader convention:** Ctrl+0 Fit Page, Ctrl+1 Actual Size, Ctrl+2 Fit Width; Ctrl+G goes to a page, Ctrl+D shows Document Properties. Ctrl+0 used to mean actual size. | People bring these keys from other readers | WCAG 2.2 SC 2.1.1 (keyboard), SC 2.1.4 (no single-key shortcuts) |
| D8 | **Recent documents are remembered:** the last 10 file paths, in a JSON file in the user's application data folder. No contents or previews; never sent anywhere; Clear recent history deletes the file. Smoke tests and benchmarks add nothing. There is no setting to turn it off yet; the copy rules list one (§14). | Expected by readers, and the copy rules ask for it (§2, §3) | GDPR: purpose limitation, data minimisation and the user's control (Art. 5(1)(b), (c)); privacy by design (Art. 25). Stored on the device only |
| D6 | **Search and other messages the copy rules lacked** are written in the rules' style and listed in §5 of the UI copy rules as proposals. | The copy rules are the source of truth; new wording goes there for review, not only into code | UI copy rules §16 |

## Decided 2026-11-11, at the maintainer's instruction to take decisions

The maintainer asked the agent to "take decisions and document it clear". These close most of what was open. Each can be reversed.
- **Not yet published:** the licence becomes public only when these commits are pushed. Pushing it is the act that releases this code under Apache-2.0.

| # | Decision | Why | Rules checked |
|---|---|---|---|
| Q1 | **"Adobe quality" means a quality bar, not parity or likeness:** the PRD's definition of done, its measurable goals and the roadmap's gates (`docs/quality-bar.md`). | The PRD rules out claiming Acrobat parity, and the copy rules forbid imitating Adobe's identity | Trademark and passing-off law: no Adobe name, look or marks are used |
| Q2 | **Apache-2.0 for the project's own code** (`LICENSE`, verbatim from GitHub's licence API; `NOTICE`). Contributions are signed off under the Developer Certificate of Origin 1.1; no contributor licence agreement. The copyright line reads "The Alpha PDF Suite authors"; the maintainer may put their legal name instead. | Compatible with every bundled dependency: PDFium BSD-3-Clause, qpdf Apache-2.0, GnuTLS LGPL as a separate library, Avalonia, SkiaSharp and .NET MIT, the AppImage runtime MIT and LGPL. It gives contributors and users an explicit patent grant. The DCO is lighter for contributors than an agreement | Apache-2.0 §4 (notices) and §5 (contributions); LGPL-2.1 §6 for the separately linked GnuTLS and libfuse (relinking stays possible); the dependency inventory |
| Q3 | **Contributor Covenant 2.1** as the code of conduct (`CODE_OF_CONDUCT.md`), adopted by reference. | The most widely used open-source code. Adopting it by reference avoids an inexact copy | **Still needs the maintainer:** a contact for reports, published before outside contributions open |
| Q4 | **ADR-0002, 0003, 0004, 0005 and 0006 are accepted.** ADR-0001 stays Proposed. | The spike's evidence supports each as proposed. ADR-0001's own condition is a real screen-reader test, which is evidence, not judgement | Each ADR's licensing and security sections |
| Q5 | **The signing route** (ADR-0005 decision 4): the Microsoft Store first, then SignPath Foundation for direct Windows downloads; a Developer ID with notarisation for macOS; SHA-256 checksums for Linux. | Free routes first. Notarisation is the only way past Gatekeeper | **Carrying it out needs the maintainer:** joining the Apple Developer Program (USD 99 a year, a purchase the agent may not make) and applying to the Store and to SignPath under their own identity |
| Q6 | **Publish restores will be locked:** a lock file per runtime for the NativeAOT publish, which is what ships, as ADR-0005 decision 5 proposed. The ReadyToRun comparison build, which never ships, stays unlocked. **Not implemented yet:** the NativeAOT restore pulls in compiler packages for the operating system it runs on (finding 41), so each OS's lock files must be generated on that OS in CI and committed after a review. That takes a push, and is the next CI-verified change. Until then, versions are pinned centrally, nuget.org packages are immutable and signed, and NuGet's audit runs on every publish. | Supply-chain integrity: a publish uses exactly the packages reviewed | ADR-0005 §6; the dependency inventory |
| Q7 | **Page edits change a copy in memory;** the file is written only by Save a Copy. Undo and Redo keep 20 earlier versions. | The original is never at risk while editing (copy rules §7: "The original file will remain unchanged"). Twenty versions of a 5 MB document is 100 MB at most | PRD §11, "no data loss" |
| Q8 | **Saving writes a temporary file, flushes it to disk, reads it back and compares, then replaces the target in one step** (`SafeFile`). Save a Copy suggests a new name, "<name> (edited).pdf". | A failure, a full disk or a power cut can never leave a half-written file, and the default never overwrites the source | Copy rules §13, "Save failed": "Your original file has not been intentionally replaced" is true because of this |
| Q9 | **Delete Page asks nothing.** | Undo makes it recoverable, and nothing is written until saving. The copy rules keep the strongest warning for what cannot be undone (§8) | Copy rules §8 |
| Q10 | **Page operations honour the document's assembly permission** and keep its encryption. A document that forbids assembly is refused unless opened with its owner password, checked through PDFium. | As for copying (D1); dropping encryption silently would weaken the document's protection | ISO 32000-1 Table 22 (bit 11); the anti-circumvention law cited in D1 |
| Q11 | **A duplicated page leaves its form-field widgets off the copy.** | A field cannot gain a widget without its field dictionary changing, and a half-joined widget would confuse other readers. Annotations are copied | ISO 32000-1 §12.7.4 (field dictionaries and their widgets) |
| Q12 | **Opening a document gets a time limit that grows with its size** (30 s plus 1 s per MB), not the 15-second hang limit. | On a busy machine, a large valid file was reported unreadable because a healthy worker was stopped mid-open | — |
| Q13 | **One sidebar with Pages and Outline tabs,** behind a toolbar button named Sidebar. | The copy rules' toolbar has one sidebar toggle (§4) | — |
| Q14 | **Page operations act on the pages selected in the Pages tab, or else on the page in view.** Move Up and Move Down reorder; drag and drop is not built yet. | One rule for every operation. Buttons work with the keyboard and screen readers, which drag and drop alone would not | WCAG 2.2 SC 2.5.7 (dragging movements need a single-pointer alternative) and SC 2.1.1 (keyboard) |
| Q15 | **Insert… asks for the inserted file's password if it has one, and honours its permissions.** Extract… saves a new file and leaves the document as it was. | The same protections as for the document itself (D1, Q10) | As Q10 |
| Q16 | **Comments are written by qpdf with an appearance stream of their own,** and drawn by PDFium from it. No author name (/T) is written, and dates are in UTC. Each comment gets a random identifier (/NM) and the Print flag. | An appearance stream makes every viewer draw the comment the same way, and ISO 32000-2 requires one; PDFium's own generator adds a private key to the file. The app does not know the reader's name, and taking it from the operating system would put personal data in a shared file without asking. UTC leaves the reader's time zone out | ISO 32000-2 §12.5.5 (appearance streams); GDPR Art. 5(1)(c) and 25 (data minimisation, privacy by default) for the author name; a setting to add one, with consent, can come later |
| Q17 | **Highlight, Underline and Strikethrough mark the selected text, or with nothing selected the line being read with the keyboard.** A note goes beside the selected text, or near the top-left of the page in view. Comments are listed, edited and deleted in a Comments tab. Deleting asks nothing (Undo). | Keyboard and screen-reader users can mark and find comments without a mouse; the list is their way to every comment | WCAG 2.2 SC 2.1.1 (keyboard), 1.3.1 (info and relationships), 4.1.2 (name, role, value) |
| Q18 | **Comments honour the document's permission to comment** (ISO 32000-1 Table 22, bit 6) and keep its encryption, as page operations do (Q10). Only markup annotations are listed or changed: links, form fields and pop-ups are left alone, and deleting a comment deletes its pop-up. | The same protections as elsewhere; changing a link or field from a comments list would break the document | As Q10; ISO 32000-1 Table 170 (markup annotations) |
| Q19 | **Editing a document's details changes its document information and its XMP metadata together, or neither.** Title, author, subject and keywords can be edited; the modification date is set, in UTC; the creation date, application and producer are left as they were. If the XMP cannot be read, nothing is changed. The change needs the document's permission to modify it, and keeps its encryption. | Viewers differ in which of the two they show, so changing one alone would make the document say two things; PDF/A requires them to agree. Leaving the producer alone avoids claiming to have made the document | ISO 32000-2 §14.3 (metadata); ISO 19005 (PDF/A) on matching information and XMP; ISO 32000-1 Table 22, bit 4. The XMP parser refuses DTDs, so a hostile file cannot expand entities or reach outside it (OWASP XXE prevention) |
| Q20 | **Duplicate puts copies of the selected pages after the last of them, in order; Insert Blank Page puts a blank page there, the size of that page as shown.** | One rule, the same as Insert…, so the reader knows where new pages go; the copies are selected afterwards | — |
| Q21 | **Merge PDFs… keeps the first file's document-level content and protection.** Its outline, metadata, forms and encryption carry over; the other files contribute their pages, with their comments. The dialog says how the merged file will be protected before it is made. Each file's password is asked for, and a file whose permissions forbid assembly is refused by name. The open document, as shown, starts the list. | Merging is a page operation (Q10). Saying what protection the result will have means a protected file's pages never leave its protection without the reader knowing. Combining several outlines and forms needs structure the engine does not yet merge | As Q10. Other files' outlines and form fields are not merged yet: their widgets still show, but are not fillable |
| Q22 | **New comments can be given one of five named colours,** or Standard (yellow highlights and notes, green underlines, red strikethroughs). Each colour has a light shade for highlights and notes and a dark one for lines. | Light highlight shades keep black text readable under them; dark line shades stand out. Every choice is named, and screen readers hear the name | WCAG 2.2 SC 1.4.1 (colour is not the only way to tell things apart), 4.1.2 (name, role, value) |
| Q23 | **Messages appear in a status bar along the bottom of the window, as a live region; the page and zoom beside them are not.** | The toolbar had grown so wide that messages were cut off. Confirmations such as "Highlighted text on page 1" and refusals must reach screen-reader users, but announcing every page change while scrolling would drown them | WCAG 2.2 SC 4.1.3 (status messages) |
| Q24 | **Poppler, installed on the Linux CI runner, is the independent viewer for the roadmap's gates.** Tests render saved comments with `pdftoppm` and read edited details with `pdfinfo`; where CI installed it, a missing Poppler fails the tests. It is a test tool only, never shipped. | The gates ask for an independent viewer; Poppler shares no code with PDFium or qpdf, and runs unattended | GPL-2.0-or-later for a separately run tool places no obligation on this project's code; recorded in the dependency inventory |
| Q25 | **Windows first** (the maintainer's decision, 2026-12-01: "prioritise Windows distribution first, and later Mac and Linux if development will be faster"). Windows is the first release target; macOS and Linux keep compiling and are tested weekly. Every push tests on Windows and Ubuntu and builds, installs and launches the Windows package; the macOS tests and the macOS and Linux packages run weekly and on request. `docs/windows-release-plan.md` lists what a Windows alpha needs and who does each part. | The maintainer's priority. macOS runner shortages and Ubuntu archive outages held up four of the last five pushes; the Linux packages took up to 11 minutes a push. Windows also has no LGPL obligations (qpdf links OpenSSL statically), so it is the quickest to release | The PRD's cross-platform aim stands: nothing Windows-only is added where a portable way exists |
| Q26 | **The toolbar keeps the most-used commands, in two rows; everything is in the menu bar.** Rotate and Delete moved to the Pages tab, where they act on the selected pages; Open Recent, Merge PDFs…, Close Document and Document Properties are in the File menu. With no document open, a start screen offers Open PDF… and the recent documents. Help has Keyboard Shortcuts. | Three rows of buttons crowded the window and wrapped. Windows readers expect a menu bar and a short toolbar; page operations belong where pages are selected. The start screen and the shortcut list are in the copy rules (§2, §3) | WCAG 2.2 SC 2.1.1 (every command is reachable from the keyboard, through the menus), 3.2.3 (consistent navigation) |
| Q27 | **The Windows package's notices include every library PDFium's packager would list for a Windows build without V8, and come from the pinned sources.** PDFium's and its libraries' texts come from PDFium at `chromium/8111` and the revisions its DEPS pins, extracted as bblanchon/pdfium-binaries' `08-licenses.sh` does; qpdf's and OpenSSL's from their repositories; the rest from the NuGet packages the app is built from. Packages declaring MIT without a text get their declared copyright with the MIT text from SkiaSharp's file. Nothing is written from memory. | Which libraries a binary links is recorded only by its build, so a superset is the safe choice: a notice too many does no harm. The release archive that lists them exactly is a different, larger download than the one approved | The BSD, MIT, zlib, IJG, FreeType, Unicode and Apache-2.0 notice conditions; the FreeType Licence's credit line and the IJG's sentence are given at the top of the file and in NOTICE |

## Still open (needs the maintainer)

| Item | Why it cannot be decided here | Recommendation |
|---|---|---|
| Product name | Needs trademark searches in the markets of release, and an owner for the mark. The working name must change before release, as "AlphaPDF" is already a product (copy rules §1) | Shortlist three names, then search USPTO, EUIPO and WIPO's Global Brand Database, plus domains and package IDs |
| Conduct contact (Q3) | It is a person or address that receives reports | A dedicated address on the project's domain, once there is one |
| Apple Developer Program and Store and SignPath applications (Q5) | A purchase and applications under the maintainer's identity | As in Q5 |
| ADR-0001 | Waits on the NVDA and Narrator check (S2) | Run the S2 checklist in the spike results |
| AI-USAGE wording | It speaks for the maintainer | — |
| Human review of agent-written changes | PRD §12 needs a reviewer other than the implementing agent before anything is "done" | Review the commits since 2026-11-07, starting with this log |

## Compliance notes for comments (2026-12-01)

- **No new dependencies.**
- **Privacy:** comments carry no author name and no time zone (Q16). The note dialog says that comments are saved with the document and can be read by anyone it is shared with.
- **Accessibility:** every comment is reachable from the Comments list, whose entries are named for screen readers with their kind, page, marked text and comment. Colour is never the only cue: each entry names its kind, and the swatch is extra. Keyboard focus returns to the selected entry after an edit. Real screen-reader checks are still open (ADR-0001).
- **Untrusted text:** comment text, author and dates come from the document; they are shown as text, cut to 10,000 characters, and at most 10,000 comments are listed, so a hostile file cannot exhaust memory.

## Compliance notes for features built on 2026-11-07

- **No new dependencies,** so no licence changes.
- **Privacy:** no telemetry, accounts or network use; the CI network check covers opening, rendering and searching. Passwords follow D2.
- **Accessibility:** new controls have names and keyboard access. The current search match is not shown by colour alone, status text is a live region, and dialogs can be used with the keyboard. These follow WCAG 2.2 level AA principles, which EN 301 549 (EU), Section 508 (US) and the European Accessibility Act refer to. Real screen-reader checks are still open.
- **Export controls:** the app's encryption comes from qpdf and its bundled GnuTLS, which are publicly available open-source cryptography. Under the US Export Administration Regulations (§742.15(b)), publicly available encryption source code using standard cryptography needs no notification since the 2021 rule change. Other countries have their own rules, and binary distribution through app stores has its own declarations (for example Apple's export compliance questions). To confirm before release.
- **Copyright:** copying honours the document's permission (D1).
