# Feature Matrix

**As of:** 2026-11-01, the end of the technical spike.
**Purpose:** the honest feature matrix the product promises (PRD §1). It lists every capability in PRD §4, its target release, and what exists today, including what does not work. The published matrix must match the actual build (playbook §8), so update this file in the same pull request as any change of status.

## How to read it
- **Release** is the PRD's tag:
  - **v1:** the initial stable release
  - **v2:** the next major release
  - **Later:** no committed release
  - **Excluded:** not planned (PRD §5)
- **Status** uses the engineering checklists' states (§1), plus one for spike code:
  - **Not started**
  - **Prototyped:** spike code exists and was tested in the spike, but it is not product code and may be rewritten
  - **Implemented:** product code exists
  - **Tested:** its acceptance tests pass
  - **Supported:** documented use cases pass the compatibility and quality gates on that platform

**Nothing is Implemented, Tested or Supported yet.** Prototypes have no user interface unless the notes say so.

## Platforms

| Area | Windows | macOS | Linux |
|---|---|---|---|
| Build and tests in CI | Pass (x64) | Pass (arm64) | Pass (x64) |
| Rendering targets (S1) | Measured: every target met | Not measured interactively. The packaged app renders | Not measured interactively. The packaged app renders under Xvfb |
| Document text for screen readers (S2) | Verified through UI Automation. NVDA and Narrator checks pending | VoiceOver not tested | Orca not tested |
| Printing (S3) | Prototyped: native dialog, worker renders | Not started (estimated 2–5 days) | Not started (estimated 2–3 days) |
| Packages (S6) | MSIX installs and launches. Test certificate only | DMG installs and launches. Signed ad hoc, not notarised, and Gatekeeper rejects it | .deb installs and launches on Ubuntu 22.04, 24.04 and 26.04 and Debian 12 and 13; the AppImage launches on Ubuntu 26.04. The app is linked in an Ubuntu 22.04 container, so both need glibc 2.34 at most (findings 53 and 54) |
| Worker resource limits | Memory cap: the Job Object refuses allocations over it | Memory cap: the worker is stopped when its footprint goes over (checked every 250 ms) | Memory cap: `RLIMIT_DATA`, which the worker sets on itself, refuses allocations over it |
| No network use while reading | Not checked | Not checked | Checked in CI under `strace`: no IP socket while opening and rendering (first run 2026-11-06), or searching the whole document (from 2026-11-07) |
| Worker OS sandbox | None | None | None |
| Architectures built | x64 (arm64 not built) | arm64 (x64 not built) | x64 (arm64 not built) |
| **Supported** | **No** | **No** | **No** |

A platform is declared supported only when PRD §6's conditions are met: a clean CI build, automated tests, a native smoke test, a documented package, and platform-appropriate file dialogs, printing, keyboard conventions and accessibility testing.

## 4.1 Core reader

