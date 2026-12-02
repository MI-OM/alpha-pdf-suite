<#
.SYNOPSIS
  Builds THIRD-PARTY-NOTICES.txt for the Windows package from docs/licensing/notices.

.DESCRIPTION
  Joins the licence texts collected in docs/licensing/notices (see SOURCES.md there) into one file,
  grouped by component with its version and licence. The app ships the result beside itself, and
  About opens it. CI rebuilds it and fails if the committed copy differs, so it cannot fall behind
  this list. When a dependency changes version, update its entry and its texts here.

  It covers what the Windows package contains (Windows release plan, item 4). The macOS and Linux
  packages bundle other native libraries, GnuTLS among them, and need their own list.

.EXAMPLE
  pwsh tools/licensing/build-notices.ps1
#>
param([string] $Output)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$texts = Join-Path $repo 'docs/licensing/notices'
if (-not $Output) { $Output = Join-Path $repo 'THIRD-PARTY-NOTICES.txt' }

# Name, version, licence, and the texts that go with it, in order.
$components = @(
    @{ Name = 'PDFium'; Version = 'chromium/8111, built by bblanchon/pdfium-binaries 158.0.8111'; Licence = 'BSD-3-Clause'; Files = @('pdfium.txt') }
    @{ Name = 'Abseil (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'Apache-2.0'; Files = @('abseil.txt') }
    @{ Name = 'Anti-Grain Geometry 2.3 (in PDFium)'; Version = '2.3'; Licence = 'AGG licence'; Files = @('agg23.txt') }
    @{ Name = 'BigInt (in PDFium)'; Version = 'as in PDFium chromium/8111'; Licence = 'Public domain'; Files = @('bigint.txt') }
    @{ Name = 'dragonbox (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'Apache-2.0 with LLVM exception, or Boost'; Files = @('dragonbox-Apache2-LLVM.txt', 'dragonbox-Boost.txt') }
    @{ Name = 'fast_float (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'MIT'; Files = @('fast_float.txt') }
    @{ Name = 'FreeType (in PDFium)'; Version = '2.14.3, as pinned by PDFium chromium/8111'; Licence = 'FreeType License (FTL)'; Files = @('freetype.txt') }
    @{ Name = 'ICU (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'Unicode License v3, and the licences it lists'; Files = @('icu.txt') }
    @{ Name = 'libjpeg-turbo (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'IJG, BSD-3-Clause and zlib'; Files = @('libjpeg_turbo.md', 'libjpeg_turbo-ijg.txt') }
    @{ Name = 'Little CMS (in PDFium)'; Version = '2.19'; Licence = 'MIT'; Files = @('lcms.txt') }
    @{ Name = 'libpng (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'libpng licence'; Files = @('libpng.txt') }
    @{ Name = 'LibTIFF (in PDFium)'; Version = 'as in PDFium chromium/8111'; Licence = 'libtiff licence'; Files = @('libtiff.txt') }
    @{ Name = 'LLVM libc (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'Apache-2.0 with LLVM exception'; Files = @('llvm-libc.txt') }
    @{ Name = 'OpenJPEG (in PDFium)'; Version = 'as in PDFium chromium/8111'; Licence = 'BSD-2-Clause'; Files = @('libopenjpeg.txt') }
    @{ Name = 'simdutf (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'MIT'; Files = @('simdutf.txt') }
    @{ Name = 'zlib (in PDFium)'; Version = 'as pinned by PDFium chromium/8111'; Licence = 'zlib'; Files = @('zlib.txt') }
    @{ Name = 'qpdf'; Version = '12.4.2'; Licence = 'Apache-2.0'; Files = @('qpdf-NOTICE.md', 'qpdf-LICENSE.txt') }
    @{ Name = 'OpenSSL (linked into qpdf on Windows)'; Version = '3.x, as in the qpdf 12.4.2 Windows release'; Licence = 'Apache-2.0'; Files = @('openssl.txt') }
    @{ Name = '.NET runtime (compiled into the executables by NativeAOT)'; Version = '10.0.14'; Licence = 'MIT, and the notices it lists'; Files = @('dotnet-LICENSE.txt', 'dotnet-THIRD-PARTY-NOTICES.txt') }
    @{ Name = 'Avalonia'; Version = '12.1.4'; Licence = 'MIT'; Files = @('avalonia.txt') }
    @{ Name = 'ANGLE (with Avalonia on Windows)'; Version = '2.1.27548.20260419'; Licence = 'BSD-3-Clause'; Files = @('angle.txt') }
    @{ Name = 'SkiaSharp and HarfBuzzSharp, with Skia and HarfBuzz'; Version = 'SkiaSharp 3.119.4, HarfBuzzSharp 8.3.1.3'; Licence = 'MIT, and the notices it lists'; Files = @('skiasharp-LICENSE.txt', 'skiasharp-THIRD-PARTY-NOTICES.txt') }
    @{ Name = 'MicroCom.Runtime'; Version = '0.11.6'; Licence = 'MIT'; Files = @('microcom.txt') }
    @{ Name = 'Tmds.DBus.Protocol'; Version = '0.94.1'; Licence = 'MIT'; Files = @('tmds-dbus.txt') }
    @{ Name = 'Fluent UI System Icons (the command icons)'; Version = 'commit a3de632, 2026-11-22'; Licence = 'MIT'; Files = @('fluentui-system-icons.txt') }
)

$rule = '=' * 78
$text = New-Object System.Text.StringBuilder
[void]$text.Append(@"
THIRD-PARTY NOTICES
fiypdf, Windows package

This application is licensed under the Apache License 2.0 (LICENSE.txt). It includes the
third-party software listed below, each under its own licence, whose notices follow.

The Microsoft Visual C++ runtime files beside qpdf (vcruntime140*.dll, msvcp140*.dll,
concrt140.dll) are redistributed under the Visual Studio licence terms, which ask for no notice.

Acknowledgements these licences ask for:
  - Portions of this software are copyright $([char]0x00A9) 2026 The FreeType Project (https://freetype.org).
    All rights reserved. This software is based in part on the work of the FreeType Team.
  - This software is based in part on the work of the Independent JPEG Group.

How these were collected: docs/licensing/notices/SOURCES.md in the source code.

Contents:

"@)
foreach ($c in $components) { [void]$text.Append("  - $($c.Name)`n") }
foreach ($c in $components) {
    [void]$text.Append("`n$rule`n$($c.Name)`nVersion: $($c.Version)`nLicence: $($c.Licence)`n$rule`n")
    foreach ($file in $c.Files) {
        $path = Join-Path $texts $file
        if (-not (Test-Path $path)) { throw "Missing notice text: $file" }
        [void]$text.Append("`n" + ([System.IO.File]::ReadAllText($path) -replace "`r`n", "`n").TrimEnd() + "`n")
    }
}

[System.IO.File]::WriteAllText($Output, $text.ToString(), (New-Object System.Text.UTF8Encoding $false))
"Wrote $Output ($([math]::Round((Get-Item $Output).Length / 1KB)) KB, $($components.Count) components)"
