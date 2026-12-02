<#
.SYNOPSIS
  Turns on a Windows contrast theme, starts fiypdf with a PDF, and checks it takes the theme's
  colours (CI only: it changes a display setting).

.DESCRIPTION
  docs/fiypdf-plan.md §5, phase 5; decisions for review, Q49 and Q52. Run only on a throwaway CI
  runner: it turns on "High Contrast Black" for the session and turns it off again at the end.

  With the contrast theme on, fiypdf draws everything it owns in the theme's window, text and
  highlight colours. The check captures the window and counts the pixels that are exactly the
  theme's window colour: the canvas, command bar, rail and status bar are, so at least a fifth of the
  window must be. It also checks fiypdf is still running, and saves the picture beside the fixture
  for the run's artifacts. Works in Windows PowerShell 5.1 and PowerShell 7.

.EXAMPLE
  pwsh tools/package/contrast-check.ps1 -Command C:\portable\fiypdf.exe -Fixture packages/large-2000-pages.pdf -Picture contrast.png
#>
param(
    [Parameter(Mandatory)] [string] $Command,
    [Parameter(Mandatory)] [string] $Fixture,
    [string] $Picture
)

. (Join-Path $PSScriptRoot 'common.ps1')
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ContrastTheme
{
    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public int Size;
        public int Flags;
        public IntPtr Scheme;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int param, ref HighContrast value, int flags);

    [DllImport("user32.dll")]
    public static extern uint GetSysColor(int index);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr hdc, int flags);

    // SPI_SETHIGHCONTRAST, with HCF_HIGHCONTRASTON, telling running apps (SPIF_SENDCHANGE).
    public static bool Set(bool on, string scheme)
    {
        IntPtr name = Marshal.StringToHGlobalUni(scheme);
        try
        {
            var value = new HighContrast { Size = Marshal.SizeOf(typeof(HighContrast)), Flags = on ? 1 : 0, Scheme = on ? name : IntPtr.Zero };
            return SystemParametersInfo(0x0043, value.Size, ref value, 0x2);
        }
        finally
        {
            Marshal.FreeHGlobal(name);
        }
    }

    // GetSysColor gives 0x00BBGGRR.
    public static int WindowColour()
    {
        uint bgr = GetSysColor(5);
        return (int)(((bgr & 0xFF) << 16) | (bgr & 0xFF00) | ((bgr >> 16) & 0xFF));
    }
}
'@

$failed = $false
if (-not [ContrastTheme]::Set($true, 'High Contrast Black')) {
    "::error title=Contrast theme::Windows would not turn on a contrast theme on this runner."
    exit 1
}
try {
    Start-Sleep -Seconds 3
    $window = [ContrastTheme]::WindowColour()
    "Contrast theme on; the window colour is #{0:X6}." -f $window

    $process = Start-Process -FilePath $Command -ArgumentList "`"$((Resolve-Path $Fixture).Path)`"" -PassThru
    try {
        $deadline = (Get-Date).AddSeconds(60)
        while ($process.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300; $process.Refresh() }
        Start-Sleep -Seconds 8
        $process.Refresh()
        if ($process.HasExited) {
            "::error title=Contrast theme::fiypdf exited (code $($process.ExitCode)) under the contrast theme."
            exit 1
        }

        $rect = New-Object ContrastTheme+Rect
        [ContrastTheme]::GetWindowRect($process.MainWindowHandle, [ref]$rect) | Out-Null
        $width = $rect.Right - $rect.Left
        $height = $rect.Bottom - $rect.Top
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $hdc = $graphics.GetHdc()
        [ContrastTheme]::PrintWindow($process.MainWindowHandle, $hdc, 2) | Out-Null
        $graphics.ReleaseHdc($hdc)
        $graphics.Dispose()

        $same = 0
        $total = 0
        $colours = @{}
        for ($y = 0; $y -lt $height; $y += 4) {
            for ($x = 0; $x -lt $width; $x += 4) {
                $c = $bitmap.GetPixel($x, $y)
                $total++
                # Widened first: PowerShell shifts a [byte] as a byte, which loses red and green.
                $rgb = ([int]$c.R -shl 16) -bor ([int]$c.G -shl 8) -bor [int]$c.B
                $colours[$rgb] = 1 + [int]$colours[$rgb]
                if ($rgb -eq $window) { $same++ }
            }
        }

        # What the picture holds, so a failure says whether fiypdf or the capture is at fault.
        $common = $colours.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 5 | ForEach-Object { '#{0:X6} {1:P0}' -f $_.Key, ($_.Value / [math]::Max(1, $total)) }
        "Most common colours in the window: $($common -join ', ')."
        if ($Picture) { $bitmap.Save($Picture, [System.Drawing.Imaging.ImageFormat]::Png) }
        $bitmap.Dispose()

        $share = if ($total -gt 0) { $same / $total } else { 0 }
        $summary = "{0:P0} of the window ({1} by {2}) is the theme's window colour #{3:X6}." -f $share, $width, $height, $window
        if ($share -ge 0.2) {
            Write-Notice 'Contrast theme' "fiypdf follows the contrast theme: $summary"
        }
        else {
            "::error title=Contrast theme::fiypdf does not follow the contrast theme: $summary"
            $failed = $true
        }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill() }
    }
}
finally {
    [ContrastTheme]::Set($false, 'High Contrast Black') | Out-Null
}

exit ([int]$failed)
