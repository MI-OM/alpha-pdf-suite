<#
.SYNOPSIS
  Opens a file with an installed packaged app, as "Open with" does (Windows release plan, item 6).

.DESCRIPTION
  Windows registers a packaged desktop app's file types under a class of its own (a ProgID such as
  "AppX4f…") listed in the file type's OpenWithProgids, with the app's AppUserModelID beside it.
  "Open with" runs the file through that class. This does the same with ShellExecuteEx, naming the
  class, then reports whether the app started with the file's path. IApplicationActivationManager's
  ActivateForFile cannot be used: it serves UWP contracts, and Windows refuses it for full-trust
  desktop apps ("This app does not support the contract specified"; CI at ca0a3c8).

  It worked on the CI runner at e598319, so a failure is now an error.

  With -ProgId instead, it opens the file through that class, as the installer registers it
  (docs/fiypdf-plan.md, section 4), after checking the class is listed for the file type.

.EXAMPLE
  pwsh tools/package/activate-for-file.ps1 -AppUserModelId 'fiypdf.Preview_abc123!App' -File C:\docs\a.pdf
  pwsh tools/package/activate-for-file.ps1 -ProgId 'fiypdf.pdf' -File C:\docs\a.pdf
#>
param(
    [Parameter(Mandatory, ParameterSetName = 'Package')] [string] $AppUserModelId,
    [Parameter(Mandatory, ParameterSetName = 'Class')] [string] $ProgId,
    [Parameter(Mandatory)] [string] $File,
    [string] $Extension = '.pdf',
    [string] $ProcessName = 'fiypdf'
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ShellOpen
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public IntPtr Window;
        public string Verb;
        public string File;
        public string Parameters;
        public string Directory;
        public int Show;
        public IntPtr InstanceApp;
        public IntPtr IdList;
        public string Class;
        public IntPtr ClassKey;
        public uint HotKey;
        public IntPtr IconOrMonitor;
        public IntPtr Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);

    // Opens the file through the named class, as "Open with" does.
    public static void OpenWithClass(string path, string progId)
    {
        const uint ClassName = 0x1, NoUi = 0x400;
        var info = new ShellExecuteInfo
        {
            Size = Marshal.SizeOf(typeof(ShellExecuteInfo)),
            Mask = ClassName | NoUi,
            Verb = "open",
            File = path,
            Class = progId,
            Show = 1,
        };
        if (!ShellExecuteExW(ref info))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
'@

try {
    # The package's class for this file type: listed for the type, and naming this app.
    $progIds = (Get-Item "Registry::HKEY_CURRENT_USER\Software\Classes\$Extension\OpenWithProgids" -ErrorAction SilentlyContinue).Property
    if ($PSCmdlet.ParameterSetName -eq 'Class') {
        $progId = $progIds | Where-Object { $_ -eq $ProgId } | Select-Object -First 1
        $wanted = $ProgId
    }
    else {
        $progId = $progIds | Where-Object {
            (Get-ItemProperty "Registry::HKEY_CURRENT_USER\Software\Classes\$_\Application" -ErrorAction SilentlyContinue).AppUserModelID -eq $AppUserModelId
        } | Select-Object -First 1
        $wanted = $AppUserModelId
    }
    if (-not $progId) {
        "::error title=Opened through the PDF handler::No class for $Extension names $wanted under OpenWithProgids ($($progIds -join ', '))."
        exit 1
    }

    $before = @(Get-Process $ProcessName -ErrorAction SilentlyContinue | ForEach-Object Id)
    [ShellOpen]::OpenWithClass((Resolve-Path $File).Path, $progId)
    Start-Sleep -Seconds 8
    $leaf = Split-Path $File -Leaf
    $started = @(Get-CimInstance Win32_Process -Filter "Name = '$ProcessName.exe'" | Where-Object { $before -notcontains $_.ProcessId })
    $match = $started | Where-Object { $_.CommandLine -like "*$leaf*" } | Select-Object -First 1
    if ($match) {
        "::notice title=Opened through the PDF handler::Through $progId, the app started with $leaf as its argument."
    }
    elseif ($started) {
        "::error title=Opened through the PDF handler::The app started, but its command line does not name the file: $($started[0].CommandLine)"
    }
    else {
        "::error title=Opened through the PDF handler::No new app process after opening $leaf through $progId."
    }

    $started | ForEach-Object { Stop-Process -Id $_.ProcessId -ErrorAction SilentlyContinue }
    if (-not $match) { exit 1 }
}
catch {
    "::error title=Opened through the PDF handler::Opening failed: $($_.Exception.Message)"
    exit 1
}
