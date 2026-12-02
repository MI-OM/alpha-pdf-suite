# fiypdf — UI Copy and Product Rules

## 1. Brand and identity

Product name: **fiypdf**, always in lowercase, even at the start of a sentence (chosen 2026-12-01; decisions for review, Q46). Before a public release, the maintainer checks trademark databases and domain availability for it. "Alpha PDF Suite" was the working name until then; an unrelated commercial product named "AlphaPDF" exists, which is why it was replaced.

- **Window title:** the document's name, then the product: "contract.pdf – fiypdf". With no document open: "fiypdf".
- **Mark:** the teal tile with a folded corner and a lowercase f (`assets/brand/fiypdf-mark.svg`; Q48).
- **Installer** (Q47): "fiypdf" in the Start menu, with the comment "Read, mark up and organise PDF documents"; "fiypdf (preview)" in Settings, Apps; the PDF class is named "PDF document". After uninstalling with a window: "fiypdf has been removed. Your settings and list of recent documents are kept in C:\Users\…\AppData\Roaming\fiypdf. Delete that folder to remove them too." Inno Setup's own English pages say the rest.

### Short description

A free, open-source PDF application for reading, organizing, annotating, editing, converting, and protecting documents on Windows, macOS, and Linux.

### Tagline candidates

- Your documents. Your device. Your freedom.
- A complete PDF workspace, built in the open.
- Powerful PDF tools. No subscriptions. No lock-in.

Do not use Adobe branding or imitate its distinctive product identity.

## 2. First launch

### Welcome screen

**Heading:** Welcome to your PDF workspace

**Body:** Open, read, organize, and work with PDF documents on your device. Your documents stay local unless you choose an action that requires an external service.

**Primary button:** Open a PDF

**Secondary button:** Learn the basics

**Privacy note:** No account is required to use the core application.

### Empty workspace

**Heading:** Start with a document

**Body:** Open a PDF from your device to begin reading, searching, annotating, or organizing its pages.

**Primary button:** Open PDF

**Secondary action:** Open recent documents

If no recent documents exist, hide the recent-documents action or show an empty-state explanation.

**As built (2026-12-01, for review):** one screen serves both, shown whenever no document is open: the heading "Start with a document", the body above, an "Open PDF…" button, a "Recent documents" list (each entry opens its document; "Documents you open will be listed here." when there are none), and the welcome screen's privacy promise as "Your documents stay on this device. No account is needed, and nothing is sent anywhere." "Learn the basics" waits for a user guide.

**As built for fiypdf (2026-12-01, for review; decisions for review, Q51):** the mark beside the heading "Open a PDF to get started"; the button "Open PDF…" with "Ctrl+O"; "or drop a PDF anywhere in this window"; a card headed "Recent" with "Clear list" ("Forget every document in this list. The documents themselves are not touched."), and for each document its name, its folder, and a button "Remove report.pdf from the list" ("Remove from the list. The document itself is not touched."); messages "Removed report.pdf from the list." and "The recent documents list is cleared."; with none, "Documents you open will be listed here."; then "Your documents stay on this device. No account is needed, and nothing is sent anywhere. This list keeps only names and locations, never pictures of your documents."

## 3. Main navigation

Suggested menu structure:

### File
- Open PDF…
- Open Recent
- Save
- Save As…
- Export…
- Print…
- Document Properties
- Close Document
- Quit

**As built (2026-12-01, for review):** File, Edit, View, Document, Annotate and Help menus with access keys, listing only commands that exist; items that need a document are unavailable without one. Platform words: "Exit" on Windows, "Quit" on macOS. Document has Rotate Left, Rotate Right, Delete Page, Duplicate Pages, Insert Blank Page, Insert Pages…, Extract Pages…, Merge PDFs…, Edit Details… and Document Properties. Annotate adds Show Comments. Help has Report a Bug, Report a Security Vulnerability and About; the first two open the project's pages in the browser.

Only display Save when the current document or supported changes can be saved. Use context-aware labels when annotation state and document state differ.

### Edit
- Undo
- Redo
- Cut
- Copy
- Paste
- Select All
- Find…
- Preferences

Do not enable editing commands that the current selection or document cannot support.

### View
- Zoom In
- Zoom Out
- Fit Page
- Fit Width
- Actual Size
- Single Page
- Continuous
- Facing Pages
- Show Thumbnails
- Show Document Outline
- Full Screen

### Document
- Rotate Page
- Extract Pages…
- Insert Pages…
- Reorder Pages…
- Merge PDFs…
- Split PDF…
- Document Properties

### Annotate
- Highlight
- Underline
- Strikethrough
- Add Note
- Text Box
- Draw
- Shapes
- Show/Hide Annotations

### Tools
- OCR…
- Convert…
- Redact…
- Sanitize Document…
- Inspect Signatures…
- Form Tools

Only show or enable tools implemented in the current build.

### Help
- Keyboard Shortcuts
- User Guide
- Known Limitations
- Report a Bug
- Report a Security Vulnerability
- About

Security reporting should not expose confidential vulnerability details in a public issue tracker.

## 4. Reader toolbar

Suggested actions:
- Sidebar toggle.
- Previous/next page.
- Current page / total pages.
- Zoom out/in.
- Zoom preset.
- Search.
- Select tool.
- Hand/pan tool.
- Annotation tool selector.
- Print.
- More actions.

**As built (2026-12-01, for review; decisions for review, Q26):** two rows under the menu bar.
- **First row:** Open PDF…, Save a Copy…, Print… | Undo, Redo | Highlight, Underline, Strikethrough, Add Note…, the Comment colour list.
- **Second row:** Sidebar, Search | Previous, the page number, Next | zoom out, zoom in, Fit Width, Fit Page, Actual Size.
- Rotate Left, Rotate Right and Delete moved to the Pages tab; Open Recent, Merge PDFs…, Close Document and Document Properties are in the File menu. Each tooltip names its shortcut.

Tooltips:
- “Show or hide the document sidebar”
- “Go to the previous page”
- “Go to the next page”
- “Zoom out”
- “Zoom in”
- “Search this document”
- “Print this document”
- “Choose a tool”

## 4a. Status bar (proposed 2026-12-01, for review)

A bar along the bottom of the window. On the left, messages (confirmations, refusals and errors), which screen readers announce as they appear. On the right, the document's name, "(edited, not saved)" when it has unsaved changes, its page and its zoom, which are not announced, so scrolling is not read out. "No document open." when there is none.

## 4b. Document tabs (proposed 2026-12-01, for review)

A strip above the document, one tab per open document, named by its file; "<name> •" when it has changes not saved ("<name>, edited, not saved" to screen readers). Each tab has a close button, "×", named "Close <name>", with the tooltip "Close <name> (Ctrl+W)". View has Next Document (Ctrl+Tab) and Previous Document (Ctrl+Shift+Tab). Closing a tab with unsaved changes asks "Save your changes?" (§7); quitting asks for each such document in turn.

## 5. Search panel

**Heading:** Find in document

**Placeholder:** Enter a word or phrase

**Controls:**
- Previous match
- Next match
- Match case
- Whole words

**Empty state:** Enter a word or phrase to search this document.

**No results:** No matches found. Try another search term or change the search options.

**Search limitation:** Some scanned documents contain images instead of searchable text. Run OCR to make supported scanned pages searchable.

Do not promise OCR will always recognize every word correctly. Show the search limitation only once the build has OCR (§3, Tools).

**Proposed for the Milestone 1 search bar (2026-11-07), for review:**
- Position: Match 3 of 12.
- While searching: Match 3 of 12 so far. Searching… (or "12 matches so far. Searching…" before the position is known)
- No document: Open a PDF to search it.
- Pages that failed: 2 pages could not be searched.
- Stopped: The search stopped because the rendering process stopped. 12 matches found. Search again to retry.
- Toolbar button: Search. Close button: Close, with the tooltip "Close the search bar".

## 5a. Document Properties (proposed 2026-11-07, for review)

**Heading:** Document Properties

**Rows:** File, File size, Pages, Page size, PDF version, Title, Author, Subject, Keywords, Created, Modified, Application, PDF producer, Tagged PDF, Security. For an encrypted document also: Printing, Copying text, Changing the document, Comments and form filling, Page assembly, each "Allowed" or "Not allowed".

