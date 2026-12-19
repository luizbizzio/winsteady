[CmdletBinding()]
param([ValidateSet('x64','arm64')][string]$Architecture='x64',[switch]$Installer,
    [ValidateSet('Preview','Release')][string]$Validation='Preview')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $rid="win-$Architecture"
    $outputRoot=Join-Path $root 'artifacts'
    $out=Join-Path $outputRoot $rid
    if(Test-Path $out){throw 'Use a fresh artifacts directory to avoid packaging stale files.'}
    foreach($name in 'Cli','App'){
        dotnet publish "src/WinSteady.$name" -c Release -r $rid --self-contained true --no-restore -p:DebugType=None "-p:WinSteadyValidation=$Validation" -o "$out/$($name.ToLowerInvariant())"
        if($LASTEXITCODE){throw 'Publish failed'}
    }
    Copy-Item LICENSE,installer/preview.txt -Destination $out
    if($Validation -eq 'Release'){
        "WinSteady $(([xml](Get-Content "$root/Directory.Build.props" -Raw)).SelectSingleNode('//Version').InnerText)`r`n`r`nWinSteady checks your PC and keeps Windows healthy on a schedule: it repairs system files, cleans temporary files, trims SSDs, runs Defender scans and makes restore points. Power and restart settings change only when you turn them on.`r`n`r`nIt is installed for every account on this PC. Only administrators change its settings.`r`nUninstalling keeps your history.`r`n`r`nThe installer is not code signed. Its SHA-256 is published with each release on GitHub." | Set-Content "$out/preview.txt" -Encoding UTF8
        if($Architecture -eq 'arm64'){'Experimental ARM64 build.' | Add-Content "$out/preview.txt" -Encoding UTF8}
    }elseif($Architecture -eq 'arm64'){
        'Experimental ARM64 build. Native hardware validation is pending.' | Add-Content "$out/preview.txt" -Encoding ASCII
    }
    $libraries=@{}
    foreach($lock in Get-ChildItem src -Recurse -Filter packages.lock.json){
        $groups=(Get-Content $lock.FullName -Raw | ConvertFrom-Json).dependencies
        foreach($group in $groups.PSObject.Properties){
            foreach($lib in $group.Value.PSObject.Properties){
                if($lib.Value.resolved){$libraries[$lib.Name]=$lib.Value.resolved}
            }
        }
    }
    $runtime=(Get-Content "$out/app/WinSteady.runtimeconfig.json" -Raw|ConvertFrom-Json).runtimeOptions.includedFrameworks
    foreach($entry in $runtime){$libraries[$entry.name]=$entry.version}
    $cache=$env:NUGET_PACKAGES
    if(!$cache){$cache=Join-Path $HOME '.nuget/packages'}
    foreach($name in $libraries.Keys){
        $id=$name.ToLowerInvariant()
        if($id -in 'microsoft.netcore.app','microsoft.windowsdesktop.app'){$id+=".runtime.$rid"}
        $folder=Join-Path $cache "$id/$($libraries[$name])"
        $dest="$out/licenses/$name"
        New-Item -ItemType Directory -Force $dest | Out-Null
        foreach($item in Get-ChildItem $folder -File | Where-Object {$_.Name -match '^(LICENSE|THIRD-PARTY-NOTICES|.*\.nuspec$)'}){
            Copy-Item $item.FullName $dest
        }
    }
    $components=foreach($name in $libraries.Keys){
        [ordered]@{type='library';name=$name;version=$libraries[$name];licenses=@(@{license=@{id='MIT'}})}
    }
    [ordered]@{bomFormat='CycloneDX';specVersion='1.5';version=1;components=@($components)}|ConvertTo-Json -Depth 10|Set-Content "$out/WinSteady.sbom.json" -Encoding UTF8
    $libraries|ConvertTo-Json|Set-Content "$out/dependencies.json" -Encoding UTF8
    $notice="WinSteady (Apache-2.0). Built using .NET (MIT) and Microsoft Windows APIs. See bundled runtime notices. Installer created using Inno Setup (jrsoftware.org)."
    $notice|Set-Content "$out/THIRD-PARTY-NOTICES.txt" -Encoding UTF8
    $files=Get-ChildItem $out -Recurse -File
    $files|ForEach-Object {"$((Get-FileHash $_.FullName).Hash)  $($_.FullName.Substring($out.Length+1))"}|Set-Content "$out/manifest.sha256" -Encoding ASCII
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($out,"$outputRoot/WinSteady-Portable-$Architecture.zip")
    if($Installer){
        $pkg="$root/.build/inno.nupkg"
        if(!(Test-Path $pkg)){
            New-Item -ItemType Directory -Force "$root/.build" | Out-Null
            Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg' -OutFile $pkg -UseBasicParsing
        }
        if((Get-FileHash $pkg).Hash -ne 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'){throw 'Compiler archive hash mismatch'}
        $tools="$root/.build/iscc-$([Guid]::NewGuid())"
        [IO.Compression.ZipFile]::ExtractToDirectory($pkg,$tools)
        $compiler="$tools/tools/ISCC.exe"
        if((Get-AuthenticodeSignature $compiler).Status -ne 'Valid'){throw 'Compiler signature invalid'}
        $manifestHash=(Get-FileHash "$out/manifest.sha256").Hash
        $version=([xml](Get-Content "$root/Directory.Build.props" -Raw)).SelectSingleNode('//Version').InnerText
        # Windows file versions are numbers only: 0.1.0-preview.1 becomes 0.1.0.1.
        $numbers=[regex]::Match($version,'^(\d+\.\d+\.\d+)(?:-\D*(\d+))?')
        $fileVersion="$($numbers.Groups[1].Value).$(if($numbers.Groups[2].Success){$numbers.Groups[2].Value}else{0})"
        & $compiler /Qp "/DArch=$Architecture" "/DManifestHash=$manifestHash" "/DProfile=$Validation" "/DPayload=$out" "/DAppVersion=$version" "/DFileVersion=$fileVersion" "/O$outputRoot" "/FWinSteady-Setup-$Architecture" installer/WinSteady.iss
        if($LASTEXITCODE){throw 'Installer creation failed'}
    }
    Get-ChildItem artifacts -File -Filter 'WinSteady-*' | ForEach-Object {"$((Get-FileHash $_.FullName).Hash)  $($_.Name)"} | Set-Content artifacts/SHA256SUMS.txt -Encoding ASCII
} finally {Pop-Location}
