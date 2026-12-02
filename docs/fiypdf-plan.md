# fiypdf: new name, modern look and an installer

Status: **approved by the maintainer on 2026-12-01** ("Approve all": A1 to A8). Phase 1 is built:
the name, the icon and the installer ([decisions-for-review.md](decisions-for-review.md), Q46 to
Q48), published as the pre-release "fiypdf 0.1.0 preview 1". Phase 2 is built: light, dark and
"Use Windows setting", contrast themes, Mica and the font (Q49); the icons are added, and are put
to use with the command bar in phase 3. Phase 3 is built: menus, tabs, the command bar with its
tool sets, the panel rail and the floating find box (Q50), with the menus kept under Windows' own
title bar, as section 7 allowed. Phase 4 is built: the start screen with drag and drop, icon tools
in the panels, accent main actions in dialogs (Q51), and Attachments and Signatures as panels (Q53);
the search results list and a two-column thumbnail grid are left for later. Phase 5 has begun: F6
between the window's parts and a contrast-theme check in CI (Q52).

The plan has three parts:

1. **The name.** Rename the app from "Alpha PDF Suite (working name)" to **fiypdf**.
2. **The look.** Give the window a modern Windows 11 design: light and dark themes, a cleaner
   layout, icons, and a start screen. Every feature that exists today stays where people can find
   it.
3. **The installer.** Build a `fiypdf-setup-0.1.0-x64.exe` that testers can download, double-click
   and install, without administrator rights.

The installer and the name come first, so testers can install a build within the first phase,
before the redesign.

---

## 1. What needs your approval

| # | Decision | My proposal | Why it needs you |
|---|---|---|---|
| A1 | The name | **fiypdf**, always written in lowercase, including at the start of a sentence | It is your product name. Before any public release, someone should search trademark registers (USPTO, EUIPO, WIPO Global Brand Database) and domain availability for it. I have not searched, because that would send the name to outside services |
| A2 | The design direction | The look in section 3 and the mock-up: Windows 11 style, teal accent, light, dark and "Use Windows setting" | It is the product's face |
| A3 | Downloading an icon set | Fluent UI System Icons from Microsoft's GitHub repository (MIT licence). About 40 icons, under 200 KB, added to the repository with their licence file copied from the repository | Downloads need your permission |
| A4 | The installer tool | Inno Setup. Its licence allows any use, including commercial, free of charge. Its authors *ask* commercial users with more than USD 5,000 revenue a year to buy a licence, and say it is "not strictly required". It is already installed on GitHub's Windows runners (version 6.7.1), so nothing is downloaded | The licence purchase is a money decision. It is not needed while fiypdf is free and unsold |
| A5 | The publisher name shown in Windows Settings › Apps and in the installer | "fiypdf" until you choose a legal publisher name | Legal identity |
| A6 | Where testers download builds | Recommended: a GitHub **pre-release** ("fiypdf 0.1.0 preview 1"), public, anyone can download it. Alternative: CI workflow artifacts, which need a GitHub account and expire after 90 days | A pre-release is public content |
| A7 | Code signing | Later. Until the installer is signed, Windows SmartScreen warns testers ("Windows protected your PC", then More info › Run anyway). Applying to SignPath Foundation (free for open-source projects) removes this (Q5) | Needs your legal identity |
| A8 | Renaming the GitHub repository from alpha-pdf-suite | Optional. GitHub redirects old links. I will not change repository settings | Repository settings are yours |

