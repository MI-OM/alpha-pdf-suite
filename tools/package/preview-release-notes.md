A preview of **fiypdf**, a free, open-source PDF application for Windows that works offline and collects no data. It is for testing: expect rough edges, and please report what you find.

## Install

1. Download `fiypdf-setup-…-x64.exe` below.
2. Double-click it. The installer is not signed yet, so Windows shows "Windows protected your PC": choose **More info**, then **Run anyway**. Some company computers block unsigned programs entirely.
3. Follow the installer. It installs for you only, in your own programs folder, with no administrator prompt.
4. Open fiypdf from the Start menu, or right-click a PDF and choose **Open with › fiypdf**. fiypdf does not make itself your default PDF app; you can choose it in Settings › Apps › Default apps.

To remove it, go to Settings › Apps › Installed apps › fiypdf › Uninstall. Your settings and list of recent documents stay in `%APPDATA%\fiypdf` until you delete that folder.

**Without installing:** `fiypdf-win-x64-portable.zip` runs from wherever you unzip it. Run `fiypdf.exe` inside.

## Check the download

`SHA256SUMS.txt` lists each file's SHA-256. In PowerShell: `Get-FileHash .\fiypdf-setup-0.1.0-x64.exe`, and compare.

## What it looks like

A Windows 11 design: light and dark themes, or as Windows is set (Edit › Preferences › Appearance), and Mica behind the toolbars on Windows 11. Commands are grouped in tool sets (Home, Comment, Organize, Protect), with every command also in the menus; panels for pages, outline, comments, attachments, signatures and forms open from the rail at the left; Find and Replace (Ctrl+F, Ctrl+H) floats over the page; F6 moves between the parts of the window. Drop a PDF anywhere on the window to open it.

## What it does

Read and search PDFs, which open fitted to the window; **replace text** (Ctrl+H) in the document's own fonts, the rest of the line moving to fit; **fill in forms** from the Form panel or by clicking fields; **sign** with a signature you draw or type; highlight, underline, add notes, shapes, freehand drawings, text boxes and stamps, then move them, or resize them by their handles; rotate, insert, delete, extract, split and merge pages; attach files and save or remove attached ones; redact; check signatures; see attachments and scripts before trusting a document; remove hidden information before sharing; print from fiypdf's own Print window, with a preview of each sheet. Every change can be undone until you save a copy. Requires Windows 10 (version 1809) or later on x64, or Windows 11 on Arm.

## New in this preview

- **Edit Text** (Edit › Edit Text…, Ctrl+E, or right-click): change the selected text in place.
- **Page numbers, headers, footers and watermarks** (Pages menu).
- **Search Results**: List All in the find box shows every match with its line.
- **Bookmarks**: add, rename and delete them in the Outline panel.
- **Flatten Form**: make a filled form's answers part of the pages.
- **Images**: make a PDF of photos or scans (Pages › Create PDF from Images…, or just open an image); drop PDFs or images on the Pages panel to insert them.
- **Find and Replace** (Edit › Replace…, Ctrl+H): Replace and Replace All, in the document's own fonts where they have the letters; the rest of the line moves to fit, and nothing else on the page moves.
- **Forms**: fill in text fields, check boxes, radio buttons and lists from the Form panel, or click a field on the page. Form fields are now shown and printed; before, filled-in forms looked empty.
- **Redaction** (Protect › Mark for Redaction, Apply Redactions…): mark text, areas or search results, then remove what is under them for good; fiypdf checks the file afterwards.
- **Sign** (Protect › Sign…): draw or type a signature and place it on the page. This is a picture of a signature, not a digital signature.
- **Print window** with a preview of each sheet, printer, copies, pages, orientation and size.
- **Attachments**: attach files to a document, and remove them, from the Attachments panel.

## Report a problem

Open an issue at https://github.com/MI-OM/alpha-pdf-suite/issues. Don't attach confidential documents. The installer's log is in `%TEMP%`, named `Setup Log <date>.txt`. For security problems, follow the security policy at https://github.com/MI-OM/alpha-pdf-suite/security/policy instead.
