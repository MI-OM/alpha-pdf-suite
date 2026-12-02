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

Read and search PDFs, which open fitted to the window, scrolling with the wheel, the arrow keys or the scroll bars; **recognize text in scanned pages** (OCR, with Windows' own recognizer, offline); **compress** PDFs; **compare** a document with an older version; open **Word, Excel and PowerPoint files** as PDFs (with Microsoft Office or LibreOffice installed); **sign with a certificate** (PAdES); **export to Word**; **edit text** in place (Ctrl+E) and **replace text** (Ctrl+H) in the document's own fonts, the rest of the line moving to fit; **fill in forms** from the Form panel or by clicking fields, and flatten them; **sign** with a signature you draw or type; highlight, underline, add notes, shapes, freehand drawings, text boxes and stamps, then move them, or resize them by their handles; rotate, insert, delete, extract, split and merge pages; add page numbers, headers, footers and watermarks; make PDFs from photos and scans; add, rename and delete bookmarks; attach files and save or remove attached ones; redact; check signatures; see attachments and scripts before trusting a document; remove hidden information before sharing; print from fiypdf's own Print window, with a preview of each sheet. Every change can be undone until you save a copy. Requires Windows 10 (version 1809) or later on x64, or Windows 11 on Arm.

## New in this preview

- **Edit tool set** (as Acrobat's Edit PDF): click any line of text to edit it; Add Text; **Add Image…** places a picture you can move, resize and delete; Recognize Text for scans. Words that are part of a picture can't be edited as text, and fiypdf now says so.
- **Export to Word** (File › Export to Word…): a Word document of the text, its sizes, bold and italic, and the pictures, opened in your word processor to edit.
- **Sign with a picture**: the Sign window has a third way, Image: choose a photo or scan of your signature, and its white paper is made see-through.
- **Redaction marks** can now be moved, resized, deleted with Delete, and undone with Ctrl+Z; they are kept in the document until you apply them.
- **Compress PDF** now saves a compressed copy under a new name and opens it; your original stays as it is.

Earlier previews added scrolling with the keys and scroll bars, Delete on the page, Compress PDF, Recognize Text (OCR), Compare with Older Version, Office files as PDFs, Sign with Certificate, page numbers and watermarks, images to PDF, bookmarks, Flatten Form, Edit Text, Find and Replace, forms, redaction, Sign, the Print window and attachments.

## Report a problem

Open an issue at https://github.com/MI-OM/alpha-pdf-suite/issues. Don't attach confidential documents. The installer's log is in `%TEMP%`, named `Setup Log <date>.txt`. For security problems, follow the security policy at https://github.com/MI-OM/alpha-pdf-suite/security/policy instead.
