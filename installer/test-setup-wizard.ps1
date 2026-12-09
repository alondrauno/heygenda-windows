# Interactive setup test (Todo-first desktop spec §11 T07, INST-01): drives the real HeyGenda-dev-setup.exe wizard with
# UI Automation, the way a user clicks through it, for the runner's own Windows user:
#   1. Back and Next keep the choice: tick Mail on "Choose your features", go Back, come Next again, install. The
#      choice handed to the app is exactly Mail (Notes stays off) and the installed app starts with To-do and Mail.
#   2. Cancel on a new profile: tick Mail and Notes, Cancel, confirm. Nothing is installed and nothing is written.
#   3. Cancel over a profile that already chose: the page is skipped and the saved choice is byte for byte unchanged.
#   4. Keyboard only (T26): Enter, Alt+B, arrows and space take the wizard through a Notes-only install.
# Runs only on a throwaway GitHub-hosted runner (it deletes the Hey Genda Dev data folder of the user it runs as) with
# Windows PowerShell 5.1 (System.Windows.Automation):
#   powershell -NoProfile -ExecutionPolicy Bypass -File installer/test-setup-wizard.ps1 [-Setup artifacts/HeyGenda-dev-setup.exe]
param([string]$Setup = "artifacts/HeyGenda-dev-setup.exe")
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted") { throw "Runs only on a GitHub-hosted runner (it deletes the Hey Genda Dev data folder)." }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
$Setup = (Resolve-Path $Setup).Path
$data = Join-Path $env:LOCALAPPDATA "alondra1-dev"
$dir = Join-Path $env:RUNNER_TEMP "heygenda-wizard-app"
$handoff = Join-Path $data "installer-features.json"
$evidence = Join-Path $env:RUNNER_TEMP "setup-wizard"
New-Item -ItemType Directory -Force $evidence | Out-Null

$AE = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$True_ = [System.Windows.Automation.Condition]::TrueCondition

function Expect([string]$Case, $Got, $Want) {
    if ($Got -ne $Want) { throw "$Case`: got '$Got', expected '$Want'" }
    Write-Host "ok  $Case  ($Got)"
}

function Clean([string]$Name) { return ($Name -replace "&", "").Trim() }

# Inno Setup's controls (TNewButton, TNewCheckListBox, ...) reach UI Automation only as panes with a name and a window
# handle, without Invoke or Toggle patterns. Buttons are pressed with BM_CLICK, posted so that a modal box opened by the
# click (Cancel asks "Exit Setup?") does not block this script.
Add-Type -Namespace HeyGendaTest -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
'@

# The wizard window ("Setup - Hey Genda Dev"; it belongs to the setup's own child process).
function Wizard {
    $until = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $until) {
        foreach ($w in $AE::RootElement.FindAll($Scope::Children, $True_)) {
            if ($w.Current.Name -like "Setup - Hey Genda Dev*") { return $w }
        }
        Start-Sleep -Milliseconds 250
    }
    throw "the setup window did not appear"
}

function Dump($Root, [string]$File) {
    $lines = foreach ($e in $Root.FindAll($Scope::Descendants, $True_)) {
        "{0} | {1} | {2} | {3}" -f $e.Current.ControlType.ProgrammaticName, $e.Current.ClassName, $e.Current.Name, $e.Current.BoundingRectangle
    }
    $lines | Out-File -Encoding utf8 (Join-Path $evidence $File)
}

# Waits until the wizard shows a page whose heading is $Heading.
function WaitPage($Wizard, [string]$Heading) {
    $until = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $until) {
        foreach ($e in $Wizard.FindAll($Scope::Descendants, $True_)) {
            if ((Clean $e.Current.Name) -eq $Heading -and -not $e.Current.IsOffscreen) { Write-Host "    page: $Heading"; return }
        }
        Start-Sleep -Milliseconds 250
    }
    Dump $Wizard "timeout-$($Heading -replace '\W', '-').txt"
    throw "the page '$Heading' did not appear"
}

function Button($Root, [string]$Name) {
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until) {
        foreach ($e in $Root.FindAll($Scope::Descendants, $True_)) {
            $isButton = $e.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -or $e.Current.ClassName -in @("TNewButton", "Button")
            if ($isButton -and (Clean $e.Current.Name) -like $Name -and $e.Current.IsEnabled -and -not $e.Current.IsOffscreen) { return $e }
        }
        Start-Sleep -Milliseconds 250
    }
    Dump $Root "no-button-$($Name -replace '\W', '-').txt"
    throw "no button '$Name'"
}