To approve, reply with the numbers you accept (for example "approve all" or "approve A1–A6, not
A3"), and any changes.

---

## 2. The name: fiypdf

### What people will see

- Window title: `contract.pdf – fiypdf` (the document's name first, so it shows in the taskbar)
  and `fiypdf` when nothing is open.
- Start menu, taskbar, Settings › Apps, the installer and About: **fiypdf**.
- About: "fiypdf 0.1.0 (preview)".
- Programs: `fiypdf.exe` for the app, and `fiypdf-engine.exe` for the separate process that reads
  documents. Today the engine shows in Task Manager as "PdfSuite.Pdf.Worker"; with the new name,
  someone looking there sees where it comes from.

### What changes, file by file

| Where | Today | After |
|---|---|---|
| `MainWindow.cs` window title | `PDF Suite (spike)` | `<document> – fiypdf` |
| `AboutDialog.cs` | "Alpha PDF Suite (working name)" | "fiypdf" with the version |
| `PdfSuite.App.csproj` | AssemblyTitle "Alpha PDF Suite (working name)", program `PdfSuite.App.exe` | AssemblyTitle "fiypdf", `<AssemblyName>fiypdf</AssemblyName>`, an application icon |
| `PdfSuite.Pdf.Worker.csproj` | "Alpha PDF Suite document engine", `PdfSuite.Pdf.Worker.exe` | "fiypdf document engine", `fiypdf-engine.exe` |
| `WorkerClient.cs` | looks for `PdfSuite.Pdf.Worker.exe` | looks for `fiypdf-engine.exe` |
| `RecentFiles.cs` settings folder | `%APPDATA%\PDF Suite (spike)` | `%APPDATA%\fiypdf`, moving the old preferences and recent-files list over the first time fiypdf starts (see below) |
| Test settings variable | `PDF_SUITE_SETTINGS_DIR` and the other `PDF_SUITE_*` variables | `FIYPDF_SETTINGS_DIR` and `FIYPDF_*` |
| `tools/package/common.ps1` | DisplayName "PDF Suite (spike)", command `pdf-suite`, bundle id `test.pdfsuite.spike` | "fiypdf", `fiypdf`, `test.fiypdf.preview` (the `test` domain stays until you own a real domain) |
| `package-windows.ps1` (MSIX) | Identity `PdfSuite.Spike`, publisher "PDF Suite spike", placeholder logos | Identity `fiypdf.Preview`, publisher per A5, the new icon. The Microsoft Store gives the final identity when the name is reserved in Partner Center |
| `package-macos.ps1`, `package-linux.ps1` | "PDF Suite" names | "fiypdf" (built in CI only, as today; Windows remains first, Q25) |
| `build-notices.ps1` | "Alpha PDF Suite (working name), Windows package" | "fiypdf, Windows package" |
| UI Automation helpers (`uia.ps1`) and smoke tests | find the window named "PDF Suite (spike)" | find "fiypdf" |
| Docs: README, PRIVACY, quality bar, release plan, copy rules | "Alpha PDF Suite" / "PDF Suite" | "fiypdf"; history entries keep the old name where they describe what happened then |

The C# projects and namespaces (`PdfSuite.*`) keep their names for now. Renaming them changes
almost every file and nobody using the app sees it. It can be done in a quiet week later.

### Keeping testers' settings

The first time fiypdf starts, if `%APPDATA%\fiypdf` does not exist and
`%APPDATA%\PDF Suite (spike)` does, it moves `preferences.json` and `recent-files.json` across and
removes the old folder if nothing else is left in it. If the move fails, fiypdf starts with
default settings and says nothing; it never deletes a file it could not copy. A test covers both
cases.

---

## 3. The look

### Principles

1. **The document comes first.** The controls take less height than today (about 120 pixels
   instead of about 150) and recede: neutral colours, one accent, no heavy borders.
2. **It looks like a Windows 11 app**, following Microsoft's Fluent 2 design: its type ramp,
   corner radii, spacing, and system backdrop. It does not imitate Adobe Acrobat's layout, colours
   or icons.
3. **Nothing gets harder to reach.** Every command stays in the menus, with the same keyboard
   shortcuts. The new toolbar adds shortcuts on top; it does not replace the menus (Q26).
4. **Accessibility is kept and checked**, as set out in section 5.

### Colour

One accent, a deep teal. It is distinct from Adobe's red and from Foxit's orange, so fiypdf is not
mistaken for either. The neutrals have a faint cool bias, so they are deliberate rather than plain
grey. All pairs below were measured with the WCAG formula.

| Token | Light | Dark | Contrast (measured) |
|---|---|---|---|
| Accent (links, selected tool, primary buttons) | `#0F6E62` | `#4CC2AE` | 6.13:1 on white; 6.50:1 on the dark surface |
| Text on accent | `#FFFFFF` | `#0B1F1B` | 6.13:1; 7.86:1 |
| Accent tint (selected tab or tool) | `#E6F2EF` | 18 % accent on surface | accent text on it 5.34:1 |
| Window background (behind Mica) | `#F3F3F3` | `#202020` | |
| Surface (toolbar, panels) | `#FBFBFB` | `#2B2B2B` | |
| Canvas around the pages | `#E9EAEC` | `#161718` | |
| Text | `#1A1A1A` | `#FFFFFF` | 15.7:1 |
| Secondary text | `#5D5D5D` | `#C5C5C5` | 5.93:1; 8.20:1 |
| Field and control borders | `#8A8A8A` | `#9A9A9A` | 3.45:1; 5.03:1 (WCAG asks 3:1 for controls) |
| Intact / success | `#0F7B3E` | `#5BD08A` | 5.35:1; 7.30:1 |
| Warning | `#B45309` | `#F5B94A` | 5.02:1; 8.04:1 |
| Error / broken | `#B42318` | `#FF8A80` | 6.57:1; 6.20:1 |

Pages stay white in dark mode: a PDF shows as its author made it. A "dark pages" reading option,
which recolours pages, is a separate later feature.

Preferences gets **Theme: Use Windows setting (default), Light, Dark**. When Windows has a contrast
theme on (Settings › Accessibility › Contrast themes), fiypdf uses the system's colours instead
of its own.

### Backdrop, type, shape, motion

- **Backdrop:** Mica behind the title bar and tabs on Windows 11, through Avalonia's transparency
  support. On Windows 10, or with Windows' transparency effects off, a solid colour.
- **Type:** Segoe UI Variable, the Windows 11 system font (Segoe UI on Windows 10). Nothing to
  ship or license. Fluent's ramp: 12 caption, 14 body, 14 semibold labels, 20 dialog titles, 28
  start-screen title.
- **Shape:** 4-pixel corners on buttons and fields, 8 on flyouts, dialogs and cards. Shadows only on
  things that float: menus, flyouts, dialogs, and the pages themselves.
- **Motion:** fades and slides of at most 200 ms when panels and flyouts open. None when Windows'
  "Animation effects" is off.
- **Icons:** Fluent UI System Icons, 20-pixel regular style, filled when a tool is on (A3). If A3 is
  declined, buttons keep text labels.

### The window, top to bottom

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ [f] File Edit View Annotate Pages Protect Help              ─   ▢   ✕      │ title bar, 40 px, Mica
├──────────────────────────────────────────────────────────────────────────────┤
│ ▣ contract.pdf  ✕ │ ▣ report-2026.pdf  ✕ │  +                                │ document tabs, 36 px
├──────────────────────────────────────────────────────────────────────────────┤
│ ( Home | Comment | Organize | Protect )  🖍 U S ~ 💬 ▭ ◯ ✎ T ⎘ ▾  │ 🔍  ◀ 3 / 60 ▶  − 100% + │ command bar, 44 px
├──┬────────────┬──────────────────────────────────────────────────────────────┤
│▤ │ Pages      │ ⓘ This document is signed. Signatures…  Dismiss              │ notice, when needed
│≡ │ ┌──┐ ┌──┐  │                                                              │
│💬│ │ 1│ │ 2│  │           ┌──────────────────────┐                           │
│📎│ └──┘ └──┘  │           │                      │                           │
│✓ │ ┌──┐ ┌──┐  │           │        page          │                           │
│  │ │ 3│ │ 4│  │           │                      │                           │
│  │ └──┘ └──┘  │           └──────────────────────┘                           │
├──┴────────────┴──────────────────────────────────────────────────────────────┤
│ Highlighted text on page 3. Ctrl+Z undoes it.                 Page 3 of 60 · 100% │ status, 28 px
└──────────────────────────────────────────────────────────────────────────────┘
```

**Title bar.** The fiypdf mark, then the menu bar (File, Edit, View, Annotate, Pages, Protect,
Help), as in Windows 11 Paint. Windows draws the minimise, maximise and close buttons, so Snap
Layouts and their accessible names keep working. The rest of the bar drags the window.

**Document tabs.** Their own row, as today, restyled: the active tab joins the toolbar below it,
the others sit on the backdrop. A "+" button opens a file. Ctrl+Tab and Ctrl+W work as today.

**Command bar.** Tool sets on the left, as a segmented control:

| Tool set | Commands |
|---|---|
| Home | Open, Save a Copy, Print, Undo, Redo, Copy, Find |
| Comment | Highlight, Underline, Strikethrough, Squiggly, Note, Rectangle, Ellipse, Freehand, Text Box, Stamp ▾, Colour ▾, Line Width ▾, Show Comments, Flatten |
| Organize | Rotate Left, Rotate Right, Insert Pages, Insert Blank Page, Duplicate, Delete Page, Extract, Split, Merge, Export as Images |
| Protect | Signatures, Remove Hidden Information, Attachments, Edit Details, Document Properties |

On the right: Find, page navigation ("3 / 60" in a box you can type in) and zoom (−, the
percentage with a menu of Fit Width, Fit Page and Actual Size, +), Page Layout, Full Screen.

Buttons show an icon and, when the window is wide enough, a label. When the window narrows, labels
go first, then the least-used commands move into a "More" (…) menu, as Fluent command bars do. Every
button has a tooltip with its shortcut and an accessible name, whether its label shows or not. The
chosen tool set is remembered with the other preferences.

**Left rail.** A column of icon buttons for the panels: Pages, Outline, Comments, Attachments,
Signatures, Search results. Choosing one opens its panel beside the rail; choosing it again closes
the panel. This replaces today's "Sidebar" button and the tab headers inside the sidebar. The rail
holds two more panels than today's sidebar (Attachments and Signatures, which today open as
dialogs). The panel is 280 pixels wide and can be dragged wider.

**Notice bar.** Today's notice about scripts, attachments and signatures becomes a Fluent
"InfoBar": an icon and colour by severity (information, warning), the message, its buttons, and a
close button. The text stays the same.

**Find.** Ctrl+F opens a floating find box at the top right of the document, as in browsers: the
query, "3 of 17", previous and next, Match case, Whole words, close. The list of results opens in
the left rail's Search results panel.

**Status bar.** Slimmer, 28 pixels, secondary text colour. Messages on the left, still a live region
for screen readers (Q23); page and zoom on the right.

### The start screen (no document open)

A centred column on the canvas:

- The fiypdf mark and "Open a PDF to get started".
- A large **Open PDF…** button (Ctrl+O), and "or drop a file anywhere in this window".
- **Recent**: each file's name, its folder and when it was last opened, with "Remove from list"
  and "Clear list". No page thumbnails, so fiypdf keeps no pictures of documents on disk (privacy).
- A link to Keyboard Shortcuts.

### Pages, panels and dialogs

- **Pages on the canvas:** a soft two-layer shadow and a 16-pixel gap; the page being read gets no
  extra decoration.
- **Thumbnails:** a 2-column grid, the current page outlined in accent with its number in bold.
- **Comments panel:** each comment as a row with a colour chip, its kind, author, page and date;
  grouped by page.
- **Signatures panel:** each signature with its state as an icon *and* words ("Intact", "Changed
  after signing", "Broken"), never colour alone.
- **Dialogs:** the Fluent dialog layout. Title 20 semibold, 24-pixel padding, buttons at the bottom
  right with the main action in accent. Esc cancels. A destructive action (Delete, Remove, Flatten)
  is never the default button.

---

## 4. The installer: testing soon

### Today

CI already builds, for every push:

- `pdf-suite-win-x64-portable.zip`: unzip and run. This works today, without installing.
- An MSIX. Windows installs it only if it trusts the signing certificate, so testers would have to
  install a test certificate first. That changes a security setting on their computer, so it is
  not suitable for outside testers.

### What I will add

`fiypdf-setup-0.1.0-x64.exe`, built with Inno Setup in the existing Package workflow:

- **No administrator rights.** It installs for the current user, to
  `%LOCALAPPDATA%\Programs\fiypdf`.
- **Start menu shortcut** "fiypdf". A desktop shortcut is offered, unticked.
- **Open with.** fiypdf appears in "Open with" for PDF files and in Settings › Default apps. It does
  not make itself the default PDF app; Windows leaves that choice to the person.
- **Uninstall** from Settings › Apps. Removing fiypdf removes the program, its shortcuts and its
  registration. It keeps the settings folder (preferences and recent files), as most Windows apps
  do; the uninstaller says where it is.
- **Upgrade in place.** Installing a newer build over an older one replaces it and keeps settings.
- **Licence:** the licence (Apache 2.0) and the third-party notices are installed beside fiypdf and
  opened from Help › About. As built, the installer does not show them as a page: the Apache
  licence sets no conditions on running the program, so a page to read or accept adds a step with
  no purpose (Q47).
- **Version** 0.1.0, "preview" in Settings › Apps, with the publisher from A5.
- **Size:** about the portable ZIP's size; the installer compresses it further.

### How CI proves it works

On GitHub's throwaway Windows runner, after building the installer, CI will:

1. Install it silently for the current user.
2. Check the Start menu shortcut and the "Open with" registration exist.
3. Start fiypdf from the installed folder with a test PDF, and check through UI Automation that the
   window opens with the document.
4. Uninstall it silently, and check that the program folder and registration are gone.
5. Upload the installer and its SHA-256 checksum. With A6 approved, a tagged build also goes to a
   GitHub pre-release.

### For testers

1. Download `fiypdf-setup-0.1.0-x64.exe` (from the pre-release, or the workflow run's artifacts).
2. Double-click it. Until it is signed, Windows shows "Windows protected your PC": choose **More
   info**, then **Run anyway**. Some company computers block unsigned programs entirely; those
   testers need the signed build (A7).
3. Follow the installer: three pages, no administrator prompt.
4. Open fiypdf from the Start menu, or right-click a PDF › Open with › fiypdf.

---

## 5. Regulations and standards

| Area | Standard | How this plan meets it |
|---|---|---|
| Accessibility | WCAG 2.2 level AA. This is the level behind EN 301 549 v3.2.1 clause 11 (EU public procurement, and the European Accessibility Act, which covers e-book reading software), Section 508 (US), and the Accessible Canada Act | Text contrast at least 4.5:1, measured (section 3); controls and focus rings at least 3:1 (SC 1.4.11); a visible 2-pixel focus ring (SC 2.4.7), never hidden behind a flyout (SC 2.4.11); targets at least 24 by 24 pixels, 32 to 40 in the toolbar (SC 2.5.8); state shown in words and icons, not colour alone (SC 1.4.1); every icon button named for screen readers (SC 4.1.2); messages announced (SC 4.1.3) |
| Keyboard | WCAG SC 2.1.1, 2.4.3 | Alt opens the menus; F6 and Shift+F6 move between title bar, tabs, command bar, rail, panel, document and status bar; arrow keys move within the command bar and rail; all shortcuts unchanged |
| Windows settings | Microsoft's guidance on accessible Windows apps | Follows contrast themes, "Animation effects" off, and Windows text size; DPI scaling to 300 % |
| Privacy | GDPR and UK GDPR, CCPA (PRIVACY.md) | No change: no telemetry, no network calls added. The start screen keeps no thumbnails. The installer collects nothing |
| Software licences | MIT (icons), Apache 2.0 (fiypdf), Inno Setup licence | Licence files copied from their sources, never from memory; the icons' licence added to the third-party notices |
| Trade dress and trademarks | Lanham Act, EU trademark law | An original mark and colour; no imitation of Acrobat's look, icons or names. Trademark search for "fiypdf" by you (A1) |
| Installer behaviour | Windows app certification requirements | Per-user install, a clean uninstall, no change to the default PDF app without the person's choice, no bundled offers |

---

## 6. Phases

Each phase ends with tests, UI Automation evidence, screenshots in light and dark, green CI, a push,
and the decisions recorded, as with the features so far.

| Phase | What | Result for testers |
|---|---|---|
| 0 | Your approval of this plan | |
| 1 | **Rename and installer.** Every name in section 2, the settings move, a first app icon (the mark from the mock-up), the Inno Setup installer in the Package workflow, CI install and uninstall check, and with A6, pre-release 0.1.0 preview 1 | **An installable fiypdf**, with today's layout |
| 2 | **Theme foundation.** Colour tokens, light, dark and "Use Windows setting", contrast themes, Mica, type ramp, icons (A3), restyled buttons, fields and menus | The same layout in the new look, with dark mode |
| 3 | **New window layout.** Title bar with menus, tabs row, command bar with tool sets, left rail with panels (Attachments and Signatures as panels), InfoBar, floating find box, status bar | The layout in the mock-up |
| 4 | **Start screen, pages, panels and dialogs** | The whole app in the new design |
| 5 | **Accessibility and quality pass.** Keyboard map and F6 order, Narrator and NVDA checks of the new controls, contrast measured in a test from the colour tokens, window widths from 800 pixels, scaling 100–300 %, contrast themes; UI Automation scripts updated | A new preview release |

Phase 1 alone takes testers from "unzip a folder" to "run an installer". Phases 2 to 5 each ship as
a new preview installer.

**After the phases (2026-12-01 to 02), toward Acrobat's everyday features**, each recorded in
docs/decisions-for-review.md and released as previews 3 to 5: automatic zoom and comment resizing
(Q54), fiypdf's Print window with a preview (Q55), Sign (Q56), attaching files (Q57), Find and
Replace (Q58), forms filled and drawn (Q59; fields were never drawn before), redaction in the app
(Q60), Edit Text (Q61), page numbers, headers, footers and watermarks (Q62), images into PDFs and
drops on the Pages panel (Q63), the Search Results panel (Q64), editing bookmarks (Q65) and
flattening forms (Q66). Still missing against Acrobat, in the order I would take them: OCR of
scanned pages, digital signing with a certificate (an identity and legal question for the
maintainer), converting Office documents, comparing two documents, and re-wrapping paragraphs when
text is edited.

**Then (2026-12-02), the gaps closed, released as preview 6:** signing with a certificate (Q67),
scrolling with the keys, wheel and scroll bars (Q68), Delete on the page (Q69), Compress PDF (Q70),
Recognize Text with Windows' own OCR (Q71), Compare with Older Version (Q72) and Office files made
into PDFs by the installed Office or LibreOffice (Q73). Re-wrapping paragraphs is deferred, and a
longer edit past the right edge is reported (Q74).

**Then, from the maintainer's testing of preview 6, released as preview 7:** redaction marks kept in
the document, so they move, resize, delete and undo (Q75); Compress PDF saving a copy (Q76); signing
with a picture (Q77); the Edit tool set with click-to-edit and Add Image (Q78); and Export to Word
(Q79).

**Then the first group of the remaining gaps, released as preview 8:** lines, arrows and callouts
(Q80); replies, review status, Hide Comments and Summarize Comments (Q81); and Prepare Form (Q82).

## 7. Risks

| Risk | What I will do |
|---|---|
| A custom title bar can lose Snap Layouts or screen-reader names for the window buttons | Keep Windows' own caption buttons (extend the client area, not replace the frame) and check them through UI Automation. If that fails, fall back to the standard title bar with the menus in a slim row below it |
| Mica needs Windows 11 22H2 or later | Solid background elsewhere, checked on CI's Windows Server 2025 runner and by testers on Windows 10 |
| Avalonia may not follow Windows' "Text size" setting by itself | Read the setting and scale the type ramp; if that proves unreliable, add a text size choice in Preferences |
| Restyling Avalonia's Fluent theme means more style code to keep | Styles in one place, built from the tokens; no copy of whole control templates unless needed |
| Unsigned installer: SmartScreen warnings, blocked on some company computers | Testers' instructions say so; signing (A7) fixes it |
| The UI Automation checks find controls by name | Phase 1 changes the window name only; phases 3 and 5 update the scripts alongside the controls |