| Capability | Release | Status | Notes |
|---|---|---|---|
| Open local PDF files | v1 | Prototyped | From the command line or the native Open dialog. Parsed only in the worker. Close Document (Ctrl+W) closes it and ends its worker; a document closed and reopened is unchanged, and its file is never written to |
| Multiple documents and tabs | v1 | Prototyped | Each document opens in its own tab, with its own history, zoom and place; Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+W (Q30) |
| Single-page, continuous, facing-page and presentation modes | v1 | Partly prototyped | Continuous, with View, Page Layout: One Page, Two Pages, and Two Pages with Cover; spreads centred at a middle spine, fits fitting a whole spread, Next and Previous moving a row, "Pages 3–4 of 60" (Q40). Full screen (View, Full Screen, F11) shows one page fitted to the screen, the arrow keys moving by page, Escape or a button to leave (Q41). Single-page (non-scrolling) mode and timed or transition presentations are not started |
| Zoom | v1 | Prototyped | Documents open at Automatic: the page's width fitted, up to actual size, kept fitted as the window or panels change (Q54). Zoom out and in buttons, a zoom menu, Ctrl + wheel, and Ctrl + plus or minus, from 10% to 1,600%. Performance measured at 25–800% (S1) |
| Fit to width, fit to page, rotation | v1 | Prototyped (fit width, fit page and actual size; rotation not started) | Buttons, and Ctrl+2, Ctrl+0 and Ctrl+1. A fit is kept as the window is resized |
| Page navigation | v1 | Prototyped | Previous and next buttons, a page number box (Ctrl+G; Enter goes to the page), scroll bars, the scroll wheel across pages, the arrow keys, Page Down and Page Up, Home and End, Left and Right for the previous and next page (Q68); F7 for reading line by line, on by itself with a screen reader |
| Search with next, previous and match counts | v1 | Prototyped | A find box over the page (Ctrl+F; Q50) with next and previous, match case, whole words, and "Match N of M". Matches are highlighted, the current one with an outline. The whole document is searched from the page in view, one page per worker request, so rendering is not held up: 2,000 pages in 1.8–3.4 s in the installed packages in CI, on all three OSes. It carries on after a worker crash. Text in hidden layers is not matched. The Search Results panel lists every match with its line (Q64). Not yet checked with a screen reader, and keyboard shortcuts are not tested automatically |
| Select and copy text | v1 | Prototyped | Drag to select, across pages too; double-click selects a word; Ctrl+A selects the page in view (decisions for review, D5); Ctrl+C or the Copy context menu copies. Copying honours the document's permission (D1), and text in hidden layers cannot be selected. With nothing selected, Ctrl+C copies the focused reading line, for keyboard and screen-reader users. No keyboard selection (Shift+arrows) yet |
| Thumbnails, bookmarks, outline, attachments panel | v1 | Prototyped (thumbnails, outline, bookmark editing) | Panels opened from the rail at the left (Q50): Pages and Outline tabs. Pages: page thumbnails, rendered by the worker at small size and only while in view (2,000 pages: three items exist at a time); choosing one goes to it, Ctrl and Shift select several. Outline: choosing an entry goes to its page and position; links to websites are listed, never followed; looping or very deep outlines are read safely. Attachments: Document, Attachments… lists the document's attached files and those in comments, and saves the one chosen, never opening it; programs and scripts are saved only after a warning, and saved files carry Windows' mark of the web (Q37). Attach File… adds files from the device and Remove takes one out of the document's list, each with Undo (Q57) |
| Document properties and metadata | v1 | Prototyped | A Document Properties dialog (Ctrl+D): file size, pages, page size, PDF version, the document information keys, dates in the reader's format, whether it is tagged, and, when encrypted, its permissions. Read by PDFium in the worker. **Edit Details…** changes the title, author, subject and keywords, in the document information and the XMP metadata together, with Undo; it honours the permission to modify and keeps encryption. Poppler's pdfinfo, an independent reader, reads the new details from both, in CI on Linux (roadmap gate; passed at `4a4d154`) |
| Print preview | v1 | Prototyped (Windows) | fiypdf's own Print window: printer and its properties, copies, pages, orientation, size, and a preview of each sheet as it prints (Q55) |
| Printing | v1 | Prototyped (Windows) | Text prints as outlines, at about 1 s per page (finding 21) |
| Tabs for several documents | v1 | Prototyped | Opening a document adds a tab; one already open is shown instead. Each tab keeps its own worker, versions, undo, zoom and place; unsaved tabs are marked and asked about on closing or quitting. Ctrl+Tab and Ctrl+Shift+Tab switch, Ctrl+W or Ctrl+F4 closes. Screen readers hear the strip as a list (Avalonia's tab strip) |
| Recently opened files | v1 | Prototyped | Open Recent lists the last 10 documents, newest first; Clear recent history forgets them. Only paths are kept, in a local file (decisions for review, D8). A document that has gone gets the usual message and leaves the list. Preferences can turn it off, which clears it |
| Password-protected documents | v1 | Prototyped | A password prompt (copy rules §6) that stays open after a wrong password and says so. The password is kept in memory only while the document is open, so a restarted worker can reopen it; it is never logged or saved (decisions for review, D2) |
| Clear error messages | v1 | Prototyped | Messages for unreadable files and worker restarts, from the UI copy rules |
| Light and dark themes | v1 | Prototyped | Preferences, Appearance: as Windows is set, light or dark; pages stay white. Mica behind the toolbars on Windows 11 (Q49) |

## 4.2 Annotation and review

| Capability | Release | Status | Notes |
|---|---|---|---|
| Highlight, underline, strikethrough | v1 | Prototyped | Highlight, Underline and Strikethrough mark the selected text, or the line being read with the keyboard. Written by qpdf with their own appearance streams, so every viewer draws them alike; highlights multiply with the page, so the text stays readable. Rendering and text extraction are checked after each change. Annotate, Squiggly Underline marks text the same way (Q45). Colours come from the Comment colour list |
| Sticky notes and text comments | v1 | Prototyped | Add Note… places a note beside the selected text or near the top-left of the page in view, upright on a rotated page. Any comment's text can be added, changed or removed from the Comments tab |
| Freehand drawing; rectangles and ellipses | v1 | Prototyped | Draw (edit bar) and the Annotate menu: Rectangle and Ellipse go round the selected text or the line being read, or are drawn by a drag, placed by a click or by Enter; Freehand collects strokes on a page into one drawing, added with Enter or Finish Drawing, or before anything that reads or leaves the document. Written by qpdf as square, circle and ink annotations with appearance streams; checked with PDFium on turned pages and drawn by Poppler in CI. Moving and resizing them is not started (Q32) |
| Text boxes; stamps | v1 | Partly prototyped | Text boxes: Draw, Text Box… places one by a click, a drag or Enter, and asks for its text; Edit Comment… changes it and draws it again. Black Helvetica, 12 points, wrapped at words, in a border of the comment colour; only the letters of Western European languages, as the font is not embedded, and other text is refused where it is typed (Q33). Checked with PDFium on turned pages and drawn by Poppler in CI. Font size, fill and colour changes are not offered yet. Stamps: Draw, Stamp places Approved, Not Approved, Draft, Final, Confidential or For Comment by a click or Enter, each with its standard name and its own colour (Q34); no stamps with names or dates, custom or image stamps yet |
| Colour, opacity and thickness | v1 | Partly prototyped | A Comment colour list sets the colour of new comments: Standard, Yellow, Green, Blue, Pink or Red, with a light shade for highlights and notes and a dark one for lines. Change Colour in the Comments tab gives a highlight, underline, strikethrough, note, rectangle, ellipse or drawing another colour, redrawn from its own positions, so comments from other applications can be recoloured too. Drawings use the colour's dark shade; Line Width offers 1, 2, 4 or 8 points (Q45). Opacity is not started |
| Sign with a drawn or typed signature | v1 | Prototyped | Protect, Sign…: draw or type, click to place; a stamp that moves and resizes; remembered on this device only if asked (Q56) |
| Select, move, resize, edit and delete annotations | v1 | Partly prototyped | Rectangles, ellipses, drawings, text boxes and stamps resize by their handles on the page or with Resize… in the Comments panel (Q54). | The Comments tab lists every comment (kind, page, marked text, comment, author, date), goes to and outlines the one chosen, edits its text and deletes it (Delete key too), with Undo. Links, form fields and pop-ups are not touched. On the page, a comment is chosen by pressing on it and moved by dragging; Move… does the same by typed distances (Q38). Highlights and other marked text do not move. Resizing is not started |
| Annotation visibility | v1 | Prototyped | View, Hide Comments draws the pages without their comments, form fields kept (Q81) |
| Replies, review status and a comment summary | v1 | Prototyped | Reply… and Set Status in the Comments panel, written as Acrobat does (/IRT, /State); threads listed; deleted with their comment; Summarize Comments makes a PDF (Q81) |
| Save and reopen without loss; flatten on request | v1 | Partly prototyped | Comments survive save and reopen cycles, with the document's encryption and its permission to comment honoured; tested through qpdf and PDFium, and drawn by Poppler, an independent viewer, in CI on Linux (roadmap gate; passed at `4a4d154`). Annotate, Flatten Comments… draws every visible comment into its page and removes it, with Undo, keeping encryption; checked page by page against the unflattened rendering with PDFium on turned pages, and with Poppler in CI (Q39) |
| Lines, arrows, polygons, polylines; callouts | v2 | Partly prototyped | Lines, arrows and callouts (Q80): drawn by a drag, a click or Enter; moved, recoloured, deleted; a callout's text edited and its box resized keep its pointer. Polygons and polylines are not started |
| Import and export (FDF, XFDF) | v2 | Not started | PDFium does not support these formats |

## 4.3 Page organisation

| Capability | Release | Status | Notes |
|---|---|---|---|
| Insert pages from another PDF | v1 | Prototyped | Insert… in the Pages tab adds another PDF's pages after the selection, asking for its password if it has one. Its permissions are honoured too |
| Delete, rotate, reorder, duplicate pages | v1 | Prototyped | Rotate Left, Rotate Right and Delete Page act on the pages selected in the Pages tab, or the page in view. Move Up and Move Down reorder the selection; there is no drag and drop yet. Duplicate adds copies after the selection. Encryption is kept; a document whose permissions forbid assembly is refused unless opened with its owner password |
| Re-wrap a paragraph after editing its text | v1 | Deferred | Q74: lines are not re-wrapped; a changed line that now reaches past the text's right edge is reported, with Undo. Re-wrapping needs its own design and test corpus |
| Create PDF from Word, Excel and PowerPoint files | v1 | Prototyped | Opening an Office file (Open, Create PDF from Office File…, drop) makes a new unsaved PDF with the installed Microsoft Office (Windows) or LibreOffice (any system), macros forced off (Q73). Needs one of them installed; not yet: converting several files at once, PDF to Word |
| Compare two versions of a document | v1 | Prototyped | File, Compare with Older Version… (Q72): word by word (lines first, then words, Myers), marked on the pages in colour and listed in words in a Compare window; choose a difference to go to it; copy the list. Text only: pictures, layout and formatting are not compared; no side-by-side view or PDF report yet |
| Recognize text in scanned pages (OCR) | v1 | Prototyped | Edit, Recognize Text (OCR)… (Q71): Windows' own recognizer, offline, in the reader's installed languages; pages without text only; an invisible, searchable text layer with an embedded font; a new version with Undo; a hint when a scanned document opens. Windows only; not yet: straightening skewed scans, recognizing pages that have unreadable text, a cancel button while it runs |
| Export to Word (.docx) | v1 | Prototyped | File, Export to Word… (Q79): LibreOffice when installed, else fiypdf's own export (paragraphs, sizes, bold, italic, pictures, page breaks); opened in the word processor. Not kept: columns, tables, exact layout, fonts; Word itself is not used (it asks before converting a PDF) |
| Edit PDF: click text to edit, add text, add images | v1 | Prototyped | The Edit tool set (Q78): click a line to edit it (Q61's engine), Add Text (text box), Add Image… (a movable picture, made part of the page by Flatten), Recognize Text…. Not yet: moving or resizing the page's own text blocks and images, re-wrapping paragraphs (Q74) |
| Sign with a picture of a signature | v1 | Prototyped | Sign, Image (Q77): a photo or scan, its paper made see-through, cut to the ink; placed, moved, resized and deleted like a drawn signature; can be remembered on this device |
| Compress PDF (reduce file size) | v1 | Prototyped | File, Compress PDF… (Q70): keep picture quality, balanced (150 ppi) or smallest (96 ppi); streams packed with Flate at its smallest, object streams (not for PDF/A-1), thumbnails dropped, safe pictures resampled to JPEG; every change kept only if smaller; saved as a compressed copy under a new name and opened in its own tab, the original unchanged (Q76). Not yet: resampling by where each picture is shown, fonts subset again, CMYK and JPEG 2000 pictures |
| Sign with a certificate (PAdES B-B) | v1 | Prototyped | Protect, Sign with Certificate… (Q67): personal-store or .pfx certificates, shown or not shown, incremental update, private key kept in the app; checked by fiypdf's verifier and by OpenSSL. No time-stamp or revocation data (offline); password-protected documents not yet |
| Create PDF from images; insert images as pages | v1 | Prototyped | Pages, Create PDF from Images…; Insert Pages… and drops on the Pages panel take images (Q63). JPEGs go in untouched, turned by their EXIF orientation; other images are decoded and stored losslessly. Office documents are not converted |
| Page numbers, headers and footers, watermarks | v1 | Prototyped | Pages, Add Page Numbers…, Header & Footer…, Watermark… (Q62): text on every page in a standard font, a new content stream per page, the page's own untouched; with Undo |
| Extract, split, merge; insert blank pages; export pages | v1 | Prototyped | Extract… saves the selected pages as a new PDF without changing the document. Insert Blank Page adds one after the selection. Merge PDFs… combines files in the order chosen into a new file, starting from the open document, and says how the result will be protected; other files' outlines and forms are not merged yet. Split PDF… divides the document every N pages or at each top-level bookmark into a chosen folder, never replacing a file, and reports a partial failure with what was saved |
| Undo and redo; preview changes | v1 | Prototyped | Undo and Redo (Ctrl+Z, Ctrl+Y) keep 20 earlier versions. Each change is shown as soon as it is made; the file is not touched until it is saved |
| Save to a new file by default for destructive operations | v1 | Prototyped | Save a Copy (Ctrl+Shift+S) suggests "<name> (edited).pdf". It writes a temporary file, flushes it to disk, compares it with the document, then replaces the target in one step. Closing, opening another document or quitting with unsaved changes asks "Save your changes?" |

## 4.4 Create and convert

| Capability | Release | Status | Notes |
|---|---|---|---|
| Create PDFs from images | v1 | Prototyped | Images to PDF, and images opened or dropped (Q63) |
| Create PDFs from office documents through a user-installed LibreOffice | v1 | Prototyped | Microsoft Office or LibreOffice, whichever is installed; neither is bundled (Q73) |
| Export pages to images; export text | v1 | Partly prototyped | File, Export Pages as Images… saves PNG images of all, selected or the current page at 72, 150 or 300 dpi into a folder, never replacing a file. Ordinary pages are one render; very large ones are tiled. Exporting text is not started |
| Convert scanned documents through OCR | v1 | Prototyped | Recognize Text (Q71); see 4.6 |
| Batch processing | v1 | Not started | — |

## 4.5 Editing

| Capability | Release | Status | Notes |
|---|---|---|---|
| Edit title, author, subject, keywords | v1 | Prototyped (no user interface) | Through qpdf's object API, in the worker, with Unicode checked by PDFium (S4) |
| Add images to pages | v1 | Prototyped | Add Image… in the Edit tool set (Q78) |
| Explain why content cannot be edited; offer Save As | v1 | Partly prototyped | A click on words that are part of a picture says so, and points to Recognize Text (Q78); Edit Text's own refusals explain themselves (Q61) |
| Replace or delete existing images | v2 | Not started | — |
| Replace text within one text object, no reflow | v2 | Prototyped (ahead of plan) | Edit Text (Ctrl+E; Q61) changes the selected text on one line in place, with the same engine. Find and Replace (Ctrl+H; Q58): Replace and Replace All with Find's matching, each with Undo. Only the text operators that change are rewritten, in the same font; the rest of the line follows the replacement, nothing else on the page moves; letters a subset font lacks come from a standard font; every change is read back by PDFium and a page that does not check out is left as it was. Not: text not shown (scans' recognized text), form XObjects, Type 3 fonts, vertical text, matches across lines; no paragraph re-wrapping |
| Paragraph editing with reflow | Later | Not started | — |

## 4.6 OCR

| Capability | Release | Status | Notes |
|---|---|---|---|
| Detect scanned pages; OCR with an invisible text layer | v1 | Prototyped | Windows' own recognizer instead of Tesseract, so nothing is bundled or downloaded; a scanned document says so when opened (Q71) |
| Several languages, downloaded only with consent | v1 | Partly prototyped | The languages Windows has installed; adding one is done in Windows Settings, by the reader (Q71) |
| Progress, cancellation, error details; local processing | v1 | Partly prototyped | Local, with progress page by page and clear errors (Q71); no cancel button yet |
| Review and correct OCR results | v2 | Not started | — |

## 4.7 Security and document protection

| Capability | Release | Status | Notes |
|---|---|---|---|
| Open password-protected PDFs | v1 | Prototyped | See 4.1 |
| AES-256 encryption and permissions | v1 | Prototyped (no user interface) | Through qpdf, in the worker. Verified on all three OSes, with PDFium refusing wrong passwords (S4) |
| Metadata sanitisation workflow | v1 | Prototyped | Document, Remove Hidden Information…: details and private data, attached files, comments, and scripts and actions, each found and counted, removed as chosen with Undo, keeping encryption (Q43). Hidden text in page content and hidden layers are not handled yet. The redaction scrub removes document-level metadata (S5) |
| Redaction (rasterise, rewrite, scrub, verify) | v1 | Prototyped | Every canary removed; every negative control rejected; all three OSes (S5; ADR-0006). Runs in the worker. In the app (Q60): mark text, areas or search results; Apply Redactions… explains what is lost, asks, rebuilds and checks; a new version with Undo; password-protected documents only with permission. Marks are /Redact annotations in the document (Q75): undone with Undo, moved, resized and deleted like comments, kept when saved, not printed |
| Redaction that keeps vector content and text | Later | Not started | A glyph-level probe works for some fonts (finding 36) |
| Warn about embedded files, suspicious links, active content | v1 | Prototyped | On opening, qpdf looks through the document's structure in the worker; a bar says what it holds that never runs or opens here (scripts, attached files, actions opening other files or programs, forms that send data, XFA forms, media), with Details… and Dismiss (Q36). Links are confirmed one by one when followed (Q35) |
| Never execute embedded files, scripts or links automatically | v1 | Prototyped (by design) | The PDFium build has no JavaScript engine. Links are followed only when the reader clicks or activates one: to a page here, or to a web or email address after confirming. Links to files, programs and scripts are never followed (Q35). Attachments are not opened at all |
| Confirm before opening external links | v1 | Prototyped | "Open this link?" names the website or recipient on its own and shows the full address in ASCII; Cancel is the default. Only http, https and mailto, without a user name before the website (Q35) |
| Warn when an edit will invalidate a signature | v1 | Prototyped | "Change a signed document?" before the first change to a signed document, Cancel the default (Q42) |

## 4.8 Digital signatures

| Capability | Release | Status | Notes |
|---|---|---|---|
| List signatures; check byte-range integrity | v1 | Prototyped | Document, Signatures…: each signature's signer, time, reason and state; the byte range checked, the digest against the signed attributes, and RSA or ECDSA against the certificate, in the worker; tested with signatures made by OpenSSL (Q42) |
| Report revisions added after signing | v1 | Partly prototyped | "Intact, but the document was changed after this signature" when bytes follow the signed range; View Signed Version opens the revision that was signed in a new tab, to compare (Q44). A list of what later revisions changed is not shown yet (Q42) |
| Show signer certificate details | v1 | Partly prototyped | The signer and issuer names and the validity dates; the full certificate is not shown yet (Q42) |
| Show trust, revocation and timestamp as "Not evaluated" | v1 | Prototyped | The Signatures dialog says first that trust, revocation and timestamps are not checked, and a timestamp is reported as not checked (Q42) |
| Validate chain, revocation, timestamps; DocMDP and FieldMDP analysis | v2 | Not started | — |
| PAdES B-B and B-T signing | v2 | Partly prototyped | B-B (Q67); B-T needs a time-stamp server, which would break working offline: the maintainer's decision |
| Long-term validation | Later | Not started | — |

## 4.9 Accessibility and standards

| Capability | Release | Status | Notes |
|---|---|---|---|
| Keyboard navigation and accessible controls | v1 | Prototyped (reader keys) | Reading keys and standard buttons only |
| Windows contrast themes | v1 | Prototyped | fiypdf's own colours become the contrast theme's; Fluent's control fills are not all covered yet, to be checked in phase 5 of docs/fiypdf-plan.md (Q49) |
| Colour contrast | v1 | Prototyped | Every text, control and state colour in both themes is tested against WCAG 2.2 AA (`PaletteTests`; Q49) |
| Screen-reader access to document text | v1 goal | Prototyped (Windows) | A focusable element per line. Verified with UI Automation; real screen readers pending (S2). No "say all", character navigation or selection (finding 17). Tagged pages are read in their structure order; untagged pages in the order the file draws them (finding 16). Text in layers that are off by default is not read, except in a few rare structures (finding 32) |
| Basic tagged-PDF checks | v1 | Not started | — |
| PDF/A and PDF/UA validation with veraPDF (optional) | v1 | Not started | Machine checks only; needs Java |
| Font diagnostics, reading-order inspection, simple PDF/A conversion | v2 | Not started | — |
| Tag remediation | Later | Not started | — |
| PDF/X preflight | Excluded | — | No open-source validator exists |

## 4.10 Automation

| Capability | Release | Status | Notes |
|---|---|---|---|
| Command-line interface: page operations, OCR, encryption, redaction | v1 | Not started | The worker's `--self-test` is a CI check, not a user command |
| Batch operations, structured logs, exit codes, safe overwrite | v1 | Not started | — |
| API or plugin boundary | Later | Not started | — |

## 4.11 Optional AI features

| Capability | Release | Status | Notes |
|---|---|---|---|
| Local question-answering, summaries, semantic search | Later | Not started | Optional and off by default if ever built (PRD §4.11) |

## 4.12 Forms

| Capability | Release | Status | Notes |
|---|---|---|---|
| Fill text fields, checkboxes, radio buttons and lists; save; flatten | v1 | Prototyped | Form panel and page clicks (Q59): text (several lines, password), check boxes, radio groups, drop-down lists and lists, read-only shown and refused, each change a new version with Undo, saved as an incremental update by PDFium's form engine, which draws the new appearances. Fields are now drawn on screen, in thumbnails, exported images and print (they were not before). Scripted and XFA forms are detected and explained. Flatten Form… makes the fields part of the pages, signature fields aside (Q66). Not yet: typing a new entry into an editable drop-down |
| Detect scripted forms and explain that scripts do not run | v1 | Not started | The PDFium build has no JavaScript engine |
| Create and edit form fields | v2 | Partly prototyped | Prepare Form (Q82): text fields, check boxes, radio groups, dropdowns and signature fields added by a drag or a click and named, and removed; not yet moved or resized afterwards, or detected automatically |
| XFA forms | Later | Not started | To be detected and explained, not supported |

## Not supported in v1
From PRD §5. The product will say so where a user meets these cases:
- editing existing text, and paragraph reflow
- redaction that keeps vector content and text on affected pages
- digital signing, and validation of certificate chains, revocation, timestamps or long-term signatures
- form-field authoring, form JavaScript, and XFA forms
- PDF/A conversion, tag remediation, and PDF/X preflight
- office conversion without a user-installed LibreOffice
- Flathub distribution
- legal certification of signatures, and any claim of PDF/A, PDF/UA, PDF/X or regulatory compliance without evidence
