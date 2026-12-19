#requires -Version 7.3
[CmdletBinding()]
param([string]$Language, [switch]$ListMissing)
$ErrorActionPreference='Stop'
$folder=Join-Path $PSScriptRoot '../src/WinSteady.App/Languages'
$reference=Get-Content -LiteralPath (Join-Path $folder 'en-US.json') -Raw | ConvertFrom-Json -AsHashtable
function Get-FormatSlots([string]$text) {
    ([regex]::Matches($text,'\{\d+[^}]*\}').Value | Sort-Object) -join '|'
}
$matched=0
foreach($file in Get-ChildItem -LiteralPath $folder -Filter '*.json') {
    if($Language -and $file.BaseName -ne $Language){continue}
    $matched++
    $raw=Get-Content -LiteralPath $file.FullName -Raw
    $doc=[Text.Json.JsonDocument]::Parse([string]$raw)
    try {
        $dict=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach($pair in $doc.RootElement.EnumerateObject()) {
            $dict.Add($pair.Name,$pair.Value.GetString())
        }
    } finally { $doc.Dispose() }
    $missing=0
    $empty=0
    foreach($key in $reference.Keys) {
        if(!$dict.ContainsKey($key)) {
            $missing++
            if($ListMissing){"$($file.BaseName) missing $key"}
        } elseif([string]::IsNullOrWhiteSpace($dict[$key])) {
            $empty++
            if($ListMissing){"$($file.BaseName) fallback $key"}
        } elseif(($key.Contains('{') -or $dict[$key].Contains('{')) -and (Get-FormatSlots $key) -cne (Get-FormatSlots $dict[$key])) {
            throw "Placeholder mismatch in $($file.BaseName) for $key"
        }
    }
    [pscustomobject]@{Language=$file.BaseName; Missing=$missing; Empty=$empty; Keys=$reference.Count}
}
if(!$matched){throw 'No matching language catalog'}
