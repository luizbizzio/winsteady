[CmdletBinding()]
param([string]$Cli, [ValidateSet('Preview','Release')][string]$Validation = 'Preview')
if(!$Cli){$Cli=Join-Path $PSScriptRoot '../artifacts/win-x64/cli/WinSteady.Cli.exe'}
$ErrorActionPreference='Stop'
function Test-WinSteadyCall([int]$Expected,[string[]]$Arguments){
    $text=& $Cli --json @Arguments
    $code=$LASTEXITCODE
    if($code -ne $Expected){throw "Unexpected exit $code for $Arguments"}
    $result=($text -join [Environment]::NewLine)|ConvertFrom-Json
    if($result.Code -ne $Expected -or $result.Version -ne 1){throw 'Unknown JSON contract'}
    return $result.Data
}
$cap=Test-WinSteadyCall 0 @('capabilities')
if($cap.Product -ne 'WinSteady' -or $cap.Installed -or $cap.Profile -cne $Validation){throw 'Unexpected package'}
foreach($gate in 'AutomaticRepairs','Restart','Deletion','BootCheck','MachineSettings'){
    if($cap.$gate -isnot [bool] -or $cap.$gate -ne ($Validation -eq 'Release')){throw "Unexpected release capability $gate"}
}
$cfg=Test-WinSteadyCall 0 @('configure','TempDays','10','--dry-run')
if($cfg.TempDays -ne 10){throw 'Dry run lost configuration'}
$null=Test-WinSteadyCall 2 @('configure','value with spaces','10','--dry-run')
$null=Test-WinSteadyCall 2 @('unknown path with spaces',([char]0x00e3).ToString())
# Legacy native argument passing can absorb a trailing flag into an unmatched quote.
$invalidJob=if($PSVersionTable.PSVersion -lt [version]'7.3' -or $PSNativeCommandArgumentPassing -eq 'Legacy'){'unexpected\"argument'}else{'unexpected"argument'}
$null=Test-WinSteadyCall 2 @('--dry-run','repair',$invalidJob)
$null=Test-WinSteadyCall 5 @('report','never written.html','--dry-run')
$null=Test-WinSteadyCall 4 @('repair','SpotFix','--dry-run')
$null=Test-WinSteadyCall 2 @('--force')
$null=Test-WinSteadyCall 3 @('reconcile','--dry-run')
$null=Test-WinSteadyCall 0 @('schedule','enable','--dry-run')
$null=Test-WinSteadyCall 0 @('configure','WindowStart','22:45','--dry-run')
$null=Test-WinSteadyCall 2 @('configure','TempDays','1; unexpected','--dry-run')
foreach($file in Get-ChildItem $PSScriptRoot -Filter *.ps1){
    $errors=$null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$null,[ref]$errors)
    if($errors.Count){throw "Invalid shell syntax in $file"}
}
"PASS WinSteady CLI / 12 safe invocations / PowerShell $($PSVersionTable.PSVersion) / .NET $($cap.Runtime) / $($cap.Architecture)"
# The calls above fail on purpose; do not let their exit code become the result of this script.
exit 0
