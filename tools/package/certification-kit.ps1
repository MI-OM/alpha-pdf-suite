<#
.SYNOPSIS
  Runs the Windows App Certification Kit on the MSIX and reports its findings (Windows release plan, item 12).

.DESCRIPTION
  The Microsoft Store runs these tests on every submission, so failures are cheaper to find here.
  Each failed test becomes an error annotation and each warning a warning annotation, with the
  kit's own messages; the overall result is a notice. The script exits with 0 either way: the
  package still has a test identity and placeholder icons, so for now the findings are a list to
  work through, not a gate.

  Needs an administrator, and the package's certificate trusted, as on the CI runner.

.EXAMPLE
  pwsh tools/package/certification-kit.ps1 -Package packages/pdf-suite-win-x64.msix
#>
param(
    [Parameter(Mandatory)] [string] $Package,
    [int] $TimeoutMinutes = 45
)
$ErrorActionPreference = 'Stop'

$kit = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\App Certification Kit\appcert.exe'
if (-not (Test-Path $kit)) {
    "::notice title=Certification kit::The Windows App Certification Kit is not installed on this runner ($kit)."
    exit 0
}

$package = (Resolve-Path $Package).Path
$report = Join-Path ([System.IO.Path]::GetTempPath()) 'appcert-report.xml'
Remove-Item $report -ErrorAction SilentlyContinue

& $kit reset | Out-Null
$process = Start-Process -FilePath $kit -ArgumentList 'test', '-appxpackagepath', "`"$package`"", '-reportoutputpath', "`"$report`"" -PassThru -NoNewWindow
if (-not $process.WaitForExit($TimeoutMinutes * 60 * 1000)) {
    $process.Kill()
    "::warning title=Certification kit::It did not finish within $TimeoutMinutes minutes."
    exit 0
}

if (-not (Test-Path $report)) {
    "::warning title=Certification kit::It exited with $($process.ExitCode) and wrote no report."
    exit 0
}

[xml]$xml = Get-Content $report -Raw
$overall = $xml.REPORT.OVERALL_RESULT
$counts = @{}
foreach ($test in $xml.SelectNodes('//TEST')) {
    $result = "$($test.RESULT.'#cdata-section')$($test.RESULT.'#text')".Trim()
    $counts[$result] = 1 + [int]$counts[$result]
    if ($result -in 'FAIL', 'WARNING') {
        $messages = @($test.SelectNodes('.//MESSAGE') | ForEach-Object { $_.TEXT }) -join ' '
        $level = if ($result -eq 'FAIL') { 'error' } else { 'warning' }
        "::${level} title=Certification kit: $($test.NAME)::$($messages.Substring(0, [Math]::Min(900, $messages.Length)))"
    }
}

$summary = ($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Value) $($_.Name.ToLowerInvariant())" }) -join ', '
"::notice title=Certification kit::Overall: $overall ($summary)."
