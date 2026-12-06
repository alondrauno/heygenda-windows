# Package test of the dev setup (Todo-first desktop spec §11: T01, T03-T07 silent part, T13, T17, T27): installs, updates
# and reinstalls the real HeyGenda-dev-setup.exe silently for the runner's own Windows user, then asks the installed
# app which modules it uses (--report-features). Runs only on a throwaway GitHub-hosted runner: it deletes the
# Hey Genda Dev data folder of the user it runs as.
#   ./installer/test-setup.ps1 [-Setup artifacts/HeyGenda-dev-setup.exe]
param([string]$Setup = "artifacts/HeyGenda-dev-setup.exe")
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted") { throw "Runs only on a GitHub-hosted runner (it deletes the Hey Genda Dev data folder)." }
$Setup = (Resolve-Path $Setup).Path
$data = Join-Path $env:LOCALAPPDATA "alondra1-dev"   # BuildEnvironment.DataFolder of the dev build
$dir = Join-Path $env:RUNNER_TEMP "heygenda-dev-app"
$handoff = Join-Path $data "installer-features.json"

function Install([string[]]$Options) {
    $arguments = @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$dir`"") + $Options
    return (Start-Process $Setup -ArgumentList $arguments -Wait -PassThru).ExitCode
}

function Report {
    $log = Join-Path $data "logs\setup.log"
    Remove-Item $log -ErrorAction SilentlyContinue
    $app = Start-Process (Join-Path $dir "HeyGenda.exe") -ArgumentList "--report-features", "--exit" -Wait -PassThru
    if ($app.ExitCode -ne 0) { throw "the installed app exited with $($app.ExitCode)" }
    return (Select-String -Path $log -Pattern "^features: ").Line
}

function Expect([string]$Case, $Got, $Want) {
    if ($Got -ne $Want) { throw "$Case`: got '$Got', expected '$Want'" }
    Write-Host "ok  $Case  ($Got)"
}

function Reset {
    $uninstaller = Join-Path $dir "unins000.exe"
    if (Test-Path $uninstaller) { Start-Process $uninstaller -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}

# T01/T06: a new installation without options is To-do only.
Reset
Expect "T06 silent install, exit code" (Install @()) 0
Expect "T06 hand-off file" ((Get-Content $handoff -Raw).Trim()) '{"schemaVersion":1,"modules":{"todo":true,"mail":false,"notes":false},"origin":"installer"}'
Expect "T01 default choice" (Report) "features: todo (origin installer)"
Expect "hand-off file read once" (Test-Path $handoff) $false

# T13: an update over a profile that chose keeps the choice, even with a different option.
Expect "T13 update, exit code" (Install @("/MODULES=mail,notes")) 0
Expect "T13 no new hand-off" (Test-Path $handoff) $false
Expect "T13 choice kept" (Report) "features: todo (origin installer)"

# T03-T05: each choice on a new profile turns on exactly those modules.
foreach ($case in @(@("T03", "mail", "todo,mail"), @("T04", "notes", "todo,notes"), @("T05", "mail,notes", "todo,mail,notes"), @("todo named", "todo", "todo"))) {
    Reset
    Expect "$($case[0]) exit code" (Install @("/MODULES=$($case[1])")) 0
    Expect "$($case[0]) modules" (Report) "features: $($case[2]) (origin installer)"
}

# Uninstalling keeps the data and the choice; a reinstall uses them (and ignores a new option).
Start-Process (Join-Path $dir "unins000.exe") -ArgumentList "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART" -Wait
Expect "uninstall keeps the choice" (Test-Path (Join-Path $data "features.json")) $true
Expect "reinstall, exit code" (Install @("/MODULES=mail")) 0
Expect "reinstall keeps the choice" (Report) "features: todo (origin installer)"

# T17: the choice belongs to one Windows user. This runner user (an elevated administrator) chooses Mail and Notes; a
# new, second Windows user installs the same setup without options and gets To-do only. Neither changes the other's
# choice, and nothing is written for all users. The second user is created here and deleted afterwards.
Reset
Expect "T17 first user, exit code" (Install @("/MODULES=mail,notes")) 0
Expect "T17 first user" (Report) "features: todo,mail,notes (origin installer)"
$shared = Join-Path $env:PUBLIC "heygenda-t17"
New-Item -ItemType Directory -Force $shared | Out-Null
Copy-Item $Setup (Join-Path $shared "setup.exe")
$user = "hgt17$(Get-Random -Maximum 99999)"
$password = [guid]::NewGuid().ToString("N").Substring(0, 10) + "Aa1!"   # 14 characters: longer makes net user ask a question
net user $user $password /add | Out-Null
if ($LASTEXITCODE -ne 0) { throw "could not create the second Windows user" }
icacls $shared /grant "${user}:(OI)(CI)M" | Out-Null

# Runs a program as the second user through a scheduled task with that user's password: the task logs the user on with
# their own profile (a process started with -Credential from the runner session cannot open its desktop, and setup
# fails to initialise). A task logon needs the "log on as a batch job" right, granted to the throwaway user here.
function Grant-BatchLogon([string]$Name) {
    $sid = (New-Object System.Security.Principal.NTAccount($Name)).Translate([System.Security.Principal.SecurityIdentifier]).Value
    $cfg = Join-Path $env:RUNNER_TEMP "t17-rights.inf"
    $db = Join-Path $env:RUNNER_TEMP "t17-rights.sdb"
    secedit /export /cfg $cfg /areas USER_RIGHTS | Out-Null
    $lines = @(Get-Content $cfg)
    if ($lines -match "^SeBatchLogonRight") { $lines = $lines | ForEach-Object { if ($_ -match "^SeBatchLogonRight") { "$_,*$sid" } else { $_ } } }
    else { $lines = $lines | ForEach-Object { $_; if ($_ -eq "[Privilege Rights]") { "SeBatchLogonRight = *$sid" } } }
    $lines | Set-Content -Encoding Unicode $cfg
    secedit /configure /db $db /cfg $cfg /areas USER_RIGHTS | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "could not grant the batch logon right" }
}

