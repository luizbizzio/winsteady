# Installs WinSteady on a disposable machine (a CI runner) and checks what only shows up after installing:
# the protected folders, the Windows tasks and the narrow delegation for an ordinary account.
# Upgrade starts from the newest hash-pinned published release older than the candidate.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Setup, [switch]$Upgrade,
    [ValidateSet('x64','arm64')][string]$Architecture='x64')
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:HOST_KIND -ne 'github-hosted' -or
    $env:RUNNER_ARCH -ne $Architecture -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() -ne $Architecture) {
    throw 'Only disposable, native GitHub-hosted Windows runners are supported.'
}
$Setup=(Resolve-Path -LiteralPath $Setup).Path
$sums=Get-Content (Join-Path (Split-Path $Setup) 'SHA256SUMS.txt')
if ("$((Get-FileHash -LiteralPath $Setup).Hash)  WinSteady-Setup-$Architecture.exe" -notin $sums) {throw 'Unexpected setup digest'}
$failures = [Collections.Generic.List[string]]::new()
function Check([bool]$ok, [string]$what) { if ($ok) { "ok   $what" } else { "FAIL $what"; $failures.Add($what) } }
function Install([string]$path) {
    $log=Join-Path $env:RUNNER_TEMP 'winsteady-setup.log'
    $p = Start-Process $path -WindowStyle Hidden -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', (('/LOG="{0}"' -f $log)) -Wait -PassThru
    if ($p.ExitCode -and (Test-Path $log)) {
        Get-Content $log | Select-String 'exception|error|failed|exit code|could not|permission' | Select-Object -Last 12 | ForEach-Object { Write-Host $_.Line }
    }
    return $p.ExitCode
}
$app = Join-Path $env:ProgramFiles 'WinSteady'
$data = Join-Path $env:ProgramData 'WinSteady'
$cli = Join-Path $app 'cli\WinSteady.Cli.exe'
if ((Test-Path $app) -or (Test-Path $data)) {throw 'Expected a clean runner'}

# Each published release the upgrade can start from: version, x64 and ARM64 installer SHA-256.
# The newest one older than the candidate is installed first.
$baselines=@(
    ,@('1.0.0','60FC18E74F71E3E0D26FE56C2649450B8BCCE65A9A9EE48D2F0F42C292F934ED','E8D1E1A7965E58CFE86A7FB3C509A44136A46472F7291A4DE155F4678EA4C6C8')
    ,@('1.0.2','F100F8F8D56C5DB9B4E7446B006276B3A1EEB59715E68E62EBC93108E9A10AC2','96A082CB9C44038AAED6818F1C3F452FE1FFF98FC936528A00DF8C81D9EF3C47')
)
if ($Upgrade) {
    # Do not mistake a same-version reinstall for an upgrade.
    $candidateVersion = [version](Get-Item -LiteralPath $Setup).VersionInfo.FileVersion
    $base = $baselines | Where-Object { [version]"$($_[0]).0" -lt $candidateVersion } | Sort-Object { [version]$_[0] } | Select-Object -Last 1
    if (!$base) { Write-Host 'No earlier release to upgrade from: installing fresh.' }
    else {
        $baseline=$base[0]
        $expected=if($Architecture -eq 'arm64'){$base[2]}else{$base[1]}
        $old = Join-Path $env:RUNNER_TEMP 'previous'
        New-Item -ItemType Directory -Force $old | Out-Null
        $previous=Join-Path $old "WinSteady-Setup-$Architecture.exe"
        Invoke-WebRequest "https://github.com/luizbizzio/winsteady/releases/download/v$baseline/WinSteady-Setup-$Architecture.exe" -OutFile $previous
        if((Get-FileHash $previous).Hash -ne $expected){throw 'Baseline checksum mismatch'}
        if((Install $previous) -ne 0 -or !(Test-Path $cli)){throw 'Baseline installation failed'}
    }
}

