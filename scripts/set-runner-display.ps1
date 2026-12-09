<#
.SYNOPSIS
  Gives a GitHub-hosted Windows runner a screen large enough for the snapshot sizes.

.DESCRIPTION
  The runner's display is 1024x768, and Windows keeps a window inside the screen, so a 1280, 1600 or 2048 px wide
  snapshot window was quietly made 1044x788. This sets the display to 2560x1440 (Set-DisplayResolution, Windows
  Server) and fails when the screen is still smaller than that. Runs only on a GitHub-hosted runner.
#>
param([int]$Width = 2560, [int]$Height = 1440)
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted") { throw "Runs only on a GitHub-hosted runner (it changes the display)." }
Set-DisplayResolution -Width $Width -Height $Height -Force
Start-Sleep -Seconds 2
Add-Type -AssemblyName System.Windows.Forms
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
Write-Host "screen: $($screen.Width)x$($screen.Height)"
if ($screen.Width -lt $Width -or $screen.Height -lt $Height) { throw "the screen is $($screen.Width)x$($screen.Height), not ${Width}x${Height}" }
