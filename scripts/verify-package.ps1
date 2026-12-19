[CmdletBinding()]
param([ValidateSet("x64","arm64")][string]$Architecture='x64')
$ErrorActionPreference='Stop'
$root=Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$dir=Join-Path $root "win-$Architecture"
if ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Linked distribution root'}
$tree=@{}
foreach($item in Get-ChildItem -LiteralPath $dir -Recurse -Force) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "Linked payload $($item.Name)"}
    if (!$item.PSIsContainer) {
        $relative=$item.FullName.Substring($dir.Length+1)
        if ($tree.ContainsKey($relative)) {throw "Duplicate payload $relative"}
        $tree[$relative]=$item.FullName
    }
}
if(Test-Path -LiteralPath (Join-Path $dir 'validation.json')){throw 'Validation payload in preview directory'}
$expected=if($Architecture -eq 'arm64'){0xaa64}else{0x8664}
foreach($entry in 'app/WinSteady.exe','cli/WinSteady.Cli.exe','cli/coreclr.dll','app/coreclr.dll'){
    $stream=[IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $dir $entry)))
    try{
        $stream.BaseStream.Position=60
        $stream.BaseStream.Position=$stream.ReadUInt32()
        if($stream.ReadUInt32() -ne 17744 -or $stream.ReadUInt16() -ne $expected){throw "Wrong PE type for $entry"}
    }finally{$stream.Dispose()}
}
foreach($filename in 'app/WinSteady.runtimeconfig.json','cli/WinSteady.Cli.runtimeconfig.json'){
    $config=Get-Content (Join-Path $dir $filename) -Raw | ConvertFrom-Json
    if(!$config.runtimeOptions.includedFrameworks){throw 'Runtime not included'}
}
$verified=@{}
foreach($line in Get-Content (Join-Path $root 'SHA256SUMS.txt')){
    if($line -notmatch '^([A-Fa-f0-9]{64})  (WinSteady-[a-zA-Z0-9.-]+)$'){throw 'Invalid checksum entry'}
    if((Get-FileHash (Join-Path $root $Matches[2])).Hash -ne $Matches[1]){throw 'Artifact mismatch'}
    if($verified.ContainsKey($Matches[2])){throw 'Duplicate artifact'}
    $verified[$Matches[2]]=$true
}
foreach($item in Get-ChildItem -LiteralPath $root -File -Filter 'WinSteady-*'){
    if(!$verified.ContainsKey($item.Name)){throw "Missing checksum for $($item.Name)"}
}
if(!$verified.ContainsKey("WinSteady-Portable-$Architecture.zip") -or !$verified.ContainsKey("WinSteady-Setup-$Architecture.exe")){throw 'Missing distribution files'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead((Join-Path $root "WinSteady-Portable-$Architecture.zip"))
try{
    $sha=[Security.Cryptography.SHA256]::Create()
    $names=@{}
    foreach($item in $archive.Entries){
        if($item.FullName -match '(^/|\\|:|(^|/)\.\.?(/|$)|(^|/)validation\.json$)' -or $names.ContainsKey($item.FullName)){throw 'Invalid ZIP path'}
        $names[$item.FullName]=$true
    }
    $manifest=$archive.GetEntry('manifest.sha256').Open()
    try{
        $digest=[BitConverter]::ToString($sha.ComputeHash($manifest)).Replace('-','')
        if($digest -ne (Get-FileHash (Join-Path $dir 'manifest.sha256')).Hash){throw 'ZIP manifest mismatch'}
    }finally{$manifest.Dispose()}
    $count=0
    foreach($line in Get-Content (Join-Path $dir 'manifest.sha256')){
        if($line -notmatch '^[a-f0-9]{64}  .+$'){throw 'Invalid manifest line'}
        $hash,$name=$line -split '  ',2
        if(!$tree.ContainsKey($name) -or $name -ieq 'manifest.sha256'){throw "Missing or duplicate staged file $name"}
        if((Get-FileHash -LiteralPath $tree[$name]).Hash -ne $hash){throw "Staged file hash mismatch $name"}
        $tree.Remove($name)
        $file=$archive.GetEntry($name.Replace('\','/'))
        if(!$names.ContainsKey($name.Replace('\','/'))){throw 'Duplicate or missing manifest entry'}
        $names.Remove($name.Replace('\','/'))
        if(!$file -or $name -match 'xunit|testhost|\.pfx$|\.key$|\.evtx$|\.jsonl$'){throw "Unexpected content $name"}
        $handle=$file.Open()
        try{
            $actual=[BitConverter]::ToString($sha.ComputeHash($handle)).Replace('-','')
            if($hash -ne $actual){throw "File hash mismatch $name"}
        }finally{$handle.Dispose()}
        $count++
    }
    if($count+1 -ne $archive.Entries.Count -or !$names.ContainsKey('manifest.sha256')){throw 'Unlisted content in ZIP'}
    if($tree.Count -ne 1 -or !$tree.ContainsKey('manifest.sha256')){throw 'Unlisted content in staged payload'}
    "PASS $Architecture PE headers, bundled runtimes, artifact checksums and $count staged and ZIP file hashes"
}finally{$archive.Dispose()}
