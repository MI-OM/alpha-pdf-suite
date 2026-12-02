<#
.SYNOPSIS
  Installs the fiypdf installer, checks what it did, starts fiypdf, and uninstalls it (CI only).

.DESCRIPTION
  docs/fiypdf-plan.md, section 4 ("How CI proves it works"); decisions for review, Q47. Run on a
  throwaway runner: it installs and removes software for the current user. Each step that fails
  writes a GitHub error annotation; the script exits with 1 if any did.

    1. Installs silently, as the current user, with no administrator rights.
    2. Checks the program files, the Start menu shortcut (and no desktop shortcut, which is
       unticked by default), the "Open with" and Default apps registration, the uninstall entry, and
       that the default PDF app did not change.
    3. Starts the installed fiypdf with smoke-test.ps1, and opens a PDF through the registered class,
       as "Open with" does.
    4. Installs again over the installed copy, as an upgrade does, and checks settings are kept.
    5. Uninstalls silently, and checks the program, shortcut and registration are gone and the
       settings folder is kept.
  Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
  pwsh tools/package/installer-check.ps1 -Installer packages/fiypdf-setup-0.1.0-x64.exe -Fixture packages/large-2000-pages.pdf
#>
param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $Fixture
)

. (Join-Path $PSScriptRoot 'common.ps1')
$Installer = (Resolve-Path $Installer).Path
$Fixture = (Resolve-Path $Fixture).Path
$app = Join-Path $env:LOCALAPPDATA 'Programs\fiypdf'
$exe = Join-Path $app 'fiypdf.exe'
$settings = Join-Path $env:APPDATA 'fiypdf'
$startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\fiypdf.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'fiypdf.lnk'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B56188D-DFD5-40B4-9436-E8B98F52661A}_is1'
$classes = 'HKCU:\Software\Classes'
$userChoice = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\UserChoice'
$script:failures = 0

function Fail([string] $Title, [string] $Message) {
    "::error title=Installer ($Title)::$Message"
    $script:failures++
}

function Get-Value([string] $Key, [string] $Name) {
    $item = Get-ItemProperty -LiteralPath $Key -ErrorAction SilentlyContinue
    if ($null -eq $item) { return $null }
    if ($Name -eq '') { return $item.'(default)' }
    $item.$Name
}

