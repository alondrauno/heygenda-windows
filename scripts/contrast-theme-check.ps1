<#
.SYNOPSIS
  Mail screens under a real Windows contrast theme (MAIL-UI-ACCEPTANCE T02).

.DESCRIPTION
  Turns on high contrast for this Windows session with SystemParametersInfo(SPI_SETHIGHCONTRAST), as Settings >
  Accessibility > Contrast themes does, then takes the app's own snapshots of Mail, To-do, Notes and Calendar with sample data (no --high-contrast:
  the app must notice the system setting). Each snapshot's report must say contrast=system and have no geometry or
  accessibility problem. High contrast is turned off again at the end. Runs only on a throwaway GitHub-hosted runner
  (it changes the session's display settings). Pictures go to artifacts\contrast-theme\.
#>
param([string]$Exe)

$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted") { throw "Runs only on a GitHub-hosted runner (it changes the display settings)." }
$windows = Split-Path -Parent $PSScriptRoot
if (-not $Exe) { $Exe = Get-ChildItem (Join-Path $windows "src\HeyGenda.App\bin") -Recurse -Filter HeyGenda.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName }
$out = Join-Path $windows "artifacts\contrast-theme"
New-Item -ItemType Directory -Force $out | Out-Null

Add-Type -Namespace HeyGendaTest -Name Contrast -MemberDefinition @'
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
public struct HIGHCONTRAST { public int cbSize; public int dwFlags; public string lpszDefaultScheme; }
[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
public static extern bool SystemParametersInfo(int action, int param, ref HIGHCONTRAST value, int winIni);
public static bool Set(bool on, string scheme) {
    var hc = new HIGHCONTRAST { cbSize = Marshal.SizeOf(typeof(HIGHCONTRAST)), dwFlags = on ? 1 : 0, lpszDefaultScheme = scheme };
    return SystemParametersInfo(0x0043 /* SPI_SETHIGHCONTRAST */, hc.cbSize, ref hc, 0x3 /* SPIF_UPDATEINIFILE | SPIF_SENDCHANGE */);
}
public static bool IsOn() {
    var hc = new HIGHCONTRAST { cbSize = Marshal.SizeOf(typeof(HIGHCONTRAST)) };
    return SystemParametersInfo(0x0042 /* SPI_GETHIGHCONTRAST */, hc.cbSize, ref hc, 0) && (hc.dwFlags & 1) != 0;
}
'@

$failures = @()
try {
    if (-not [HeyGendaTest.Contrast]::Set($true, "High Contrast Black")) { throw "SPI_SETHIGHCONTRAST failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    Start-Sleep -Seconds 3
    if (-not [HeyGendaTest.Contrast]::IsOn()) { throw "high contrast did not turn on" }
    Write-Host "high contrast: on"
    $states = [ordered]@{
        "inbox"   = @("--open=Mail")
        "reader"  = @("--open=Mail", "--reader-details")
        "compact" = @("--open=Mail", "--width=1024", "--height=768")
        "todo"    = @("--open=To-do")
        "notes"   = @("--open=Notes")
        "calendar" = @("--open=Calendar")
    }
    foreach ($state in $states.Keys) {
        $png = Join-Path $out "$state-contrast.png"
        $arguments = @("--demo") + $states[$state] + @("--width=1440", "--height=860", "--clock=2026-11-15T11:00:00+01:00", "--snapshot=$png", "--exit")
        $process = Start-Process -FilePath $Exe -ArgumentList $arguments -PassThru
        if (-not $process.WaitForExit(120000)) { $process.Kill(); $failures += "${state}: timed out"; continue }
        if (-not (Test-Path $png)) { $failures += "${state}: no snapshot"; continue }
        $report = Get-Content "$png.txt" -Encoding UTF8
        $bad = @($report | Where-Object { $_ -like "FAIL *" })
        if (-not ($report -contains "contrast=system")) { $bad += "the app did not use the system contrast theme ($(($report | Where-Object { $_ -like 'contrast=*' })))" }
        if (Test-Path "$png.a11y.txt") { $bad += @(Get-Content "$png.a11y.txt" -Encoding UTF8 | Select-Object -Skip 1 | ForEach-Object { "a11y: $_" }) }
        if ($bad) { $failures += ($bad | ForEach-Object { "${state}: $_" }); Write-Host "FAIL $state"; $bad | ForEach-Object { Write-Host "     $_" } }
        else { Write-Host "ok   $state (contrast=system)" }
    }
}
finally {
    [HeyGendaTest.Contrast]::Set($false, $null) | Out-Null
    Write-Host "high contrast: off"
}

$failures | Set-Content (Join-Path $out "failures.txt") -Encoding utf8
if ($failures.Count) { Write-Host "$($failures.Count) problem(s); see $out"; exit 1 }
Write-Host "All contrast-theme snapshots passed; pictures in $out"