**Missing value:** Not set

**Page size:** in inches and millimetres; when pages differ: "… on the first page; pages differ in size"

**Dates:** in the reader's own date format. A date that is not a valid PDF date is shown as the document wrote it.

**Messages:** "Open a PDF to see its properties." and "We couldn't read this document's properties."

**Buttons:** Edit Details… (§5h) and Close. When the document's permissions forbid changes, Edit Details… is unavailable and the dialog says: "This document's permissions do not allow changing its details."

## 5b. Copying text (proposed 2026-11-07, for review)

**Context menu:** Copy, Select All (the Edit menu's names, §3)

**Messages:**
- Copied the selected text.
- This document does not allow copying text.
- Select text to copy it.
- We couldn't copy the text.

## 5c. Document outline (proposed 2026-11-07, for review)

**Toolbar button:** Outline, with the tooltip "Show or hide the document sidebar" (§4)

**Heading:** Document outline

**No outline:** This document has no outline.

**An entry that goes nowhere in this document,** such as a link to a website: its title, then "(not a page in this document)". Choosing it does nothing; external links need the confirmation in §12.

## 5d. Recent documents (proposed 2026-11-07, for review)

**Toolbar button:** Open Recent (§3), with the tooltip "Open a recently opened document"

**Entries:** each file's name, with its full path as the tooltip

**Last entry:** Clear recent history (§14)

**Empty:** No recent documents, shown disabled (§2 allows hiding the action or explaining)

## 5e. Page editing and saving (proposed 2026-11-12, for review)

**Buttons:** Rotate Left, Rotate Right, Delete Page, Undo, Redo, Save a Copy… (the Document and Edit menus' names, §3; §7's "Save a copy")

**Status:** "<name> (edited, not saved)" while there are unsaved changes

**Messages:**
- Turned page 3 to the right. (or "to the left")
- Deleted page 3. Ctrl+Z undoes it.
- A document needs at least one page.
- This document does not allow changing its pages.
- We couldn't change the pages of this document.
- Saved a copy as <file name>.
- Open a PDF to save a copy of it.

**Suggested file name:** "<name> (edited).pdf"

**Delete Page asks nothing:** the change can be undone, and nothing is written until the reader saves. The strongest warning is kept for what cannot be undone (§8).

## 5f. Sidebar and page tools (proposed 2026-12-01, for review)

**Toolbar button:** Sidebar, with the tooltip "Show or hide the document sidebar" (§4). It replaces the Outline button.

**Tabs:** Pages, Outline, Comments (§5g)

**Page items:** named "Page N" for screen readers

**Pages tab tools:** Move Up, Move Down, Duplicate, Insert Blank Page, Insert…, Extract…

**Messages:**
- Moved page 3 earlier. (or "later"; "3 pages" for several)
- The selected pages are already first. (or "last")
- Inserted 4 pages from <file name>.
- Added a copy of page 3. Ctrl+Z undoes it. ("of 3 pages")
- Added a blank page after page 3. Ctrl+Z undoes it.
- Saved 3 pages as <file name>.

**Suggested name for extracted pages:** "<name> (pages 2-4).pdf", or "(page 2)"

## 5g. Comments (proposed 2026-12-01, for review)

**Edit bar buttons:** Highlight, Underline, Strikethrough, Add Note… (the Annotate menu's names, §3)

**Tooltips:**
- "Highlight the selected text, or the line being read" (likewise Underline, "Strike through")
- "Add a note beside the selected text, or on the page in view"

**Colour choice:** a list named "Comment colour", after Draw, with the tooltip "The colour of new highlights, underlines, strikethroughs, notes and drawings". Entries: Standard, Yellow, Green, Blue, Pink, Red, each a name with a swatch. Standard gives highlights and notes yellow, underlines green and strikethroughs red.

**Comments tab:** lists every comment in page order. Its tools are Edit Comment…, Delete (the Delete key too), Change Colour, a menu of the named colours for a highlight, underline, strikethrough or note, and Move… ("Move the selected comment to another place on its page. You can also drag it on the page"). Message: "Made the highlight on page 3 green. Ctrl+Z undoes it."

**Line width and squiggly underline (as built 2026-12-01, for review; decisions for review, Q45):** Draw, Line Width and Annotate, Line Width: Thin (1 pt), Medium (2 pt), Thick (4 pt), Heavy (8 pt), the one in use checked; message "Lines will be drawn thick (4 pt)." Annotate, Squiggly Underline; message "Underlined text on page 3 with a squiggle. Ctrl+Z undoes it."; with nothing to mark, "Select the text to underline with a squiggle first, or move to a line with the arrow keys."

**Flattening comments (as built 2026-12-01, for review; decisions for review, Q39):** Annotate, Flatten Comments…; heading "Flatten comments?", body "Comments become part of the pages. They can no longer be edited, moved or deleted, and other apps no longer list them as comments. Links and form fields are not changed. Undo takes it back until you close the document.", buttons Flatten and Cancel, Cancel the default. Messages: "Flattened 3 comments into the pages. Ctrl+Z undoes it." (with "; 2 hidden or without a drawing were left as they were" when so); "There are no comments to flatten."; "This document's permissions do not allow flattening its comments."; "We couldn't flatten this document's comments."

**Moving a comment (as built 2026-12-01, for review; decisions for review, Q38):** drag it on the page, or Move…: heading "Move Comment", "Where its top-left corner is on page 3, in millimetres. It stays on the page." (or inches), fields "From the left edge (mm)" and "From the top edge (mm)", buttons Move and Cancel. Message: "Moved the stamp on page 3. Ctrl+Z undoes it."

**Kinds, as listed:** Highlight, Underline, Strikethrough, Squiggly underline, Note, Text box, Drawing, Rectangle, Ellipse, Line, Shape, Stamp, Insertion mark, Attached file; anything else is "Comment".

**Entry, as shown:** "<kind> · page 3", then the marked text in quotation marks, the comment, and the author and date when the document has them.

**Entry, for screen readers:** "Highlight on page 3: “marked text”. Comment: <comment>. By <author>". A hidden comment adds "(hidden)".

**Dialogs:**
- Add Note: heading "Add Note", field "Comment", buttons Add Note and Cancel. Add Note needs some text.
- Edit Comment: heading "Edit Comment" ("Add Comment" when there is none yet), buttons Update Comment and Cancel. Emptying the field removes the comment's text.
- Both say: "Comments are saved with the document and can be read by anyone you share it with."

**Messages:**
- Highlighted text on page 3. Ctrl+Z undoes it. ("Underlined", "Struck through"; "on 2 pages")
- Select the text to highlight first, or move to a line with the arrow keys. ("underline", "strike through")
- Added a note on page 3. Ctrl+Z undoes it.
- Updated the comment. / Removed the comment's text.
- Deleted the highlight on page 3. Ctrl+Z undoes it.
- No comments in this document.
- This document does not allow adding or changing comments.
- We couldn't change the comments in this document.
- We couldn't read this document's comments.

**No confirmation before deleting a comment:** as for pages (§5e), it can be undone and nothing is written until the reader saves.

**Drawing (as built 2026-12-01, for review; decisions for review, Q32):**
- **Edit bar:** a Draw button, pressed while a tool is chosen, with a menu: Rectangle, Ellipse, Freehand, Text Box…, Stamp, Finish Drawing. Tooltip: "Draw a rectangle or an ellipse round the selected text, the line being read, or on the page; draw freehand; or add a text box or a stamp". The Annotate menu has Draw Rectangle, Draw Ellipse, Draw Freehand and Finish Drawing.
- **Colour:** the Comment colour list applies, in its dark shade; Standard draws in red. Its tooltip becomes "The colour of new highlights, underlines, strikethroughs, notes and drawings". Change Colour works on rectangles, ellipses and drawings too, with the tooltip "Give the selected comment or drawing another colour".
- **Messages:**
  - Drag on the page to draw a rectangle, or click to place one. Enter places one at the top left of the page in view. Escape cancels. ("an ellipse")
  - Draw on the page. Press Enter, or choose Freehand again, to add the drawing.
  - Added a rectangle on page 3. Ctrl+Z undoes it. ("an ellipse", "a drawing")
  - Took back the last stroke.
- **Keyboard Shortcuts** lists Enter ("With a drawing tool: add the freehand drawing, or place a rectangle or an ellipse") and Escape ("With a drawing tool: finish, keeping a freehand drawing").

**Text boxes (as built 2026-12-01, for review; decisions for review, Q33):**
- **Where:** Draw, Text Box…; Annotate, Add Text Box….
- **Message while placing:** "Click where the text box goes, or drag to set its width. Enter places it at the top left of the page in view. Escape cancels."
- **Dialog:** heading "Add Text Box" (editing: "Edit Text Box"), field "Text", buttons Add Text Box (Update Text Box) and Cancel, with "Press Enter for a new line. The text box shows this text on the page, and anyone you share the document with can read it." The button waits for some text.
- **Text it cannot show:** "A text box can show the letters of Western European languages only, for now. Remove: 中 文. A note (Add Note…) can hold any text." The button waits until they are gone.
- **Messages:** "Added a text box on page 3. Ctrl+Z undoes it." / "Updated the text box."
- In the Comments tab, Edit Comment… on a text box opens Edit Text Box; Change Colour is not offered for it yet.

**Stamps (as built 2026-12-01, for review; decisions for review, Q34):**
- **Where:** Draw, Stamp, and Annotate, Add Stamp, each a menu of Approved, Not Approved, Draft, Final, Confidential, For Comment.
- **Message while placing:** "Click where the Approved stamp goes. Enter places it at the top left of the page in view. Escape cancels."
- **Message:** "Added the Approved stamp on page 3. Ctrl+Z undoes it."
- **On the page:** the title in capitals ("NOT APPROVED"). **In the Comments tab:** "Stamp on page 3. Comment: Not Approved"; Change Colour is not offered for stamps.

## 5h. Editing document details (proposed 2026-12-01, for review)

**Heading:** Edit Document Details

**Body:** These details are saved in the document. Other applications show them, and anyone you share the document with can read them.

**Fields:** Title, Author, Subject, Keywords, with the hint "Separate keywords with commas."

**Buttons:** Update Details, Cancel. Updating with nothing changed closes the dialog and changes nothing.

**Messages:**
- Updated the document's details. Ctrl+Z undoes it.
- This document's permissions do not allow changing its details.
- We couldn't change this document's details, because its metadata could not be read. Nothing was changed.
- We couldn't change this document's details.

## 5i. Links in documents (as built 2026-12-01, for review; decisions for review, Q35)

**Confirmation:** heading "Open this link?"; body "It opens in your web browser, on the website example.com:" then the full address on its own line, or "It opens your email program to write to someone@example.com:"; buttons Open Link and Cancel, Cancel the default.

**A line being read with a link, for screen readers:** "Link to page 4. Press Enter to follow it." / "Link to example.com. …" / "Links to page 4, example.com. Press Enter to choose one." / "Link to something this app does not open."

**Several links on a line:** "Follow which link?", "This line has more than one link.", a button for each ("Page 4", "Example.com") and Cancel.

**Messages:**
- Went to page 4.
- Opened example.com in your web browser. / Opened your email program, to write to someone@example.com.
- This link was not followed: “javascript:alert(1)” is not a web or email address this app opens.
- This link was not followed. It would open another file or run something, which this app does not do.

## 5j. Content that does not run here (as built 2026-12-01, for review; decisions for review, Q36)

**Bar, under the tabs, announced politely to screen readers:** "This document has scripts and 2 attached files. For your safety, they do not run or open here." The list names, as found: scripts; an attached file or N attached files; links to other files or programs; forms that send data; an XFA form; sound, video or 3D content. One thing alone reads "it does not run or open here" unless it is plural.

**Buttons:** Details…, Attachments… (when there are attached files), Dismiss (named "Dismiss this notice" for screen readers).

**Details, heading "Content that does not run here",** one line for each kind found:
- Scripts do not run, so some buttons or form calculations may not work.
- Its attached file is not opened. You can save it with Attachments…. / Its 2 attached files are not opened. You can save them with Attachments….
- Links and actions that would open other files or programs are not followed.
- Its forms do not send anything to a website.
- Its XFA form cannot be shown here, so a page may only ask you to wait or to use another app.
- Sound, video and 3D content does not play.
- The document is too large to look through entirely, so it may hold more.

## 5k. Attachments (as built 2026-12-01, for review; decisions for review, Q37)

**Where:** Document, Attachments…; Attachments… on the notice bar.

**Dialog, heading "Attachments":** "Attached files are never opened here. You can save one, and open it yourself if you trust whoever sent you the document." or "This document has no attached files."; a list named "Attached files", each entry its name, size and where it is ("Attached to the document", "In a comment on page 2") and its description; buttons Save Attachment… and Close.

**For screen readers, each entry:** "factur-x.xml, 21 bytes, attached to the document. The invoice's data"

**Warning before a program or script, heading "Save a program or script?":** "“setup.exe” is a program, a script, or a file that can run one. Attached programs are a common way to spread harmful software. Save it only if you trust whoever sent you this document. It will not be opened." Buttons Save Anyway and Cancel, Cancel the default.

**Messages:**
- Saved factur-x.xml. It was not opened.
- “big.zip” is too large to save here (over 256 MB).
- We couldn't read “factur-x.xml” from the document. Nothing was saved.
- We couldn't read this document's attachments.

**Attach and remove (Q57), in the Attachments panel:** icon buttons Attach File… ("Attach a file from your device to this document"), Save Attachment… ("Save the chosen file. It is not opened.") and Remove ("Remove the chosen file from this document. A file in a comment goes with its comment."); also Protect, Attach File…. The file picker is titled "Attach files" and takes several.

- Attached “minutes.docx”. Ctrl+Z undoes it.
- Removed “factur-x.xml” from the attached files. Ctrl+Z undoes it.
- “video.mp4” is too large to attach here (over 64 MB).
- We couldn't read “minutes.docx”.
- We couldn't attach “minutes.docx”. / We couldn't remove “factur-x.xml”.
- This document's permissions do not allow attaching files. / This document's permissions do not allow removing attached files.

## 5l. Page layout (as built 2026-12-01, for review; decisions for review, Q40)

**Menu:** View, Page Layout: One Page, Two Pages, Two Pages with Cover; the one in use is checked.

**Messages:** "Showing one page at a time." / "Showing two pages side by side." / "Showing two pages side by side, the first page alone as a cover."

**Status bar:** "Page 3 of 60", or with two pages side by side "Pages 3–4 of 60".

**Full screen (decisions for review, Q41):** View, Full Screen (F11). Panel at the top: "Full screen. Press Esc to leave; arrow keys go from page to page." with a Leave Full Screen button. On leaving: "Left full screen at page 12." Keyboard Shortcuts lists "Full screen; again, or Escape, to leave" (F11) and "In full screen: next or previous page" (Right or Left arrow, Space, Page Down or Page Up).

## 5m. Signatures (as built 2026-12-01, for review; decisions for review, Q42)

**Notice bar:** "This document is signed; Signatures… shows whether it has changed since." (or "This document has 2 signatures; …"), with a Signatures… button.

**Dialog, heading "Signatures":** first "Signatures are checked only for changes. Whether to trust who signed is not checked here: certificates are not checked against trusted authorities, and revocation and timestamps are not checked." (or "This document has no signatures."); then each signature: "Signed by Test Signer." (or "Signature 2, by a signer it does not name."), "Signed Tuesday, 1 December 2026 12:00.", "Reason: Approved.", its state, "Certificate issued by Example CA, valid from 1/12/2026 to 31/12/2027.", and "It has a timestamp, which is not checked." when so.

**States:**
- Intact: the document has not changed since it was signed.
- Intact, but the document was changed after this signature.
- Broken: the signed part of the document has changed since it was signed.
- Broken: the signature does not match the document and its certificate.
- Not checked: its format (adbe.x509.rsa_sha1) is not one this app checks. (or: its byte range is not valid; its signature data could not be read; it does not include the signer's certificate; it uses a digest algorithm, or a signature algorithm, this app does not check)

**View Signed Version** (Q44), in the dialog, for a signature the document changed after: opens a tab "contract (signed version 1).pdf", with "Opened the document as it was when signed by Test Signer. It is not saved anywhere."

**Before the first change to a signed document,** heading "Change a signed document?": "This document has a signature. Any change makes a new version in which it no longer matches, so apps will show it as broken. The file you opened is not changed." Buttons Change It and Cancel, Cancel the default. Asked once for each open document.

## 5n. Remove Hidden Information (as built 2026-12-01, for review; decisions for review, Q43)

**Dialog, heading "Remove Hidden Information":** "Choose what to remove before you share this document. Undo takes it back until you close the document." Then four tick boxes, each with what it removes below it, and "(none found)" or a count:
- Document details and private data: "The title, author and other details, metadata, private data from the applications that made it, and page thumbnails."
- Attached files (2): "Files attached to the document or to its comments."
- Comments (7): "Highlights, notes, drawings, text boxes, stamps and other comments. Links and form fields stay." Unticked at first.
- Scripts and actions (1): "Scripts, and actions that open programs or other files, send data or play media. Links to pages and websites stay."

Buttons Remove (off until something is ticked) and Cancel.

**Messages:** "Removed the document's details and private data, 2 attached files and 1 script or action. Ctrl+Z undoes it." / "This document has no hidden information to remove." / "This document's permissions do not allow removing its hidden information." / "We couldn't remove this document's hidden information."

## 5r. Find and Replace (as built 2026-12-02, for review; decisions for review, Q58)

**Where:** Edit, Replace… (Ctrl+H); the toggle before the query in the find box, named "Show Replace" or "Hide Replace" with the tooltip "Show replace (Ctrl+H)".

**Replace row:** a box named "Replace with", then buttons Replace ("Replace the match shown, then show the next (Enter)") and Replace All ("Replace every match in this document"). Enter in "Replace with" is Replace.

**Messages, in the find box (announced) and the status bar:**
- Replaced 1 match. Ctrl+Z undoes it.
- Replaced 3 matches. 1 use a standard font for letters the document's font doesn't have. Ctrl+Z undoes it.
- Replaced 1 match. It uses a standard font for letters the document's font doesn't have. Ctrl+Z undoes it.
- …1 match in text that isn't shown, such as a scanned page's recognized text, was left.
- …2 matches couldn't be replaced, because of how the document sets that text.
- No matches for “total” to replace.
- That match is no longer there. Search again.
- The matches are in text that isn't shown, such as a scanned page's recognized text, so nothing was replaced.
- We couldn't replace “total” here, because of how the document sets that text. Nothing was changed.
- This document's permissions do not allow changing its text.
- Enter the word or phrase to replace. / Open a PDF to replace text in it.

**Edit Text (Q61):** Edit, Edit Text… (Ctrl+E), and "Edit Text…" in the page's context menu. Window "Edit Text", label "Text", hint "The new text takes the place of the old on its line, in the same font where it has the letters. The rest of the line moves to fit.", buttons Replace and Cancel; "The new text must be on one line." while it has a line break. Messages: "Select the text to edit, on one page, then choose Edit Text." / "Select text on one line to edit it." / "We couldn't find that text on its page to edit it." / "Changed the text. Ctrl+Z undoes it." / "Changed the text. It uses a standard font for letters the document's font doesn't have. Ctrl+Z undoes it." / "We couldn't change this text." When a changed line now reaches past the text's right edge (Q74), Edit Text and Replace add: "The changed line now reaches past the text's right edge, as fiypdf doesn't re-wrap paragraphs yet: shorten it, or undo." (or "3 changed lines now reach past the text's right edge, … shorten them, or undo.")

## 5s. Form panel (as built 2026-12-02, for review; decisions for review, Q59)

**Where:** the rail's Form button ("Show or hide form"); Protect, Fill In Form….

**Intro:** "Fill in the fields here, or click one on the page. Ctrl+Z undoes each change." Then, for a form with scripts: "This form uses scripts to calculate or check values. This application does not run form scripts, so calculated fields will not update automatically." Otherwise one of: "This document has no form to fill in." / "This form has no fields you can fill in here." / "This document contains an XFA form, which this application does not support. The form may not display or work correctly." / "Open a PDF to fill in its form."

**Fields:** under "Page 1" (a heading), each field's label, from its tooltip or else its name, with " (required)" or " (read-only)": a text box, check box, radio buttons (each named "<group>: <choice>"), drop-down list or list. A signature field: "<label>: a signature field. Protect, Sign… places a signature you draw or type."

**Messages:**
- This document has a form. Click a field, or open the Form panel, to fill it in.
- Filled in “Full name”. Ctrl+Z undoes it.
- We couldn't fill in “Full name”.
- “Full name” can't be filled in here.
- This document's permissions do not allow filling in its form.

**Flatten Form (Q66):** Protect, Flatten Form…; the Form panel's Flatten Form… ("Make the fields and their values part of the pages"). Dialog "Flatten form?": "The form's fields and what is in them become part of the pages. They can no longer be filled in or changed. Signature fields are not changed. Undo takes it back until you close the document." Buttons Flatten and Cancel, Cancel the default. Messages: "Flattened 8 form fields into the pages. Ctrl+Z undoes it." / "There is no form to flatten." / "We couldn't flatten this form." / "This document's permissions do not allow flattening its form."

## 5t. Redaction (as built 2026-12-02, for review; decisions for review, Q60)

**Where:** Protect tool set: Mark for Redaction ("Mark the selected text, or drag over an area, to redact"), Apply Redactions… ("Remove what is marked for good, and check the file"). Protect menu: Mark for Redaction, Mark Search Results for Redaction, Apply Redactions…, Clear Redaction Marks.

**Dialog, heading "Apply redactions?":** "This removes everything under the 3 marked areas for good: text, pictures and drawings. fiypdf then checks the file to be sure none of it is left." / "Pages with redactions become pictures, so their text can no longer be selected or searched. The redacted document also leaves out bookmarks, attached files, form fields, scripts and the document's details[, and its password]." / "Save a copy to keep it. Until then, Ctrl+Z undoes it." Buttons Apply Redactions and Cancel, Cancel the default.

**Messages:**
- Drag over what to redact, or click to mark an area 2 by 1 inches. Escape cancels.
- Marked an area for redaction on page 1. Drag it to move it, or its handles to resize it; Delete removes it, and Ctrl+Z undoes it. Protect, Apply Redactions… removes what is under it for good. (Q75)
- Marked 2 areas for redaction on 1 page. Protect, Apply Redactions… removes them for good; Ctrl+Z undoes the marking.
- Find the text to redact first, then mark the results. / Wait until the search has finished, then mark its results. / The search found nothing to mark.
- Mark what to redact first: Protect, Mark for Redaction.
- Cleared 3 redaction marks. Ctrl+Z undoes it. / There are no redaction marks to clear. / We couldn't read this document's redaction marks.
- Deleted the redaction mark on page 1. Ctrl+Z undoes it.
- Comments panel: "Redaction mark on page 1".
- Redacted 2 areas on 1 page, and checked that nothing under them is left in the file. Save a copy to keep it. Ctrl+Z undoes it.
- We couldn't redact this document safely: the check found something left under a marked area. Nothing was changed.
- We couldn't redact this document. Nothing was changed.
- This document's permissions do not allow changing it.

## 5u. Page numbers, headers and footers, watermarks (as built 2026-12-02, for review; decisions for review, Q62)

**Where:** Pages menu: Add Page Numbers…, Header & Footer…, Watermark…. Organize tool set: Page Numbers… ("Number every page, at the top or bottom"), Watermark… ("Put text such as CONFIDENTIAL across every page").

**Header & Footer / Add Page Numbers window:** "Type what goes at the top and bottom of every page. Leave a box empty for nothing there." Boxes named "Header, left" … "Footer, right"; Text size; Distance from the edges (0.25 in (6 mm), 0.5 in (13 mm), 0.75 in (19 mm), 1 in (25 mm)); Start numbering at. Note: "<<page>> is the page number, <<pages>> the number of pages, <<date>> today's date. Text is Helvetica, black; it goes on every page, over its content." Buttons Add and Cancel.

**Watermark window:** "Type the watermark's text, such as CONFIDENTIAL or DRAFT." Text, Size (Small, Medium, Large), Opacity (Light (25%), Strong (50%)), Direction (Diagonal, Across), Colour (Grey, Red, Blue). Note: "The watermark goes across the middle of every page, over its content, in Helvetica Bold." Buttons Add and Cancel.

**Messages:** "These characters can't be drawn in Helvetica: 第. Remove them to add the text." / "Added page numbers to 3 pages. Ctrl+Z undoes it." / "Added the header and footer to 3 pages. Ctrl+Z undoes it." / "Added the watermark “CONFIDENTIAL” to 3 pages. Ctrl+Z undoes it." / "We couldn't add page numbers." / "We couldn't add the watermark." / "This document's permissions do not allow changing it."

## 5v. Images into PDFs (as built 2026-12-02, for review; decisions for review, Q63)

**Where:** Pages, Create PDF from Images… (picker "Create a PDF from images", images only); Insert Pages… (picker "Insert pages from", PDFs and images); Open PDF… also lists "Images"; files dropped on the Pages panel are inserted; images dropped elsewhere make a new PDF.

**Messages:**
- Made a PDF of 3 images, one to a page. Save a copy to keep it.
- Inserted 3 pages from 3 images.
- Insert one PDF at a time, or one or more images.
- We couldn't read the image “scan.heic”. It may be damaged, too large, or of a kind fiypdf does not read.
- These images are too large to put in one PDF here (over 256 MB). Try fewer at a time.
- We couldn't make a PDF of these images.
- We couldn't read “photo.jpg”.

## 5w. Search Results panel (as built 2026-12-02, for review; decisions for review, Q64)

**Where:** List All in the find box ("List every match in the Search Results panel"); Edit, Search Results; the rail's Search Results button.

**Summary, announced:** "Find text (Ctrl+F) to list every match here." / "Searching for “total”… 12 matches so far." / "No matches for “total”." / "4 matches for “the”." / "1,234 matches for “a”. Showing the first 1,000."

**Each result:** "Page 1" over the line's text; for screen readers "Page 1: Dear Customer, thank you for your order. The total amount due".

## 5x. Bookmarks (as built 2026-12-02, for review; decisions for review, Q65)

**Where:** the Outline panel's tools: Add Bookmark… ("Add a bookmark to the page in view, after the chosen one"), Rename… ("Rename the chosen bookmark"), Delete ("Delete the chosen bookmark and those under it"); Pages, Add Bookmark….

**Windows:** "Add Bookmark" (label "Title", starting "Page 3", hint "The bookmark goes to page 3, the page in view. It is added after the chosen bookmark, or at the end.", buttons Add and Cancel); "Rename Bookmark" (hint "The bookmark keeps its page.", buttons Rename and Cancel). "A bookmark's title can be up to 500 characters."

**Messages:** "Added the bookmark “Introduction” for page 1. Ctrl+Z undoes it." / "Renamed the bookmark to “Overview”. Ctrl+Z undoes it." / "Deleted the bookmark “Chapter 1” and the 2 bookmarks under it. Ctrl+Z undoes it." / "We couldn't add the bookmark." / "This document's permissions do not allow changing it."

## 5y. Sign with Certificate (as built 2026-12-02, for review; decisions for review, Q67)

**Where:** Protect, Sign with Certificate…; the Protect tool set ("Sign digitally with your certificate: it shows who signed, and that nothing has changed since").

**Window "Sign with Certificate":** "A digital signature shows who signed, with their certificate, and that the document has not changed since. fiypdf works offline, so it adds no trusted time and does not check whether the certificate has been revoked." A list named "Certificates", each "Ada Lovelace, issued by Example CA, valid until 1 Dec 2027" (or "self-signed"); Use a Certificate File… ("A .pfx or .p12 file holding a certificate and its private key"), then "Password for signer.pfx" (masked) and Open; Reason ("Optional, such as I approve this document"); Location ("Optional, such as Lagos"); "Show the signature on the page" (ticked). Buttons Sign… and Cancel.

**Messages:** "No certificate on this device can sign. Use a certificate file, or ask your organisation or a certification authority for one." / "Added Ada Lovelace, self-signed, valid until 1 Jan 2027." / "That certificate has no private key fiypdf can sign with." / "We couldn't open that certificate file. Check the password." / "Drag where the signature goes, or click to place a box 2 by 1 inches. Escape cancels." / "Signed by Ada Lovelace and saved as contract (signed).pdf. A change made after this shows in the Signatures panel as made after signing." / "The signed document was not saved, so nothing was signed." / "The certificate's key could not sign. If it is on a card or token, check it is connected and unlocked." / "A password-protected document can't be signed here yet. Save a copy without its password, then sign that."

**Shown signature:** a blue-bordered box: "Digitally signed by Ada Lovelace", "Date: 2026.12.02 09:30:00 +01:00", "Reason: …", "Location: …".

## 5z. Scrolling (as built 2026-12-02, for review; decisions for review, Q68)

**Keys:** Down and Up arrows scroll; Page Down, Page Up, Space and Shift+Space scroll a screen; Home and End go to the top and end; Left and Right go to the previous and next page when the page fits across, else scroll sideways. F7 turns reading line by line on and off.

**Messages:** "Reading line by line: Down and Up arrows move from line to line. Press F7 again to scroll with them." / "The arrow keys scroll. Press F7 to read line by line." / "Select the text to highlight first, or press F7 and move to a line with the arrow keys."

**Keyboard Shortcuts, Moving through the document:** "Scroll down or up" (Down arrow, Up arrow, or the wheel); "Scroll down or up a screen" (Page Down, Page Up, Space, Shift+Space); "Previous or next page, when the page fits across" (Left arrow, Right arrow); "Top or end of the document" (Home, End); "Read line by line with the arrow keys, or scroll again" (F7); "When reading line by line: next or previous page, first or last page" (Page Down, Page Up, Ctrl+Home, Ctrl+End); "Go to a page" (Ctrl+G).

**Scroll bars:** named "Vertical" and "Horizontal" for assistive technology.

## 5z1. Delete on the page (as built 2026-12-02, for review; decisions for review, Q69)

**Keys:** with a signature, stamp, shape, drawing, text box or note chosen on the page, Delete or Backspace removes it; Escape, or a press elsewhere on the page, lets go of it.

**Messages:** "Deleted the signature on page 3. Ctrl+Z undoes it." (or "the stamp", "the rectangle", …) / "Signed page 3. Drag the signature to move it, or its handles to resize it; Delete removes it. Ctrl+Z undoes it." / "Added the Approved stamp on page 3; Delete removes it. Ctrl+Z undoes it."

## 5z2. Compress PDF (as built 2026-12-02, for review; decisions for review, Q70)

**Where:** File, Compress PDF…; the Organize tool set ("Make the file smaller; text, links and comments stay as they are").

**Window "Compress PDF":** "Makes a smaller copy of this document (10.9 MB), saved under a name you choose. Text, links and comments stay as they are, and this document is not changed." (Q76) Choices: "Keep picture quality" ("Packs the file tighter without changing any picture. Saves the least."); "Balanced (recommended)" ("Pictures sharper than 150 pixels an inch are made 150. Good on screen and for most printing."), chosen at first; "Smallest file" ("Pictures down to 96 pixels an inch, and photos compressed further. Good for email; printed pictures look softer."). Buttons Save Compressed Copy… and Cancel. Then the save window, titled "Save the compressed copy", suggesting "report (compressed).pdf".

**Messages:** "Making a compressed copy…" / "Saved a compressed copy as report (compressed).pdf: 10.9 MB down to 59.2 KB, 99% smaller. One picture was made smaller. The original is unchanged." (or "12 pictures were made smaller.", or nothing about pictures) / "The compressed copy was not saved. This document is unchanged." / "This document is already as small as fiypdf can make it with that choice, so no copy was saved." / "This document's permissions do not allow changing it." / "We couldn't compress this document."

## 5z3. Recognize Text (as built 2026-12-02, for review; decisions for review, Q71)

**Where:** Edit, Recognize Text (OCR)…; the Home tool set ("Find the words in scanned pages, so they can be searched and copied (OCR)").

**Window "Recognize Text":** "Finds the words in scanned pages, so you can search, select and copy them, and screen readers can read them. The pages look the same. fiypdf uses Windows' own text recognition: nothing leaves this computer." Then "All 3 pages have no text, so they will be read." (or "The page has no text, so it will be read.", or "5 of 20 pages have no text, so they will be read. Pages that already have text are left as they are."); "Language of the text" with a list of Windows' recognition languages. Buttons Recognize and Cancel.

**Messages:** on opening, "This document looks scanned, so its words can't be searched yet. Edit, Recognize Text… reads them." / "Recognizing text: page 7, 3 of 12…" / "Recognized 1026 words on 3 pages, in English (United States). They can now be found, selected and copied. Save to keep them; Ctrl+Z undoes it." / "Every page already has text, so there is nothing to recognize." / "No text was found on those 3 pages." / "Windows has no text recognition languages installed. Add a language with its optical character recognition in Windows Settings, Time & language." / "Recognizing text needs Windows 10 or later." / "We couldn't recognize text in this document."

## 5z4. Compare with Older Version (as built 2026-12-02, for review; decisions for review, Q72)

**Where:** File, Compare with Older Version…; the Home tool set, Compare… ("Compare this document with an older version and see what changed"). The picker's title: "Choose the older version to compare with".

**Window "Compare: contract.pdf":** "3 differences from contract-v1.pdf: 1 added, 0 removed, 2 changed. Added words are tinted green on the page, changed words amber, and a red bar marks where words were removed." (or "No differences in the text from contract-v1.pdf."); a list named "Differences", each "Page 1: “reviews” changed to “review”", "Page 1: added “quarterly”", "Page 4: removed “confidential”" (longer texts end in "…"); buttons Copy List ("Copy the list of differences as text"; then "… The list is copied.") and Close.

**Messages:** "Reading contract-v1.pdf: page 11 of 40…" / "Comparing…" / "3 differences from contract-v1.pdf, marked on the pages and listed in the Compare window." / "No differences in the text from contract-v1.pdf." / "One of the documents has no text to compare. If it is scanned, use Recognize Text on it first." / "contract-v1.pdf and this document are too different to compare word by word." / "This difference is in the version that was compared. Go back to it, or compare again." / "We couldn't compare these documents."

## 5z5. Office files (as built 2026-12-02, for review; decisions for review, Q73)

**Where:** File, Create PDF from Office File… (picker titled "Create a PDF from a Word, Excel or PowerPoint file", type "Word, Excel and PowerPoint files"); File, Open PDF… also lists them; dropping one on the window; opening fiypdf with one.

**Messages:** "Making a PDF of letter.docx with Microsoft Word…" / "Made a PDF of letter.docx with Microsoft Word. Save a copy to keep it." / "To open letter.docx, fiypdf uses Microsoft Office or LibreOffice, and neither is installed. Save it as PDF from the program that made it, then open that." / "letter.docx has a password. Open it in Microsoft Word, remove the password or save it as PDF there." / "Microsoft Word took too long to make a PDF of letter.docx." / "Microsoft Word could not make a PDF of letter.docx."

## 5z6. Sign with a picture (as built 2026-12-02, for review; decisions for review, Q77)

**Window "Sign":** "Draw or type your signature, or use a picture of it, then click where it goes on the page. This adds a picture of your signature; it is not a digital signature." Ways: Draw, Type, Image. Image: Choose Image… ("A photo or scan of your signature on white paper, or a PNG that is see-through around it"; picker titled "Choose a picture of your signature"), the picture as it will be placed (named "Your signature, as it will be placed"), "Make the white paper see-through" ("For a photo or scan: the paper around your signature is not placed on the page"), and a status: "Choose a photo or scan of your signature." / "Your signature, with the paper around it made see-through." / "Your signature, as the picture shows it." / "Your remembered signature." / "We couldn't read that picture. Choose a PNG, JPEG, BMP, GIF, WebP or TIFF file."

## 5z7. The Edit tool set (as built 2026-12-02, for review; decisions for review, Q78)

**Where:** the command bar's Edit tool set, after Home: Edit Text (a toggle: "Click a line of text to change it, in the document's own font (Escape stops)"), Add Text ("Click where new text goes, or drag to set its width"), Add Image… ("Place a picture on the page; then move it, resize it or delete it"; picker titled "Add an image to the page"), Recognize Text… ("Make the words in scanned pages editable as found text: searchable and copyable (OCR)").

**Messages:** "Click a line of text to edit it. Escape, or another tool set, stops editing." / "Stopped editing text." / "There is no text there. Click a line of text to edit it." / "The words on this page are part of a picture, so they can't be edited as text. Recognize Text makes them searchable and copyable; to change them, edit the original document." / "Click where the picture goes. Enter places it at the top left of the page in view. Escape cancels." / "Added the picture on page 2. Drag it to move it, or its handles to resize it; Delete removes it. Ctrl+Z undoes it." / "Deleted the picture on page 2. Ctrl+Z undoes it." / "We couldn't read the image “logo.png”. It may be damaged, too large, or of a kind fiypdf does not read."

## 5z8. Export to Word (as built 2026-12-02, for review; decisions for review, Q79)

**Where:** File, Export to Word…; the Organize tool set ("Save as a Word document to edit: the text, its sizes, bold and italic, and the pictures") and the Edit tool set ("Save as a Word document to edit in your word processor"). The save window is titled "Export to Word", type "Word documents", suggesting "report.docx".

**Messages:** "Making a Word document…" (or "… with LibreOffice…") / "Exported to report.docx. It opens in your word processor, to edit. Text, its sizes, bold and italic, and pictures are kept; columns, tables and exact layout are not." (the last sentence only when fiypdf made it; "Open it in your word processor to edit it." when it could not be opened) / "The Word document was not saved." / "This document's permissions do not allow copying its text, so it can't be exported to Word." / "We couldn't export this document to Word."

## 5z9. Lines, arrows and callouts (as built 2026-12-02, for review; decisions for review, Q80)

**Where:** the Draw menu (Comment tool set) and the Annotate menu: Line, Arrow, Callout… (Annotate: Draw Line, Draw Arrow, Add Callout…).

**Messages:** "Drag from where the line starts to where it ends, or click to place one 2 inches long. Enter places one at the top left of the page in view. Escape cancels." / "Drag from where the arrow starts to what it points at, or click to place one 2 inches long. …" / "Press on what the callout points at and drag to where its text goes, or click to place it. …" / window "Add Callout" (as Add Text Box) / "Added a line on page 2. Ctrl+Z undoes it." (or "an arrow", "a callout").

## 5z10. Replies, status, hiding and summarizing comments (as built 2026-12-02, for review; decisions for review, Q81)

**Comments panel:** Reply… ("Reply to the selected comment; the reply is listed under it"; window "Reply", label "Reply", hint "Your reply is listed under the comment, with your name; anyone you share the document with can read it."), Set Status ("Mark the selected comment Accepted, Rejected, Cancelled or Completed": Accepted, Rejected, Cancelled, Completed, No Status). An entry shows "Status: Accepted · Grace" and "↳ Grace: Agreed"; its name adds ". Status: Accepted, set by Grace. 1 reply: Grace: Agreed".

**Messages:** "Replied to the rectangle on page 1. Ctrl+Z undoes it." / "Marked the rectangle on page 1 Accepted. Ctrl+Z undoes it." / "Cleared the status of the rectangle on page 1. Ctrl+Z undoes it." / View, Hide Comments: "Comments are hidden on the pages. View, Hide Comments again shows them; nothing in the document changed." / "Comments are shown on the pages." / Annotate, Summarize Comments (and the Comment tool set: "Make a PDF listing every comment, page by page, with replies and status"): "Summarizing the comments…" / "Made a summary of the comments, page by page. Save a copy to keep it, or print it." / "We couldn't summarize the comments."

**The summary:** "Comments on contract.pdf"; "61 comments, summarized on 2 December 2026, 09:30."; "Page 3"; "Rectangle · Ada · 2 Dec 2026 09:30 · Accepted"; the marked text in quotation marks; the comment; "Reply from Grace: Agreed"; "Page 1 of 3" at the foot.

## 5z11. Prepare Form (as built 2026-12-02, for review; decisions for review, Q82)

**Where:** the Edit tool set, Add Form Field ("Add a text field, check box, radio button, dropdown or signature field to the page"); Edit, Prepare Form: Add Text Field, Add Check Box, Add Radio Button, Add Dropdown, Add Signature Field, Remove Field….

**Windows:** "Add Text Field" (Name, "Several lines"), "Add Check Box", "Add Radio Button" ("Group name (buttons with the same group name are one choice)", "This button's choice"), "Add Dropdown" ("Choices, one on each line"), "Add Signature Field"; buttons Add and Cancel; problems "Give the field a name." / "A field's name can be at most 100 characters." / "A field's name cannot have a full stop in it." / "A field named “Email” is already in the form." / "Give the dropdown at least one choice." "Remove Field": "Choose the field to remove. What was filled in it goes with it; Ctrl+Z undoes it." (a list named "Fields"), Remove and Cancel.

**Messages:** "Drag where the text field goes, or click to place one. Enter places one at the top left of the page in view. Escape cancels." / "Added the text field “Full name” on page 1. Fill it in the Form panel or on the page; Ctrl+Z undoes it." / "A field named “Email” is already in the form. Choose another name." / "Removed the field “Email”. Ctrl+Z undoes it." / "This document has no form fields to remove."

## 6. Password-protected document

**Heading:** This document is password-protected

**Body:** Enter the document password to continue. The password is used to open this document and should not be shared.

**Field label:** Password

**Primary button:** Unlock PDF

**Secondary button:** Cancel

**Incorrect password:** The password could not unlock this document. Check the password and try again.

Never log the password. Do not transmit it to an external service.

## 7. Save and overwrite warnings

### Save As

**Heading:** Save a copy

**Body:** Choose where to save the updated document. The original file will remain unchanged.

**Primary button:** Save Copy

### Overwrite confirmation

**Heading:** Replace existing file?

**Body:** A file with this name already exists. Replacing it may overwrite its current contents.

**Primary button:** Replace File

**Secondary button:** Choose Another Name

### Unsaved changes

**Heading:** Save your changes?

**Body:** You have changes that have not been saved.

**Buttons:**
- Save
- Discard Changes
- Cancel

The application must not discard changes before the user chooses Discard Changes.

## 8. Page organization

### Merge PDFs

**Heading:** Merge PDF files

**Body:** Add PDF files and arrange them in the order you want. The originals will not be changed.

**Primary button:** Merge and Save

**As built (proposed 2026-12-01, for review):**
- **Toolbar button:** Merge PDFs…, with the tooltip "Combine PDF files into a new one; the originals are not changed".
- **The open document,** as shown, starts the list. **List tools:** Add Files…, Remove, Move Up, Move Down. Each entry reads "<file name>, 12 pages, file 2 of 3" to screen readers.
- **Status:** "Add the PDF files to merge.", "Add at least one more PDF file to merge.", or "3 files, 24 pages in all." When files are password-protected, it adds "The merged file will need <file>'s password to open." or "The merged file will not be password-protected, because the first file is not."
- **While merging:** "Merging 3 files…"; Cancel stops it.
- **Messages:**
  - Merged 3 files (24 pages) into <file name>.
  - Merging was cancelled. Nothing was saved.
  - <file name> does not allow its pages to be copied, so it cannot be merged.
  - We couldn't merge these files. One of them may be damaged or unsupported.
  - We couldn't open <file name>. The file may be damaged, unsupported, or inaccessible.
  - The merged file was not saved.
- **Suggested file name:** "<first file's name> (merged).pdf"

### Export pages as images (as built 2026-12-01, for review)

**Menu:** File, Export Pages as Images…

**Heading:** Export pages as images. **Body:** Save pages as PNG images in a folder. The document is not changed.

**Options:** All pages (N); The N selected pages ("select them in the Pages tab" when none are); The page in view (page N). **Resolution:** 72 dpi, for screens; 150 dpi; 300 dpi, for printing.

**Preview:** "This makes 3 PNG images, 1,275 × 1,650 pixels each." or "Page 3 is too large to export at 300 dpi. Choose a lower resolution."

**Buttons:** Export… (asks for a folder), Cancel. **Messages:** "Saving image 2 of 3…"; "Saved 3 pages as images in <folder>."; "Saved 1 of 3 images in <folder>. Image 2 could not be saved. Check the folder and available storage. The images already saved are kept."; "Exporting was cancelled."

**File names:** "<name> page 3.png", with " (2)" added rather than replace a file.

### Split PDF

**Heading:** Split document

**Body:** Choose how to divide this document. The application will create new files and keep the original unchanged.

**As built (2026-12-01, for review):** Document, Split PDF…
- **Options:** "Every [N] page(s)", or "At each top-level bookmark" ("(this document has none)" and unavailable when there are none).
- **Preview:** "This makes 6 files: pages 1-10, pages 11-20, …, and 2 more." With bookmarks, each part's title follows its pages. "That keeps the whole document in one file. Choose fewer pages for each file." when there is nothing to split.
- **Password-protected documents:** "Each new file will need this document's password to open."
- **Buttons:** Split and Save… (asks for a folder), Cancel (stops a split in progress).
- **File names:** "<name> (pages 1-10).pdf", "<name> (page 3).pdf", or "<name> - <bookmark title>.pdf"; " (2)" is added rather than replace a file.
- **Messages:** "Saving file 3 of 6…"; "Split into 6 files in <folder>. The original document is unchanged."; "Saved 3 of 6 files in <folder>. File 4 could not be saved. Check the folder and available storage. The files already saved are kept."; "Splitting was cancelled."; "This document does not allow its pages to be copied into new files."

### Delete page

**Heading:** Delete selected page?

**Body:** This page will be removed from the saved copy. The original file will remain unchanged unless you explicitly replace it.

Use the strongest warning only when the operation is genuinely destructive and not recoverable.

## 9. OCR workflow

**Heading:** Make scanned text searchable

**Body:** OCR identifies text in scanned pages. Recognition may contain errors, especially in low-quality scans.

**Controls:**
- Pages to process
- Recognition language
- Output location
- Preserve original appearance

**Primary button:** Start OCR

**Progress:** Recognizing text… {completed} of {total} pages

**Completion:** OCR finished. Review the recognized text before relying on it for important work.

**Cancellation:** OCR was cancelled. The original document was not changed.

The UI must reflect real progress and results; placeholders such as `{completed}` must be populated by the application.

## 10. Redaction workflow

**Heading:** Permanently redact sensitive content

**Body:** Redaction removes selected content from the output document. To do this reliably, each page that contains a redaction is converted to an image. Text on those pages can no longer be selected or searched unless you run OCR afterwards. Review the redactions and save to a new file before sharing.

**Primary button:** Review Redactions

**Final confirmation:** Apply redactions and create sanitized PDF?

**Body:** The new file will be checked automatically for any remaining text, images, or metadata from the redacted areas. If the check fails, the file is not saved. Review the saved file before distributing it.

Do not claim perfect removal of every possible representation. The implementation must be validated against the document types it supports.

## 11. Signature inspection

**Heading:** Digital signature details

Display separate fields for:
- Signature integrity.
- Signed content status.
- Signer certificate information.
- Certificate-chain validation.
- Revocation status.
- Timestamp information.
- Validation time and network limitations.
- Whether subsequent changes were detected.

Possible status messages:

**Valid integrity:** The signed content passed the available integrity checks.

**Trust not established:** The signature's integrity may be intact, but the signer’s identity or certificate trust could not be fully established.

**Modified after signing:** Changes were detected after signing. Review the signature details before relying on this document.

**Validation incomplete:** Some checks could not be completed. The result is inconclusive.

**Not evaluated (v1):** This version checks whether the signed content is intact. It does not yet check certificate trust, revocation, or timestamps.

In v1, the certificate-chain, revocation, and timestamp fields always show **Not evaluated**.

Do not use a single green checkmark to imply legal validity or full trust.

## 12. Security warnings

### External link

**Heading:** Open external link?

**Body:** This PDF contains a link to an external website. Only continue if you trust the destination.

**Buttons:** Open Link / Cancel

### Embedded file

**Heading:** This document contains an attachment

**Body:** Attachments may contain unsafe content. Save the attachment only if you trust its source.

**Buttons:** Save Attachment / Cancel

### Suspicious or unsupported action

**Heading:** Document action blocked

**Body:** The document requested an action that this application does not automatically perform.

Never claim malware detection unless a real, validated detection mechanism exists.

## 13. Error messages

### Cannot open file
“We couldn't open this PDF. The file may be damaged, unsupported, or inaccessible.”

Actions: Try Again / Choose Another File

### Unsupported feature
“This document uses a feature that is not fully supported yet. Some content may not display or behave as expected.”

### XFA form
“This document contains an XFA form, which this application does not support. The form may not display or work correctly.”

### Scripted form
“This form uses scripts to calculate or check values. This application does not run form scripts, so calculated fields will not update automatically.”

### Save failed
“We couldn't save the document. Your original file has not been intentionally replaced. Check the destination and available storage, then try again.”

Only state that the original remains intact when the implementation has actually guaranteed it.

### Operation cancelled
“The operation was cancelled. Review the output location before continuing.”

### Insufficient resources
“This document requires more resources than the application can safely allocate. Try a smaller document or process fewer pages.”

### Unexpected error
“Something went wrong while processing this document. The document's contents were not included in the error report.”

This last claim is allowed only if the logging implementation enforces it.

## 14. Settings

Suggested sections:

### Appearance
- Theme: System / Light / Dark
- Default zoom
- Default page layout
- Sidebar preferences

### Files
- Recent document history
- Clear recent history
- Default save behaviour
- Temporary-file cleanup

### Privacy
- Network activity information
- Clear local indexes and caches
- Crash reporting status, if implemented
- Optional update-check settings

### Accessibility
- Keyboard navigation
- High-contrast compatibility
- Reduced motion where relevant
- Text scaling and accessibility options

### Advanced
- OCR language packs
- Performance and resource limits
- Diagnostic logging
- Reset preferences

Do not expose a privacy toggle for telemetry or network behaviour that is not actually implemented.

**As built (2026-12-01, for review; decisions for review, Q31 and Q49):** Edit, Preferences…, with four sections.
- **Appearance:** "Theme": Use Windows setting, Light, Dark, with "Pages keep their own colours in every theme. When Windows uses a contrast theme, fiypdf follows it." It applies when saved.
- **Comments:** "Your name on new comments" (empty: "No name"), with "Saved with each new comment, where anyone you share the document with can read it. Leave it empty to add no name."
- **Recent documents:** "Remember recently opened documents" (on), with "Only their names and locations are kept, on this device. Turning this off clears the list.", and a Clear Recent History button ("The recent documents list is cleared.").
- **Zoom:** "Open documents at": "Automatic: fit the width, up to actual size" (the default, Q54), Actual size, Fit width, Fit page.
- **Buttons:** Reset to Defaults, Save, Cancel. **Messages:** "Preferences saved." or "We couldn't save your preferences. They apply until you close the app."
- Not offered until built: page layout, the other sections above.

## 14a. The window (as built 2026-12-01, for review; decisions for review, Q50)

- **Menus:** File, Edit, View, Annotate, Pages, Protect, Help. View, Panels shows or hides the panel.
- **Tool sets** (a tab strip named "Tool sets"): Home (Open PDF…, Save a Copy…, Print…, Undo, Redo, Copy); Comment (Highlight, Underline, Strikethrough, Squiggly Underline, Add Note…, Draw, the comment colour, Show Comments, Flatten Comments…); Organize (Rotate Left, Rotate Right, Insert Pages…, Insert Blank Page, Duplicate Pages, Delete Page, Extract Pages…, Split PDF…, Merge PDFs…, Export as Images…); Protect (Signatures…, Remove Hidden Information…, Attachments…, Edit Details…, Document Properties). Each button's name is its label; its tooltip says what it does and gives its shortcut, with the name first when the label is hidden.
- **The comment colour** is a button named "Comment colour, Standard" (or the colour chosen), whose menu lists the colours, each with a swatch and its name.
- **At the right:** Find; Previous page; the page box ("Current page", tooltip "Type a page number, then press Enter (Ctrl+G)") and "of 60"; Next page; Zoom out; "Zoom, 100%", whose menu has Fit Width, Fit Page, Actual Size and 50 % to 400 %; Zoom in; Page Layout; Full Screen.
- **More commands:** the button ("…") holding the commands that do not fit, by name.
- **Rail:** Pages, Outline, Comments, Attachments, Signatures, each "Show or hide …"; the panel's header names it and has "Close panel". The Attachments and Signatures panels keep the text of the windows they replace (§5k, §5m); with no document open they say "Open a document to see its attached files." and "Open a document to see its signatures." (Q53)
- **Tabs:** the + button, "Open a PDF in a new tab (Ctrl+O)".
- **Find box:** "Find in document" (its placeholder and name), Previous match, Next match, Close, Match case, Whole words, and the match count below.

## 14b. Resizing comments (as built 2026-12-01, for review; decisions for review, Q54)

- **On the page:** the chosen rectangle, ellipse, drawing, text box or stamp shows handles; the pointer over one shows which way it resizes.
- **Comments panel:** "Resize…", tooltip "Resize the selected rectangle, ellipse, drawing, text box or stamp. You can also drag its handles on the page".
- **Dialog "Resize Comment":** "Its size, in millimetres. Its top-left corner stays where it is, and it stays on the page." (for a stamp: "The stamp's width, in millimetres. Its height follows, to keep its shape, and its top-left corner stays where it is."); fields "Width (mm)" and "Height (mm)", or in inches where the region uses them; buttons Resize (main) and Cancel.
- **Message:** "Resized the text box on page 1. Ctrl+Z undoes it."
- **Zoom menu:** Automatic, Fit Width, Fit Page, Actual Size, then 50 % to 400 %.

## 14c. Print (as built 2026-12-01, for review; decisions for review, Q55)

- **Window "Print":** Printer (the installed printers, the default first), "Printer Properties…" ("The printer's own settings: paper, quality, colour, both sides and more"); Copies, and "Collate" when more than one ("Print each copy whole before the next, rather than each page's copies together"); Pages: "All 12 pages", "Current page (3)", "Pages" with "For example 1–3, 5", and when the range is wrong "Type pages from 1 to 12, such as 1–3, 5."; Orientation: Automatic ("Automatic turns each page to suit the paper"), Portrait, Landscape; Size: "Actual size, shrinking pages too large", "Fit to the paper", "Actual size"; the preview's "Sheet 1 of 3 · page 1" with Previous sheet and Next sheet; buttons Print (main) and Cancel.
- **With no printer:** "No printer is installed. Add one in Windows Settings, Bluetooth & devices, Printers & scanners."

## 15. About screen

**Product name:** fiypdf, with "Version 0.1.0 (preview), build 1a2b3c4" below it.

**Description:** A free, open-source, cross-platform application for working with PDF documents.

**Licence:** Apache License 2.0 for original project code (adopted 2026-11-11, ADR-0004).

**Links:**
- Source Code
- Documentation
- Third-Party Licences
- Security Policy
- Report a Bug
- Acknowledgements

Display application version, build identifier, and relevant dependency information.

**As built (2026-12-01, for review):** the working name; "Version 0.1.0, build abc1234" ("local build" when not built by CI); "A free, open-source application for working with PDF documents. It does not use the network or collect any data."; the licence sentence; the versions of PDFium, qpdf, .NET and Avalonia; buttons Licence, Third-Party Licences, Source Code, Security Policy, Report a Bug, and Close. The licence files open from the app's folder; the web pages open in the browser only when chosen.

## 16. Copy and localization rules

- Use plain, direct language.
- Explain technical terms when they matter to a user decision.
- Do not shame users for errors.
- Do not claim perfect compatibility, security, accessibility, OCR, or conversion.
- Use consistent terms for documents, pages, annotations, and saved copies.
- Keep interface strings in resource files rather than scattering them through code.
- Support localization without embedding UI text in images.
- Make warnings specific to the action and consequence.
- Never use marketing copy to substitute for technical evidence.
