# Runs every part of test-local.ps1 in order, elevating the parts that need it (one UAC prompt each).
# Start it from a normal, non-administrator PowerShell window. Leaves WinSteady installed at the end.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'test-local.ps1'
$Setup = (Resolve-Path $Setup).Path
$out = Join-Path (Split-Path $PSScriptRoot -Parent) '.build\local-test'
# Windows PowerShell has UI Automation built in and is on every PC.
$shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
New-Item -ItemType Directory -Force $out | Out-Null
Remove-Item (Join-Path $out 'results.txt') -ErrorAction SilentlyContinue
$failed = @()
function Step([string]$part, [bool]$elevated) {
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script, '-Part', $part, '-Setup', $Setup, '-Out', $out)
    if ($elevated) {
        $p = Start-Process $shell -ArgumentList ($arguments | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -Verb RunAs -Wait -PassThru -WindowStyle Hidden
        $code = $p.ExitCode
    }
    else { & $shell @arguments | Out-Null; $code = $LASTEXITCODE }
    if ($code) { $script:failed += $part }
}
Step 'Install' $true
Step 'Window' $false
Step 'Window' $true
Step 'Restricted' $false
Step 'Uninstall' $true
Step 'Install' $true
Get-Content (Join-Path $out 'results.txt')
"Screenshots: $out"
if ($failed) { throw "Failed parts: $($failed -join ', ')" }
'All local checks passed.'
