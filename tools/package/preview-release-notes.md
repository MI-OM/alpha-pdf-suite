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

Read and search PDFs, which open fitted to the window, scrolling with the wheel, the arrow keys or the scroll bars; **recognize text in scanned pages** (OCR, with Windows' own recognizer, offline); **compress** PDFs; **compare** a document with an older version; open **Word, Excel and PowerPoint files** as PDFs (with Microsoft Office or LibreOffice installed); **sign with a certificate** (PAdES); **edit text** in place (Ctrl+E) and **replace text** (Ctrl+H) in the document's own fonts, the rest of the line moving to fit; **fill in forms** from the Form panel or by clicking fields, and flatten them; **sign** with a signature you draw or type; highlight, underline, add notes, shapes, freehand drawings, text boxes and stamps, then move them, or resize them by their handles; rotate, insert, delete, extract, split and merge pages; add page numbers, headers, footers and watermarks; make PDFs from photos and scans; add, rename and delete bookmarks; attach files and save or remove attached ones; redact; check signatures; see attachments and scripts before trusting a document; remove hidden information before sharing; print from fiypdf's own Print window, with a preview of each sheet. Every change can be undone until you save a copy. Requires Windows 10 (version 1809) or later on x64, or Windows 11 on Arm.

## New in this preview

- **Scrolling**: the wheel, the arrow keys, Page Up and Page Down, Home and End scroll through the pages, and scroll bars show beside the document. Left and Right go to the previous and next page. F7 reads line by line (on by itself with a screen reader).
- **Delete** removes the signature, stamp or comment chosen on the page; a signature or stamp you just placed is chosen at once.
- **Compress PDF** (File › Compress PDF…): keep picture quality, balanced or smallest file.
- **Recognize Text (OCR)** (Edit › Recognize Text…): scanned pages get searchable, selectable text, read by Windows' own recognizer; nothing leaves your computer.
- **Compare with Older Version** (File): every added, removed or changed word, marked on the pages and listed.
- **Word, Excel and PowerPoint files** open as new PDFs, made by the Office or LibreOffice installed on your computer, with macros switched off.
- **Sign with Certificate** (Protect): a digital signature with your certificate (PAdES B-B).
- Edit Text and Replace now say when a longer text runs past the right edge (paragraphs are not re-wrapped yet).

Earlier previews added page numbers and watermarks, images to PDF, bookmarks, Flatten Form, Edit Text, Find and Replace, forms, redaction, Sign, the Print window and attachments.

## Report a problem

Open an issue at https://github.com/MI-OM/alpha-pdf-suite/issues. Don't attach confidential documents. The installer's log is in `%TEMP%`, named `Setup Log <date>.txt`. For security problems, follow the security policy at https://github.com/MI-OM/alpha-pdf-suite/security/policy instead.
