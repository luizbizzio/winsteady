[CmdletBinding()]
param([switch]$BuildOnly)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
$root=Split-Path $PSScriptRoot -Parent
$artifacts=Join-Path $root '.build/design-preview'
$sdk=Join-Path $root '.build/sdk/dotnet.exe'
if(!(Test-Path -LiteralPath $sdk)){
    $dotnet=Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if(!$dotnet){throw 'The SDK pinned in global.json is required.'}
    $sdk=$dotnet.Source
}
if(!$BuildOnly){
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if(([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
            throw 'Launch Design Preview from an ordinary PowerShell window.'
        }
    } finally {$identity.Dispose()}
}
Push-Location $root
try {
    & $sdk build src/WinSteady.App -c Debug --artifacts-path $artifacts -p:WinSteadyDesignPreview=true
    if($LASTEXITCODE){throw 'Design Preview build failed.'}
    $application=Join-Path $artifacts 'bin/WinSteady.App/debug/WinSteady.DesignPreview.exe'
    if(!(Test-Path -LiteralPath $application)){throw 'Missing Design Preview executable.'}
    if(!$BuildOnly){Start-Process -FilePath $application -WorkingDirectory (Split-Path $application -Parent) -WindowStyle Normal}
    $application
} finally {Pop-Location}