function Click($Root, [string]$Name) {
    $b = Button $Root $Name
    $handle = [IntPtr]$b.Current.NativeWindowHandle
    if ($handle -eq [IntPtr]::Zero) { throw "button '$Name' has no window handle" }
    [HeyGendaTest.Win]::PostMessage($handle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # BM_CLICK
    Start-Sleep -Milliseconds 600
}

# Ticks or clears an option of "Choose your features" (index 1 Mail, 2 Notes) as a user does: the option list gets the
# focus, the item is chosen with the arrow keys and toggled with the space bar.
function Toggle($Wizard, [int]$Index) {
    $list = $Wizard.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, "TNewCheckListBox")))
    if (-not $list) { Dump $Wizard "no-checklist.txt"; throw "no option list on the features page" }
    [HeyGendaTest.Win]::SetForegroundWindow([IntPtr]$Wizard.Current.NativeWindowHandle) | Out-Null
    # Inno gives the list the focus when the page opens; UI Automation cannot focus it (it is a pane), so try only.
    try { $list.SetFocus() } catch { Write-Host "    (focus stays where the wizard put it)" }
    Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait("{HOME}")
    for ($i = 0; $i -lt $Index; $i++) { [System.Windows.Forms.SendKeys]::SendWait("{DOWN}") }
    [System.Windows.Forms.SendKeys]::SendWait(" ")
    Start-Sleep -Milliseconds 300
}

# The option states as UI Automation reports them (for the log; the hand-off file is the authoritative result).
function States($Wizard) {
    $list = $Wizard.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, "TNewCheckListBox")))
    if (-not $list) { return "(no list)" }
    $items = foreach ($e in $list.FindAll($Scope::Children, $True_)) {
        $state = "?"
        try { $state = $e.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState } catch { }
        "$($e.Current.Name)=$state"
    }
    return ($items -join "; ")
}

