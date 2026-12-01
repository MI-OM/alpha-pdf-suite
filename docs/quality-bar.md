# The quality bar, and where the project stands

**Written:** 2026-11-11, when the maintainer asked to "continue until we are at the Adobe quality level".
**Decision Q1 (agent, for review):** "Adobe quality" is read as a quality bar, not as feature parity or likeness.
- **Not parity:** the PRD rules out claiming Acrobat parity (roadmap, "Initial release definition") and races no one on feature count (PRD §1).
- **Not likeness:** the copy rules forbid using Adobe's branding or imitating its product identity (§1).
- **So the bar is:** every feature v1 promises is as reliable, polished, accessible and correct as a professional reader's. The PRD calls this "professional-grade" and "verified trustworthiness" (§1), and it can be measured with the PRD's own tests below.

## The bar

A feature meets it only when all of these hold. They come from the project's own documents, so nothing here is new policy:
1. **Done, by PRD §12's definition:**
   - documented
   - no placeholders
   - unit, integration and regression tests
   - error and cancellation paths tested
   - accessibility and keyboard reviewed
   - security reviewed
   - licences recorded
   - honest copy
   - CI passing on every target OS
   - **approved by a reviewer other than the implementing agent**
2. **The measurable goals of PRD §11:** a usable window in under 3 s; the first page in under 2 s; no blocking at 25–800% zoom on a 2,000-page document; cancellation; no data loss in save and reopen cycles; no critical or high security issue.
3. **Its milestone's acceptance gate** in the roadmap (`docs/03-ROADMAP-AND-ACCEPTANCE.md`).
4. **Supported, not just implemented,** on each platform (feature matrix states): real screen readers, native dialogs, printing and keyboard conventions (PRD §6).

**What this means for agent-written work:** item 1's last point needs a person. So nothing the agent builds is "done" until the maintainer, or another human reviewer, approves it. Until then the feature matrix says "Prototyped".

## Where each milestone stands (2026-11-11)

| Milestone | Gate | State | What is missing for the bar |
|---|---|---|---|
| 0: Spike and governance | ADRs accepted, licence, policies | Spike done; governance being decided (decisions for review, Q2–Q6) | Maintainer approval of the decisions; the NVDA and Narrator check |
| 1: Reader prototype | Core reader, crashes, network | Every goal prototyped and tested on 3 OSes in CI | Rotation; single-page and facing-page modes; network check on Windows and macOS; S1 measurements on Linux and macOS; human review |
| 2: Reading, annotation, printing | Annotations survive save and reopen; printing on each OS; screen readers | Outline, thumbnails, recent files, search and Save a Copy are prototyped. Highlight, underline, strikethrough, notes and a Comments list, surviving save and reopen in tests (2026-12-01) | Drawing, shapes, text boxes and stamps; opacity; moving comments on the page; tabs; macOS and Linux printing; screen-reader testing on 3 OSes. Tabs built 2026-12-01; rectangles, ellipses and freehand drawing built 2026-12-01 (Q32); text boxes and stamps built 2026-12-01 (Q33, Q34) |
| 3: Pages, creation, metadata | Page operations validated; no overwrites | Rotate, delete, reorder, duplicate, blank pages, insert, extract, merge, split and undo in the app, with Save a Copy; document details edited in the information and XMP together (2026-12-01) | Drag and drop; merging outlines and forms; images to PDF; exporting text; batch |
| 4: Forms, encryption, OCR | Forms round-trip; encryption in other viewers | Encryption in the worker (S4) | Forms; encryption UI; OCR (Tesseract); LibreOffice conversion |
| 5: Redaction, signatures, CLI | Canary tests; signature attack classes | Redaction method and verifier (S5) | Redaction UI; sanitisation; signature inspection; command line |
| 6: Hardening | Security review, packaging, PDFium currency | Packages install on every OS in CI | Signing and notarisation; independent security review; fuzzing the project's parsers |

## Order of work

**Since 2026-12-01, Windows first** (decision Q25): `docs/windows-release-plan.md` sets the order. Windows release blockers come first, then the menu bar, tabs, split and export, and drawing tools. macOS and Linux printing, notarisation and the Linux LGPL work follow a Windows release. The list below is the order before that decision; its first five steps are done.

Following the roadmap's priorities, P0 then P1 (roadmap, "Prioritization framework"):
1. **Governance decisions** that only need judgement (Q2–Q6), so the Milestone 0 gate can close once the maintainer confirms.
2. **Reproducible builds:** locked publish restores (ADR-0005 decision 5). This is supply-chain integrity, P0.
3. **Saving without data loss:** a save-a-copy workflow that writes to a temporary file and then replaces the target (copy rules §7). Every editing feature depends on it, and the PRD's "no data loss" goal is P0.
4. **Page operations** on top of it: rotate, delete, reorder, extract, insert and merge (Milestone 3). They are the most-used editing features, and testable without a screen.
5. **Thumbnails** for page navigation and operations (Milestone 2).
6. **Then:** annotations; macOS and Linux printing; tabs; forms, OCR and the rest, milestone by milestone.

Each step is committed on its own, with tests, its records and the feature matrix updated, and each decision written down in `docs/decisions-for-review.md`.