$staged=Join-Path (Split-Path $Setup) "win-$Architecture"
$manifest=Join-Path $staged 'manifest.sha256'
$setupCode=Install $Setup
if($setupCode -ne 0){Write-Host "Candidate setup failed with exit $setupCode"}
if ((Get-FileHash (Join-Path $app 'manifest.sha256')).Hash -ne (Get-FileHash $manifest).Hash){throw 'Installed manifest differs from candidate'}
foreach ($line in Get-Content -LiteralPath $manifest) {
    $digest,$relative=$line -split '  ',2
    if((Get-FileHash -LiteralPath (Join-Path $app $relative)).Hash -ne $digest){throw "Installed payload differs at $relative"}
}
if ($setupCode -ne 0) {
    $scheduler=New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $folder=$scheduler.GetFolder('\WinSteady')
    foreach($item in @($folder)+@($folder.GetTasks(1))) {
        Write-Host $item.Name ($item.GetSecurityDescriptor(7) -replace 'S-1-5-21-[0-9-]+','account')
    }
    throw "Candidate setup failed ($setupCode)"
}
$cap=(& $cli --json capabilities | ConvertFrom-Json).Data
if($LASTEXITCODE -or !$cap.Installed -or $cap.Profile -ne 'Release' -or $cap.Architecture -ne $Architecture){throw 'Installed CLI/profile mismatch'}
$preview=(& $cli --json configure TempDays 11 --dry-run | ConvertFrom-Json).Data
Check ($LASTEXITCODE -eq 0 -and $preview.TempDays -eq 11) 'installed CLI dry-run'
foreach ($file in 'app\WinSteady.exe', 'cli\WinSteady.Cli.exe') { Check (Test-Path (Join-Path $app $file)) "$file installed" }
$tasks = @(Get-ScheduledTask -TaskPath '\WinSteady\' -ErrorAction SilentlyContinue).TaskName
foreach ($name in 'Maintenance', 'Apply') {
    $task=Get-ScheduledTask -TaskPath '\WinSteady\' -TaskName $name
    Check ($name -in $tasks -and $task.Principal.UserId -in 'SYSTEM','S-1-5-18','NT AUTHORITY\SYSTEM') "task $name runs as SYSTEM"
    Check (@($task.Actions).Count -eq 1 -and $task.Actions[0].Execute -eq $cli -and $task.Actions[0].Arguments -eq "worker $name") "task $name fixed action"
}
Check (Test-Path (Join-Path $data 'Shared\settings.json')) 'Shared\settings.json published'
# Only administrators change settings: no request file and no delegation policy remain, even after an upgrade.
Check (!(Test-Path (Join-Path $data 'Shared\request.json'))) 'no delegated request file'
Check (!(Test-Path (Join-Path $data 'Machine\access.json'))) 'no delegation policy'
$before = (& $cli configure --json | ConvertFrom-Json).Data
Check ($LASTEXITCODE -eq 0 -and $before.LogDays -gt 0) 'CLI reads the saved settings'
$registered=Get-ScheduledTask -TaskPath '\WinSteady\' -TaskName Maintenance
$trigger=$registered.Triggers[0]
Check ($registered.Triggers.Count -eq 1 -and [Xml.XmlConvert]::ToTimeSpan($trigger.Repetition.Interval) -eq [TimeSpan]::FromHours(2) -and
       [Xml.XmlConvert]::ToTimeSpan($trigger.Repetition.Duration) -eq [TimeSpan]::FromHours(22) -and
    ([datetime]$trigger.StartBoundary).TimeOfDay -eq [timespan]::Parse($before.Maintenance)) 'maintenance trigger matches saved policy'

# A standard account, run through a one-off task so it gets a real logon of its own.
$user = 'wstest'
$random = [Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $bytes = New-Object byte[] 18
    $random.GetBytes($bytes)
    $password = [Convert]::ToBase64String($bytes) + 'a1!'
} finally { $random.Dispose() }
$secure = ConvertTo-SecureString $password -AsPlainText -Force
New-LocalUser $user -Password $secure -PasswordNeverExpires -AccountNeverExpires | Out-Null
# Windows Server only lets administrators run tasks by default, so the account gets the batch logon right.
$sid = (Get-LocalUser $user).SID.Value
$policy = Join-Path $env:RUNNER_TEMP 'rights.inf'
secedit /export /cfg $policy /areas USER_RIGHTS | Out-Null
if ($LASTEXITCODE) {throw 'Cannot export batch logon policy'}
$lines = Get-Content $policy
$lines = if ($lines -match '^SeBatchLogonRight') { $lines -replace '^(SeBatchLogonRight = .*)$', "`$1,*$sid" } else { $lines -replace '^\[Privilege Rights\]$', "[Privilege Rights]`r`nSeBatchLogonRight = *$sid" }
$lines | Set-Content $policy -Encoding Unicode
secedit /configure /db (Join-Path $env:RUNNER_TEMP 'rights.sdb') /cfg $policy /areas USER_RIGHTS | Out-Null
if ($LASTEXITCODE) {throw 'Cannot grant batch logon for test user'}
# Confirm the actual access token of a standard account cannot change settings or start any WinSteady task.
function Test-RestrictedUser {
    # Confirm the target exists from an administrator token before testing visibility.
    $target = Get-ScheduledTask -TaskPath '\WinSteady\' -TaskName Apply -ErrorAction Stop
    if (!$target -or $target.State -eq 'Disabled') { throw 'Apply task missing or disabled' }
    $source = @'
$ErrorActionPreference='Stop'
if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {exit 2}
try {
    [IO.File]::Open((Join-Path $env:ProgramData 'WinSteady\Shared\settings.json'),'Open','Write','None').Dispose()
    exit 3
} catch [UnauthorizedAccessException] {}
try {
    [IO.File]::Open((Join-Path $env:ProgramData 'WinSteady\Machine\settings.json'),'Open','Write','None').Dispose()
    exit 5
} catch [UnauthorizedAccessException] {}
$service = New-Object -ComObject Schedule.Service
$service.Connect()
try {
    $folder=$service.GetFolder('\WinSteady')
    if ($null -eq $folder) {exit 0}
    $task=$folder.GetTask('Apply')
    if ($null -eq $task) {exit 0}
} catch {
    # Scheduler can hide an inaccessible folder or task from the caller.
    $hr=$_.Exception.GetBaseException().HResult
    if ($hr -in -2147024891,-2147024894,-2147024893) {exit 0}
    exit $hr
}
try {
    $null=$task.Run($null)
    exit 4
} catch {
    $hr=$_.Exception.GetBaseException().HResult
    if ($hr -ne -2147024891) {exit $hr}
}
exit 0
'@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($source))
    $name = "WinSteadyRestricted-$([guid]::NewGuid().ToString('N'))"
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -EncodedCommand $encoded"
    Register-ScheduledTask -TaskName $name -Action $action -User $user -Password $password -RunLevel Limited | Out-Null
    try {
        Start-ScheduledTask -TaskName $name
        for($n=0;$n -lt 60;$n++){
            Start-Sleep 1
            $info=Get-ScheduledTaskInfo -TaskName $name
            if($info.LastRunTime -gt (Get-Date).AddMinutes(-2) -and (Get-ScheduledTask -TaskName $name).State -eq 'Ready'){
                Check ($info.LastTaskResult -eq 0) "standard user denied (exit $($info.LastTaskResult))"
                return
            }
        }
        throw 'Timed out testing the standard user'
    } finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
}
Test-RestrictedUser
Remove-LocalUser $user

# Uninstall must remove the tasks and the program, whatever the update left behind.
$uninstaller = Get-ChildItem $app -Filter 'unins*.exe' | Select-Object -First 1
Check ($null -ne $uninstaller) 'uninstaller present'
if ($uninstaller) {
    $p = Start-Process $uninstaller.FullName -WindowStyle Hidden -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    Check ($p.ExitCode -eq 0) 'uninstall exits 0'
    Start-Sleep 3
    Check (@(Get-ScheduledTask -TaskPath '\WinSteady\' -ErrorAction SilentlyContinue).Count -eq 0) 'tasks removed'
    Check (-not (Test-Path (Join-Path $app 'app\WinSteady.exe'))) 'program removed'
    Check (!(Test-Path $cli)) 'CLI removed'
    Check (Test-Path (Join-Path $data 'Machine\settings.json')) 'machine preferences retained'
    Check (!(Test-Path $app)) 'program folder removed'
    Check ((Install $Setup) -eq 0 -and (Test-Path $cli)) 'reinstall after removal'
}

if ($failures.Count) { throw "$($failures.Count) install checks failed: $($failures -join '; ')" }
'All install checks passed.'
