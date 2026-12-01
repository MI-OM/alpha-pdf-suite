<#
.SYNOPSIS
  Opens a file with an installed packaged app, as "Open with" does (Windows release plan, item 6).

.DESCRIPTION
  Uses IApplicationActivationManager.ActivateForFile, which goes through the package's file type
  registration rather than its execution alias. Reports whether the app started with the file's path;
  any problem is a warning, not a failure, until this has been seen to work on the CI runners.

.EXAMPLE
  pwsh tools/package/activate-for-file.ps1 -AppUserModelId 'PdfSuite.Spike_abc123!App' -File C:\docs\a.pdf
#>
param(
    [Parameter(Mandatory)] [string] $AppUserModelId,
    [Parameter(Mandatory)] [string] $File
)
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class FileActivation
{
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
        [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
        [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, IntPtr itemArray, out uint processId);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager
    {
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, out IntPtr item);

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHCreateShellItemArrayFromShellItem(IntPtr item, ref Guid riid, out IntPtr array);

    public static uint Activate(string appUserModelId, string path)
    {
        Guid shellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        Guid shellItemArray = new Guid("b63ea76d-1f85-456f-a19c-48159efa858b");
        IntPtr item;
        IntPtr array;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItem, out item);
        try
        {
            SHCreateShellItemArrayFromShellItem(item, ref shellItemArray, out array);
        }
        finally
        {
            Marshal.Release(item);
        }

        try
        {
            var manager = (IApplicationActivationManager)new ApplicationActivationManager();
            uint processId;
            int result = manager.ActivateForFile(appUserModelId, array, "open", out processId);
            if (result < 0)
            {
                Marshal.ThrowExceptionForHR(result);
            }

            return processId;
        }
        finally
        {
            Marshal.Release(array);
        }
    }
}
'@

try {
    $processId = [FileActivation]::Activate($AppUserModelId, $File)
    Start-Sleep -Seconds 5
    $process = Get-CimInstance Win32_Process -Filter "ProcessId = $processId"
    $leaf = Split-Path $File -Leaf
    if ($process -and $process.CommandLine -like "*$leaf*") {
        "::notice title=Opened through the PDF handler::$($process.Name) started with $leaf as its argument."
    }
    else {
        "::warning title=Opened through the PDF handler::Process $processId started, but its command line does not name the file: $($process.CommandLine)"
    }

    Stop-Process -Id $processId -ErrorAction SilentlyContinue
}
catch {
    "::warning title=Opened through the PDF handler::Activation failed: $($_.Exception.Message)"
}
