# Privacy statement (draft)

> **Draft for the maintainer** (Windows release plan, item 10). The Microsoft Store asks for a privacy statement at a web address. Publish this one once it is reviewed and the product has its name; until then it describes the working-name builds. Each statement below is checked against the code, as noted in brackets, and must be checked again whenever the code changes.

**fiypdf collects no information about you, and sends nothing anywhere.**

## What the app does with your documents

- **They stay on your computer.** Documents are opened, shown, searched, printed, changed and saved on your computer, in two of the app's own processes. Nothing is uploaded. [The CI network check: the app and its worker make no network connection while reading; on Windows on every push, on Linux weekly. Saving and printing use local files and the printer only.]
- **The app never changes a file you opened** unless you save over it yourself. Changes stay in memory until you choose Save a Copy, and saving writes a new file by default. [Decisions for review, Q7 and Q8.]

## What the app stores

- **A list of recently opened documents,** unless you turn it off in Preferences: their names and locations, at most 10, kept so Open Recent can show them. It is stored in your user profile's application data folder, and nowhere else. Clear recent history, in the Open Recent menu, removes it. [`RecentFiles`; on Windows `%APPDATA%\fiypdf\recent-files.json`, or the package's own copy of that folder when installed from the MSIX.]
- **Your preferences:** your name for comments if you enter one, whether to remember recent documents, the zoom documents open at, and the theme, in the same folder. [`Preferences`; `preferences.json`.]
- **What the installer adds:** the program in `%LOCALAPPDATA%\Programs\fiypdf`, a Start menu shortcut, and entries that list fiypdf under "Open with" and in Default apps, for your Windows account only. Uninstalling removes them, and keeps your settings folder until you delete it. [`tools/package/fiypdf.iss`; Q47.]
- **Your signature, only if you ask:** Sign… has "Remember this signature on this device"; when ticked, the signature you drew or typed is kept in the same folder (`signature.json`) for the next time, and unticking it deletes it. [`SignatureDialog`; Q56.]
- **Nothing else.** No usage statistics, no crash reports, no identifiers, no account. An attachment you save is written only where you choose, and on Windows marked as coming from the internet, as downloads are. [Q37.]

## What goes into documents you save

Some changes you make are saved inside the document, where anyone you share it with can read them:
- **Comments, drawings, text boxes and stamps:** their text, the date and time they were made, in UTC, their colour, and where they are on the page. Your name is added only if you enter one in Preferences. [Q16, Q31, Q32, Q33, Q34.]
- **Document details**, if you edit them: title, author, subject and keywords, and the date of the change, in UTC. [Q19.]

The app tells you this where you make these changes. Document, Remove Hidden Information… removes details, attached files, comments and scripts from a document before you share it. [Q43.]

## Network use

The app does not use the network. These open your web browser, and only when you choose them:
- Help, Report a Bug;
- Help, Report a Security Vulnerability;
- About, Source Code, Security Policy or Report a Bug;
- a link to a website or email address in a document, after you confirm it, seeing the full address. [Q35.]

From then on, the website's own privacy terms apply.

## Third parties

The app includes PDFium, qpdf, Avalonia, SkiaSharp, HarfBuzz and the .NET runtime. Each runs inside the app, and none of them sends data. [Dependency inventory §3: the telemetry found in development tools, and how it is turned off. None of it ships in the app.]

If you install the app from the Microsoft Store, Microsoft's privacy statement covers the Store itself: installing, updating and licensing.

## Contact

*To be added by the maintainer:* who to contact about privacy.