function Invoke-Setup([string] $Path, [string] $Log) {
    $process = Start-Process -FilePath $Path -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Log`"" -PassThru -Wait
    $process.ExitCode
}

$choiceBefore = Get-Value $userChoice 'ProgId'

# 1. Install.
$log = Join-Path ([System.IO.Path]::GetTempPath()) 'fiypdf-install.log'
$code = Invoke-Setup $Installer $log
if ($code -ne 0) {
    Fail 'install' "Setup exited with code $code."
    if (Test-Path $log) { Get-Content $log }
    exit 1
}

# 2. What it installed.
foreach ($file in 'fiypdf.exe', 'fiypdf-engine.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'unins000.exe') {
    if (-not (Test-Path (Join-Path $app $file))) { Fail 'files' "$file is not in $app." }
}
if (-not (Test-Path $startMenu)) { Fail 'Start menu' "No shortcut at $startMenu." }
if (Test-Path $desktop) { Fail 'desktop' 'A desktop shortcut was added, though that option is off by default.' }

$command = Get-Value "$classes\fiypdf.pdf\shell\open\command" ''
if ($command -ne "`"$exe`" `"%1`"") { Fail 'Open with' "The fiypdf.pdf class opens with [$command]." }
if ($null -eq (Get-Value "$classes\.pdf\OpenWithProgids" 'fiypdf.pdf')) { Fail 'Open with' 'fiypdf.pdf is not listed for .pdf.' }
if ((Get-Value 'HKCU:\Software\RegisteredApplications' 'fiypdf') -ne 'Software\fiypdf\Capabilities') { Fail 'Default apps' 'fiypdf is not in RegisteredApplications.' }
if ((Get-Value 'HKCU:\Software\fiypdf\Capabilities\FileAssociations' '.pdf') -ne 'fiypdf.pdf') { Fail 'Default apps' 'The capabilities do not name fiypdf.pdf for .pdf.' }
if ((Get-Value 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\fiypdf.exe' '') -ne $exe) { Fail 'App Paths' 'fiypdf.exe is not registered under App Paths.' }
if ((Get-Value $userChoice 'ProgId') -ne $choiceBefore) { Fail 'default app' "The default PDF app changed from [$choiceBefore] to [$(Get-Value $userChoice 'ProgId')]." }

$name = Get-Value $uninstallKey 'DisplayName'
$version = Get-Value $uninstallKey 'DisplayVersion'
$publisher = Get-Value $uninstallKey 'Publisher'
if (-not $name) { Fail 'Apps' "No uninstall entry at $uninstallKey." }
$size = Get-FolderSize $app
Write-Notice 'Installer' ("Installed for the current user to {0}: {1} in {2} files. Settings, Apps shows [{3}], version {4}, publisher [{5}]." -f $app, (Format-Megabytes $size.Bytes), $size.Files, $name, $version, $publisher)

# 3. Start it, and open a PDF through the registered class.
& (Join-Path $PSScriptRoot 'smoke-test.ps1') -Label 'installed by the installer' -Command $exe -Fixture $Fixture -Runs 2
if ($LASTEXITCODE -ne 0) { Fail 'launch' 'The installed fiypdf did not pass the smoke test.' }
& (Join-Path $PSScriptRoot 'activate-for-file.ps1') -ProgId 'fiypdf.pdf' -File $Fixture
if ($LASTEXITCODE -ne 0) { $script:failures++ }

# 4. Install again over it, as an upgrade does; settings stay.
New-Item -ItemType Directory -Force $settings | Out-Null
$marker = Join-Path $settings 'installer-check.txt'
Set-Content -Path $marker -Value 'kept'
$code = Invoke-Setup $Installer (Join-Path ([System.IO.Path]::GetTempPath()) 'fiypdf-reinstall.log')
if ($code -ne 0) { Fail 'reinstall' "Installing over the installed copy exited with code $code." }
if (-not (Test-Path $exe)) { Fail 'reinstall' 'fiypdf.exe is gone after installing over it.' }
if (-not (Test-Path $marker)) { Fail 'reinstall' 'Installing over the installed copy removed the settings folder.' }

# 5. Uninstall. The uninstaller hands over to a copy of itself, so wait for the folder to go.
$uninstaller = Start-Process -FilePath (Join-Path $app 'unins000.exe') -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -PassThru -Wait
$deadline = (Get-Date).AddSeconds(90)
while ((Test-Path $app) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
if (Test-Path $app) { Fail 'uninstall' "$app is still there 90 seconds after uninstalling (uninstaller exit code $($uninstaller.ExitCode))." }
if (Test-Path $startMenu) { Fail 'uninstall' 'The Start menu shortcut is still there.' }
if (Test-Path "$classes\fiypdf.pdf") { Fail 'uninstall' 'The fiypdf.pdf class is still registered.' }
if ($null -ne (Get-Value "$classes\.pdf\OpenWithProgids" 'fiypdf.pdf')) { Fail 'uninstall' 'fiypdf.pdf is still listed for .pdf.' }
if (Test-Path "$classes\Applications\fiypdf.exe") { Fail 'uninstall' 'The Applications\fiypdf.exe key is still there.' }
if ($null -ne (Get-Value 'HKCU:\Software\RegisteredApplications' 'fiypdf')) { Fail 'uninstall' 'fiypdf is still in RegisteredApplications.' }
if (Test-Path 'HKCU:\Software\fiypdf') { Fail 'uninstall' 'HKCU\Software\fiypdf is still there.' }
if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\fiypdf.exe') { Fail 'uninstall' 'The App Paths entry is still there.' }
if (Test-Path $uninstallKey) { Fail 'uninstall' 'The uninstall entry is still there.' }
if (-not (Test-Path $marker)) { Fail 'uninstall' 'Uninstalling removed the settings folder, which it should keep.' }

if ($script:failures -eq 0) {
    Write-Notice 'Installer' 'Installed, opened a PDF, installed again over it, and uninstalled cleanly, keeping the settings folder.'
}
exit ([int]($script:failures -gt 0))