function Invoke-AsUser([string]$Exe, [string]$Arguments) {
    $task = "heygenda-t17-$user"
    $action = New-ScheduledTaskAction -Execute $Exe -Argument $Arguments -WorkingDirectory $shared
    Register-ScheduledTask -TaskName $task -Action $action -User $user -Password $password -RunLevel Limited -Force | Out-Null
    try {
        Start-ScheduledTask -TaskName $task
        $until = (Get-Date).AddMinutes(5)
        do { Start-Sleep -Seconds 2; $info = Get-ScheduledTaskInfo -TaskName $task }
        while ((Get-Date) -lt $until -and ((Get-ScheduledTask -TaskName $task).State -eq "Running" -or $info.LastTaskResult -eq 267011))   # 267011: not run yet
        return $info.LastTaskResult
    }
    finally { Unregister-ScheduledTask -TaskName $task -Confirm:$false }
}

try {
    Grant-BatchLogon $user
    $setupLog = Join-Path $shared "setup-second-user.log"
    $code = Invoke-AsUser (Join-Path $shared "setup.exe") "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$setupLog`""
    if ($code -ne 0) {
        Write-Host "---- second user's setup log"
        if (Test-Path $setupLog) { Get-Content $setupLog | Write-Host } else { Write-Host "(no log written)" }
    }
    Expect "T17 second user, exit code" $code 0
    $otherProfile = (Get-CimInstance Win32_UserProfile | Where-Object { $_.LocalPath -like "*\$user*" } | Select-Object -First 1).LocalPath
    if (-not $otherProfile) { throw "no profile for the second Windows user" }
    $otherApp = Join-Path $otherProfile "AppData\Local\Programs\Hey Genda Dev\HeyGenda.exe"
    Expect "T17 second user's own installation" (Test-Path $otherApp) $true
    Expect "T17 second user's app, exit code" (Invoke-AsUser $otherApp "--report-features --exit") 0
    $otherLog = Join-Path $otherProfile "AppData\Local\$(Split-Path $data -Leaf)\logs\setup.log"
    Expect "T17 second user" ((Select-String -Path $otherLog -Pattern "^features: ").Line) "features: todo (origin installer)"
    Expect "T17 first user unchanged" (Report) "features: todo,mail,notes (origin installer)"
    Expect "T17 nothing for new users" (Test-Path (Join-Path $env:SystemDrive "Users\Default\AppData\Local\$(Split-Path $data -Leaf)")) $false
    Expect "T17 nothing for all users" (Test-Path (Join-Path $env:ProgramData (Split-Path $data -Leaf))) $false
}
finally {
    net user $user /delete | Out-Null
    Get-CimInstance Win32_UserProfile | Where-Object { $_.LocalPath -like "*\$user*" } | Remove-CimInstance -ErrorAction SilentlyContinue
    Remove-Item $shared -Recurse -Force -ErrorAction SilentlyContinue
}

# An unknown module stops setup before anything is installed or written.
Reset
Expect "unknown module refused" ((Install @("/MODULES=mail,chat")) -ne 0) $true
Expect "nothing installed" (Test-Path (Join-Path $dir "HeyGenda.exe")) $false
Expect "nothing handed off" (Test-Path $handoff) $false

Reset
Write-Host "Package test passed."
