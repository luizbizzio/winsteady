# Compile-only checks of the two build profiles. Debug output is never executed, installed or published.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    function Test-ProfileBuild($Profile,$Symbol,$Reason){
        $options=@('build','src/WinSteady.Cli','-c','Debug','--no-restore',"-p:WinSteadyValidation=$Profile")
        if($Symbol){$options+="-p:DefineConstants=$Symbol"}
        $log=& dotnet.exe @options
        $code=$LASTEXITCODE
        if($Reason){
            if($code -eq 0 -or !($log -match $Reason)){throw "Expected refusal $Reason for $Profile. $log"}
            return
        }
        if($code){throw "Profile build failed for $Profile. $log"}
        $info=Get-Content 'src/WinSteady.Windows/obj/Debug/net10.0-windows10.0.26100.0/WinSteady.Windows.AssemblyInfo.cs' -Raw
        if(!$info.Contains(('AssemblyMetadata("WinSteadyProfile", "{0}")' -f $Profile))){throw "Incorrect metadata for $Profile"}
    }
    Test-ProfileBuild Preview WINSTEADY_VALIDATED_AUTOMATION 'preview cannot'
    Test-ProfileBuild Cleanup '' 'Unknown WinSteady'
    Test-ProfileBuild Release '' ''
    Test-ProfileBuild Preview '' ''
    'Verified the Preview and Release profiles and two rejected builds.'
} finally {Pop-Location}
