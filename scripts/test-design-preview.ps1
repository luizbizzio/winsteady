$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
$root=Split-Path $PSScriptRoot -Parent
$null=& "$PSScriptRoot\design-preview.ps1" -BuildOnly
$sdk=Join-Path $root '.build/sdk/dotnet.exe'
if(!(Test-Path -LiteralPath $sdk)){$sdk=(Get-Command dotnet.exe).Source}
$previousAssembly=$env:WINSTEADY_TEST_DESIGN_ASSEMBLY
Push-Location $root
try {
    $env:WINSTEADY_TEST_DESIGN_ASSEMBLY=Join-Path $root '.build/design-preview/bin/WinSteady.App/debug/WinSteady.DesignPreview.dll'
    & $sdk test "$root/tests/WinSteady.Tests" -c Release --filter FullyQualifiedName~GuiHosting
    if($LASTEXITCODE){throw 'GUI hosting regression tests failed.'}
} finally {
    $env:WINSTEADY_TEST_DESIGN_ASSEMBLY=$previousAssembly
    Pop-Location
}
