<#
.SYNOPSIS
  Checks that the app makes no network connection while reading (PRD §9), on Windows.

.DESCRIPTION
  Turns on Windows Filtering Platform connection auditing, runs the smoke test once (open, render,
  search 2,000 pages, select text), then reads the Security log. Windows logs every connection a
  process makes or tries, loopback included, with the program's path (events 5156 and 5157). The
  app and its worker must have none.

  A control connection from this script must be in the log too, or the audit cannot be trusted and
  the check fails: a check that sees nothing proves nothing.

  It changes the machine's audit policy and needs an administrator, so it is meant for a throwaway
  CI runner (Windows release plan, item 9). Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
  pwsh tools/package/network-check.ps1 -Command "$env:LOCALAPPDATA\Microsoft\WindowsApps\pdf-suite.exe" -Fixture packages/large-2000-pages.pdf
#>
param(
    [Parameter(Mandatory)] [string] $Command,
    [Parameter(Mandatory)] [string] $Fixture
)
$ErrorActionPreference = 'Stop'

auditpol /set /subcategory:"Filtering Platform Connection" /success:enable /failure:enable | Out-Null
if ($LASTEXITCODE -ne 0) {
    "::error title=Network (Windows)::Connection auditing could not be turned on; it needs an administrator."
    exit 1
}

$start = Get-Date
& (Join-Path $PSScriptRoot 'smoke-test.ps1') -Label 'network audited' -Command $Command -Fixture $Fixture -Runs 1
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# The control: this script tries a local port that nothing listens on.
$client = New-Object System.Net.Sockets.TcpClient
try { $client.Connect('127.0.0.1', 9) } catch { } finally { $client.Dispose() }
Start-Sleep -Seconds 3

$events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Security'; Id = 5156, 5157; StartTime = $start } -ErrorAction SilentlyContinue)
$records = foreach ($entry in $events) {
    $data = @{}
    foreach ($field in ([xml]$entry.ToXml()).Event.EventData.Data) { $data[$field.Name] = $field.'#text' }
    [pscustomobject]@{
        Event       = $entry.Id
        ProcessId   = [int]$data['ProcessID']
        Application = $data['Application']
        Destination = "$($data['DestAddress']):$($data['DestPort'])"
    }
}

$control = @($records | Where-Object { $_.ProcessId -eq $PID })
$app = @($records | Where-Object { $_.Application -match 'pdfsuite\.(app|pdf\.worker)\.exe$' })
"Connections audited since the start: $(@($records).Count). This script's: $($control.Count). The app's and its worker's: $($app.Count)."

if ($control.Count -eq 0) {
    "::error title=Network (Windows)::The control connection was not in the audit log, so the check cannot be trusted."
    exit 1
}

if ($app.Count -gt 0) {
    $app | ForEach-Object { "  $($_.Application) -> $($_.Destination) (event $($_.Event))" }
    "::error title=Network (Windows)::The app or its worker made a network connection while reading."
    exit 1
}

"::notice title=Network (Windows)::No connection by the app or its worker while reading 2,000 pages; the control connection was audited."
