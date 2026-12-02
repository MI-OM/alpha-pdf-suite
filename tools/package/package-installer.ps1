<#
.SYNOPSIS
  Builds the fiypdf installer, fiypdf-setup-<version>-x64.exe, from a published folder.

.DESCRIPTION
  Uses Inno Setup 6's compiler, ISCC.exe, with tools/package/fiypdf.iss (docs/fiypdf-plan.md,
  section 4; decisions for review, Q47). GitHub's Windows runners have Inno Setup installed; this
  script does not download it. The installer's page pictures are drawn first, by
  tools/brand/make-icons.ps1. The installer is not signed (decision A7): Windows SmartScreen warns
  before running it until a signing route is set up.
  Works in Windows PowerShell 5.1 and PowerShell 7, on Windows.

.EXAMPLE
  pwsh tools/package/package-installer.ps1 -Layout artifacts/package/win-x64-aot/app -OutputDirectory artifacts/package/out
#>
param(
    [Parameter(Mandatory)] [string] $Layout,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $Version = '0.1.0'
)

. (Join-Path $PSScriptRoot 'common.ps1')

$compiler = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) { $compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $compiler) { throw 'Inno Setup 6 (ISCC.exe) was not found. It is installed on GitHub''s Windows runners; elsewhere, install it from https://jrsoftware.org/isinfo.php.' }

$Layout = (Resolve-Path $Layout).Path
if (-not (Test-Path (Join-Path $Layout "$($PackageInfo.Command).exe"))) { throw "$Layout has no $($PackageInfo.Command).exe." }
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path $OutputDirectory).Path

$pictures = Join-Path ([System.IO.Path]::GetTempPath()) "fiypdf-installer-pictures-$PID"
& (Join-Path $RepoRoot 'tools/brand/make-icons.ps1') -InstallerPictures -Output $pictures | Out-Null
try {
    $script = Join-Path $PSScriptRoot 'fiypdf.iss'
    Invoke-Native $compiler @('/Q', "/DAppVersion=$Version", "/DSourceDir=$Layout", "/DOutputDir=$OutputDirectory",
        "/DPicturesDir=$pictures", "/DRepoRoot=$RepoRoot", $script)
}
finally {
    Remove-Item -Recurse -Force $pictures -ErrorAction SilentlyContinue
}

$installer = Join-Path $OutputDirectory "fiypdf-setup-$Version-x64.exe"
if (-not (Test-Path $installer)) { throw "Inno Setup finished, but $installer is not there." }
# ISCC.exe carries no version in its file details; Inno Setup's own uninstall entry does.
$version = @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
    'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1') |
    ForEach-Object { (Get-ItemProperty $_ -ErrorAction SilentlyContinue).DisplayVersion } | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { $version = '6 (version not recorded)' }
Write-Notice 'Installer' ("{0}: {1}, built with Inno Setup {2}; not signed" -f (Split-Path $installer -Leaf), (Format-Megabytes (Get-Item $installer).Length), $version)
