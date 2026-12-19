# Tests WinSteady on a real PC, in the conditions a CI runner does not have: the window in light and dark
# theme, with and without administrator, the first-run guide, real maintenance jobs, a normal account kept
# out of settings and tasks, and a clean uninstall. Run it on a PC whose WinSteady data
# you do not mind losing: it uninstalls and reinstalls.
#
# Each part runs either elevated or not, so the steps are run one by one by scripts/test-local-run.ps1:
#   Install    (admin)  uninstall what is there, install the setup, run maintenance jobs through the CLI
#   Window     (both)   every page in light and dark theme, and the first-run guide, with screenshots
#   Restricted (normal) a normal account cannot change settings or start a WinSteady task
#   Uninstall  (admin)  uninstall and check nothing runs any more
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Install', 'Window', 'Restricted', 'Uninstall')][string]$Part,
    [string]$Setup,
    [string]$Out = (Join-Path (Split-Path $PSScriptRoot -Parent) '.build\local-test')
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$who = if ($admin) { 'admin' } else { 'normal' }
$log = Join-Path $Out 'results.txt'
$failures = 0
function Say([string]$text) { $line = "[$Part/$who] $text"; $line; Add-Content $log $line }
function Check([bool]$ok, [string]$what) { if ($ok) { Say "ok   $what" } else { Say "FAIL $what"; $script:failures++; Dump-State } }
# What the tasks looked like at a failure, so an intermittent one can be explained.
function Dump-State {
    $at = Get-Date -Format 'HH:mm:ss.fff'
    foreach ($name in 'running.json') {
        $path = Join-Path $data $name
        Say "     $at $name = $(if (Test-Path $path) { (Get-Content $path -Raw -ErrorAction SilentlyContinue) -replace '\s+', ' ' } else { '(none)' })"
    }
    foreach ($t in @(Get-ScheduledTask -TaskPath '\WinSteady\' -ErrorAction SilentlyContinue)) {
        $info = $t | Get-ScheduledTaskInfo
        Say "     task $($t.TaskName): $($t.State), last result $($info.LastTaskResult) at $($info.LastRunTime.ToString('HH:mm:ss'))"
    }
    try {
        $s = Get-Content (Join-Path $data 'Summary\summary.json') -Raw | ConvertFrom-Json
        $s.History | Sort-Object { [datetimeoffset]"$($_.Started)" } | Select-Object -Last 3 | ForEach-Object { Say "     history $($_.Action.Job) $($_.Status) started $($_.Started) ended $($_.Ended)" }
    } catch { Say "     summary unreadable" }
}
function Need([bool]$elevated) { if ($admin -ne $elevated) { throw "$Part must run $(if ($elevated) { 'as administrator' } else { 'without administrator' })." } }

$app = Join-Path $env:ProgramFiles 'WinSteady'
$exe = Join-Path $app 'app\WinSteady.exe'
$cli = Join-Path $app 'cli\WinSteady.Cli.exe'
$data = Join-Path $env:ProgramData 'WinSteady'
$local = Join-Path $env:LOCALAPPDATA 'WinSteady'

function Invoke-WinSteady([string[]]$arguments) {
    # Windows PowerShell turns any stderr line into an error when errors stop the script.
    $ErrorActionPreference = 'Continue'
    $text = & $cli --json @arguments 2>$null
    try { return ($text -join "`n" | ConvertFrom-Json) } catch { return [pscustomobject]@{ Code = $LASTEXITCODE; Data = "$text" } }
}
function Quiet-Setup([string]$path) { (Start-Process $path -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru).ExitCode }
function Uninstall-All {
    Get-Process WinSteady -ErrorAction SilentlyContinue | Stop-Process -Force
    $uninstaller = Join-Path $app 'unins000.exe'
    if (Test-Path $uninstaller) { Check ((Quiet-Setup $uninstaller) -eq 0) 'uninstall exits 0'; Start-Sleep 3 }
    Check (@(Get-ScheduledTask -TaskPath '\WinSteady\' -ErrorAction SilentlyContinue).Count -eq 0) 'no WinSteady task left'
    Check (-not (Test-Path $exe)) 'program removed'
}
function Last-Result([string]$job, [datetime]$since, [int]$wait = 30) {
    # The report is published a moment after the work ends.
    for ($n = 0; $n -lt $wait; $n++) {
        $summary = Get-Content (Join-Path $data 'Summary\summary.json') -Raw | ConvertFrom-Json
        $found = $summary.History | Where-Object { $_.Action.Job -eq $job -and ([datetimeoffset]"$($_.Started)").UtcDateTime -ge $since.ToUniversalTime() } |
            Sort-Object { [datetimeoffset]"$($_.Started)" } | Select-Object -Last 1
        if ($found) { return $found }
        Start-Sleep 1
    }
}

switch ($Part) {
    'Install' {
        Need $true
        if (-not $Setup -or -not (Test-Path $Setup)) { throw 'Give -Setup with the installer to test.' }
        Uninstall-All
        Check ((Quiet-Setup $Setup) -eq 0) 'setup exits 0'
        Check (Test-Path $exe) 'program installed'
        $tasks = @(Get-ScheduledTask -TaskPath '\WinSteady\' -ErrorAction SilentlyContinue)
        foreach ($name in 'Maintenance', 'Apply') { Check ($name -in $tasks.TaskName) "task $name registered" }
        Check ($tasks.Where({ $_.TaskName -eq 'Apply' }).Settings.ExecutionTimeLimit -eq 'PT10M') 'Apply task has a time limit'
        $settings = Invoke-WinSteady @('configure')
        Check ($settings.Code -eq 0) 'CLI reads the settings'
        # Real jobs through the administrator path. Each one is short.
        # An administrator repair needs typed approval, so a script that cannot answer is refused.
        $since = Get-Date
        $result = Invoke-WinSteady @('repair', 'Retrim')
        Check ($result.Code -eq 6) 'the CLI asks before a repair when nobody can answer'
        Check ($null -eq (Last-Result 'Retrim' $since 3)) 'nothing ran without the approval'
        # Answered through a console, as a person would.
        Add-Type -Path (Join-Path $PSScriptRoot 'LabConsole.cs')
        $since = Get-Date
        $r = [LabConsole]::Run($cli, 'repair Retrim', 'Run Retrim on the Windows volume? Files may change. RestoreHealth also runs SFC. Back up first. Type APPROVE to proceed.')
        Check ($r.Approved -and $r.ExitCode -eq 0) "approved repair ends cleanly (code $($r.ExitCode))"
        Check ($null -ne (Last-Result 'Retrim' $since)) 'approved repair is in history'
        $check = Invoke-WinSteady @('check')
        Check ($check.Code -in 0, 4 -and @($check.Data.Checks).Count -gt 20) "full check as administrator ($(@($check.Data.Checks).Count) readings)"
        $refused = @($check.Data.Checks | Where-Object { $_.Detail -like 'Access denied*' })
        Check ($refused.Count -eq 0) "nothing refused to an administrator ($($refused.Module -join ', '))"
    }
    'Window' {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
        Add-Type @'
using System; using System.Drawing; using System.Runtime.InteropServices;
public static class Shot {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct RECT { public int L, T, R, B; }
    public static void Save(IntPtr h, string path) {
        RECT r; GetWindowRect(h, out r);
        using (var b = new Bitmap(Math.Max(1, r.R - r.L), Math.Max(1, r.B - r.T)))
        using (var g = Graphics.FromImage(b)) {
            IntPtr dc = g.GetHdc(); PrintWindow(h, dc, 2); g.ReleaseHdc(dc);
            b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}
'@ -ReferencedAssemblies System.Drawing
        # Window sizes in real pixels, so screenshots are not cut or padded on a scaled display.
        $null = [Shot]::SetProcessDPIAware()
        $A = [Windows.Automation.AutomationElement]
        $themeFile = Join-Path $local 'theme.txt'
        $setupFile = Join-Path $local 'setup-done.txt'
        $oldTheme = if (Test-Path $themeFile) { Get-Content $themeFile -Raw } else { $null }
        $oldSetup = if (Test-Path $setupFile) { Get-Content $setupFile -Raw } else { $null }
        New-Item -ItemType Directory -Force $local | Out-Null
        function Open {
            Get-Process WinSteady -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep 1
            $p = Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
            for ($n = 0; $n -lt 40; $n++) { Start-Sleep -Milliseconds 500; $p.Refresh(); if ($p.MainWindowHandle -ne 0) { break } }
            Start-Sleep 3
            $p
        }
        function Texts($element) {
            $all = $element.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
            foreach ($e in $all) { try { $e.Current.Name } catch { } }
        }
        function Pass([string]$name) {
            $start = Get-Date
            $p = Open
            Check ($p.MainWindowHandle -ne 0) "$name window opens"
            if ($p.MainWindowHandle -eq 0) { return }
            $window = $A::FromHandle($p.MainWindowHandle)
            $items = foreach ($list in 'Navigation', 'Settings navigation') {
                $box = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.PropertyCondition]::new($A::NameProperty, $list))
                if ($box) { $box.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, [Windows.Automation.ControlType]::ListItem)) }
            }
            Check (@($items).Count -ge 6) "$name has its pages ($(@($items).Count))"
            foreach ($item in $items) {
                $page = $item.Current.Name
                $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Milliseconds 1500
                $p.Refresh()
                if ($p.HasExited) { Check $false "$name $page keeps the app open"; return }
                [Shot]::Save($p.MainWindowHandle, (Join-Path $Out "$name-$page.png"))
                $words = (Texts $window) -join ' '
                Check ($words -notmatch 'Exception|NullReference|Object reference|StackTrace') "$name $page shows no error text"
            }
            $p.Refresh()
            Check (-not $p.HasExited) "$name app still running"
            $crashes = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026; StartTime = $start } -ErrorAction SilentlyContinue | Where-Object { $_.Message -match 'WinSteady' })
            Check ($crashes.Count -eq 0) "$name no crash in the event log"
            Get-Process WinSteady -ErrorAction SilentlyContinue | Stop-Process -Force
        }
        try {
            Set-Content $setupFile 'done'
            foreach ($theme in @{ n = 'light'; v = 1 }, @{ n = 'dark'; v = 2 }) {
                Set-Content $themeFile $theme.v -NoNewline
                Pass "$who-$($theme.n)"
            }
            # First run: the guide.
            Remove-Item $setupFile -ErrorAction SilentlyContinue
            $p = Open
            Check ($p.MainWindowHandle -ne 0) 'guide window opens'
            if ($p.MainWindowHandle -ne 0) {
                [Shot]::Save($p.MainWindowHandle, (Join-Path $Out "$who-guide.png"))
                $words = (Texts ($A::FromHandle($p.MainWindowHandle))) -join ' '
                Check ($words -notmatch 'Exception|NullReference|Object reference') 'guide shows no error text'
            }
            Get-Process WinSteady -ErrorAction SilentlyContinue | Stop-Process -Force
        }
        finally {
            if ($null -ne $oldTheme) { Set-Content $themeFile $oldTheme -NoNewline } else { Remove-Item $themeFile -ErrorAction SilentlyContinue }
            if ($null -ne $oldSetup) { Set-Content $setupFile $oldSetup -NoNewline } else { Remove-Item $setupFile -ErrorAction SilentlyContinue }
        }
    }
    'Restricted' {
        Need $false
        foreach ($file in 'Shared\settings.json', 'Machine\settings.json') {
            $wrote = try { [IO.File]::OpenWrite((Join-Path $data $file)).Dispose(); $true } catch { $false }
            Check (-not $wrote) "a normal account cannot write $file"
        }
        Check (!(Test-Path (Join-Path $data 'Shared\request.json'))) 'no request file'
        $service = New-Object -ComObject Schedule.Service; $service.Connect()
        $started = try { $null = $service.GetFolder('\WinSteady').GetTask('Apply').Run($null); $true } catch { $false }
        Check (-not $started) 'a normal account cannot start the Apply task'
    }
    'Uninstall' {
        Need $true
        Uninstall-All
    }
}
if ($failures) { Say "$failures failed"; exit 1 }
Say 'passed'
