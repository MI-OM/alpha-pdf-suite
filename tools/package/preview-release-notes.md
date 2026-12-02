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

A Windows 11 design: light and dark themes, or as Windows is set (Edit › Preferences › Appearance), and Mica behind the toolbars on Windows 11. Commands are grouped in tool sets (Home, Comment, Organize, Protect), with every command also in the menus; panels for pages, outline, comments, attachments and signatures open from the rail at the left; Find (Ctrl+F) floats over the page; F6 moves between the parts of the window. Drop a PDF anywhere on the window to open it.

## What it does

Read and search PDFs, which open fitted to the window; highlight, underline, add notes, shapes, freehand drawings, text boxes and stamps, then move them, or resize them by their handles; rotate, insert, delete, extract, split and merge pages; check signatures; see attachments and scripts before trusting a document; remove hidden information before sharing; print. Requires Windows 10 (version 1809) or later on x64, or Windows 11 on Arm.

## Report a problem

Open an issue at https://github.com/MI-OM/alpha-pdf-suite/issues. Don't attach confidential documents. The installer's log is in `%TEMP%`, named `Setup Log <date>.txt`. For security problems, follow the security policy at https://github.com/MI-OM/alpha-pdf-suite/security/policy instead.
