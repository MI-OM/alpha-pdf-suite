# Fluent UI System Icons

The 20-pixel icons fiypdf uses for its commands and panels, from Microsoft's
[Fluent UI System Icons](https://github.com/microsoft/fluentui-system-icons), commit
`a3de63245b4fa49c30e20d9838593a105affe774` (2026-11-22), unmodified. MIT licence: see `LICENSE`,
copied from that commit. Approved as decision A3 of `docs/fiypdf-plan.md`.

`tools/brand/make-icon-geometry.ps1` turns them into `src/PdfSuite.App/FluentIcons.cs`, which holds
each icon's path data for the app to draw. To add an icon, download its `_20_regular.svg` (and
`_20_filled.svg` for a command that can be on) from the same commit into this folder, and run the
script again.

The stamp commands use Checkmark Starburst: the set's Stamp icon has no 20-pixel size.