function StartWizard([string[]]$Options) {
    $arguments = @("/DIR=`"$dir`"") + $Options
    return Start-Process $Setup -ArgumentList $arguments -PassThru
}

function Reset {
    $uninstaller = Join-Path $dir "unins000.exe"
    if (Test-Path $uninstaller) { Start-Process $uninstaller -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
}

function ConfirmCancel {
    # Inno Setup asks "Exit Setup?" in a message box of the setup process.
    $until = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $until) {
        foreach ($w in $AE::RootElement.FindAll($Scope::Children, $True_)) {
            foreach ($d in $w.FindAll($Scope::Children, (New-Object System.Windows.Automation.PropertyCondition($AE::ClassNameProperty, "#32770")))) {
                Write-Host "    confirm: $($d.Current.Name)"
                Click $d "Yes"
                return
            }
            if ($w.Current.ClassName -eq "#32770" -and $w.Current.Name -like "*Setup*") {
                Write-Host "    confirm: $($w.Current.Name)"
                Click $w "Yes"
                return
            }
        }
        Start-Sleep -Milliseconds 250
    }
    throw "no exit confirmation"
}

# ---------- 1. Back and Next keep the choice ----------
Reset
$process = StartWizard @()
$w = Wizard
WaitPage $w "Welcome to Hey Genda"
Click $w "Next*"
WaitPage $w "Select Destination Location"
Click $w "Next*"
WaitPage $w "Choose your features"
Write-Host "    options at first: $(States $w)"
Toggle $w 1
Write-Host "    options after ticking Mail: $(States $w)"
Click $w "*Back"
WaitPage $w "Select Destination Location"
Click $w "Next*"
WaitPage $w "Choose your features"
Write-Host "    options after Back and Next: $(States $w)"
Dump $w "features-page-after-back.txt"
Click $w "Next*"
WaitPage $w "Select Additional Tasks"
Click $w "Next*"
WaitPage $w "Ready to Install"
Expect "T07 nothing written before installing" (Test-Path $handoff) $false
Click $w "Install"
WaitPage $w "Hey Genda is ready"
Expect "T07 Back and Next kept the choice (hand-off)" ((Get-Content $handoff -Raw).Trim()) '{"schemaVersion":1,"modules":{"todo":true,"mail":true,"notes":false},"origin":"installer"}'
# Finish ("Launch Hey Genda" stays ticked, as most users leave it), close that app, then ask the installed app.
Click $w "Finish"
$process.WaitForExit(60000) | Out-Null
Expect "T07 setup exit code" $process.ExitCode 0
$until = (Get-Date).AddSeconds(20)
while ((Get-Date) -lt $until -and -not (Get-Process HeyGenda -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir*" })) { Start-Sleep -Milliseconds 500 }
Start-Sleep -Seconds 3   # let the launched app take the hand-off before it is closed
Get-Process HeyGenda -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir*" } | Stop-Process -Force
Start-Sleep -Seconds 1
$log = Join-Path $data "logs\setup.log"
Remove-Item $log -ErrorAction SilentlyContinue
$app = Start-Process (Join-Path $dir "HeyGenda.exe") -ArgumentList "--report-features", "--exit" -Wait -PassThru
Expect "T07 installed app, exit code" $app.ExitCode 0
Expect "T07 installed app uses the choice" ((Select-String -Path $log -Pattern "^features: ").Line) "features: todo,mail (origin installer)"

# ---------- 2. Cancel on a new profile ----------
Reset
$process = StartWizard @()
$w = Wizard
WaitPage $w "Welcome to Hey Genda"
Click $w "Next*"
WaitPage $w "Select Destination Location"
Click $w "Next*"
WaitPage $w "Choose your features"
Toggle $w 1
Toggle $w 2
Write-Host "    options before Cancel: $(States $w)"
Click $w "Cancel"
ConfirmCancel
$process.WaitForExit(60000) | Out-Null
Expect "T07 cancelled setup exit code" $process.ExitCode 2   # Inno Setup: cancelled before installing
Expect "T07 cancel installs nothing" (Test-Path (Join-Path $dir "HeyGenda.exe")) $false
Expect "T07 cancel hands nothing off" (Test-Path $handoff) $false
Expect "T07 cancel writes no choice" (Test-Path (Join-Path $data "features.json")) $false

# ---------- 3. Cancel over a profile that already chose ----------
Reset
New-Item -ItemType Directory -Force $data | Out-Null
$saved = '{"schemaVersion":1,"modules":{"todo":true,"mail":false,"notes":true},"origin":"settings","updatedUtc":"2026-12-01T00:00:00Z"}'
[System.IO.File]::WriteAllText((Join-Path $data "features.json"), $saved)
$before = (Get-FileHash (Join-Path $data "features.json")).Hash
$process = StartWizard @()
$w = Wizard
WaitPage $w "Welcome to Hey Genda"
Click $w "Next*"
WaitPage $w "Select Destination Location"
Click $w "Next*"
# The features page is skipped for a profile that chose: the next page is Additional Tasks.
WaitPage $w "Select Additional Tasks"
Click $w "Cancel"
ConfirmCancel
$process.WaitForExit(60000) | Out-Null
Expect "T07 existing choice: features page skipped and setup cancelled" $process.ExitCode 2   # Inno Setup: cancelled before installing
Expect "T07 existing choice unchanged" (Get-FileHash (Join-Path $data "features.json")).Hash $before
Expect "T07 existing choice: nothing handed off" (Test-Path $handoff) $false

# ---------- 4. Keyboard only (T26) ----------
# Enter presses the default button (Next, Install, Finish), Alt+B goes Back, and on "Choose your features" the option
# list has the focus: arrows choose an option and the space bar ticks it. No mouse and no button message.
function Keys($Wizard, [string]$Keys) {
    [HeyGendaTest.Win]::SetForegroundWindow([IntPtr]$Wizard.Current.NativeWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Milliseconds 600
}
Reset
$process = StartWizard @()
$w = Wizard
WaitPage $w "Welcome to Hey Genda"
Keys $w "{ENTER}"
WaitPage $w "Select Destination Location"
Keys $w "{ENTER}"
WaitPage $w "Choose your features"
Keys $w "{HOME}{DOWN}{DOWN} "
Write-Host "    options after arrows and space: $(States $w)"
Keys $w "%b"
WaitPage $w "Select Destination Location"
Keys $w "{ENTER}"
WaitPage $w "Choose your features"
Dump $w "features-page-keyboard.txt"
Keys $w "{ENTER}"
WaitPage $w "Select Additional Tasks"
Keys $w "{ENTER}"
WaitPage $w "Ready to Install"
Keys $w "{ENTER}"
WaitPage $w "Hey Genda is ready"
Expect "T26 keyboard only: Notes chosen with arrows and space, kept across Alt+B (hand-off)" ((Get-Content $handoff -Raw).Trim()) '{"schemaVersion":1,"modules":{"todo":true,"mail":false,"notes":true},"origin":"installer"}'
Keys $w "{ENTER}"
$process.WaitForExit(60000) | Out-Null
Expect "T26 keyboard only: setup exit code" $process.ExitCode 0
Start-Sleep -Seconds 3
Get-Process HeyGenda -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir*" } | Stop-Process -Force
Start-Sleep -Seconds 1

Reset
Write-Host "Setup wizard test passed."
