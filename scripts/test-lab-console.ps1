#requires -Version 5.1
# Only inert child processes. No installation, Hyper-V session or WinSteady execution.
$ErrorActionPreference='Stop'
Add-Type -Path "$PSScriptRoot\LabConsole.cs"
$powershell="$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
function Invoke-ConsoleFixture([string]$Source){
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Source))
    [LabConsole]::Run($powershell,"-NoLogo -NoProfile -EncodedCommand $encoded",'Fixture ready. Type APPROVE to proceed.')
}
$accepted=Invoke-ConsoleFixture '
    if([Console]::IsInputRedirected -or [Console]::IsOutputRedirected){exit 7}
    [Console]::WriteLine("Fixture ready. Type APPROVE to proceed.")
    if([Console]::ReadLine() -cne "APPROVE"){exit 6}
    exit 0
'
if(!$accepted.Approved -or $accepted.ExitCode -ne 0){throw 'Expected prompt did not receive consent through the console.'}
$different=Invoke-ConsoleFixture '[Console]::WriteLine("Different operation. Type APPROVE to proceed."); exit 6'
if($different.Approved -or $different.ExitCode -ne 6){throw 'Unexpected prompt was approved.'}
'Passed expected-prompt and unrelated-prompt console checks.'
