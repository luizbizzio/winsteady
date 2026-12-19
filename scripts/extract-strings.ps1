<#
Collects the English texts WinSteady can show, so they can be translated.
  Languages/en-US.json      every text found: {"English": "English"}. Copy it to <tag>.json (pt-BR.json) and translate the values.
  Languages/format.txt      texts built with $"..." and {values}. Those inside the app are already Loc.T("... {0} ...", value) and are in en-US.json; this list is what is left (texts made by the Windows layer, stored as results).
Run it again after changing texts. Tests fail when en-US.json is out of date: ./scripts/extract-strings.ps1 -Check
#>
[CmdletBinding()]param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'src/WinSteady.App/Languages'
$sources = @(Get-ChildItem (Join-Path $root 'src/WinSteady.App') -Filter *.cs -File | Where-Object { $_.Name -notin 'Localization.cs','Languages.cs' }) +
    @(Get-ChildItem (Join-Path $root 'src/WinSteady.Windows'),(Join-Path $root 'src/WinSteady.Core'),(Join-Path $root 'src/WinSteady.Notifications') -Filter *.cs -File)
$literal = [regex]'(?<![\$@\w])"((?:[^"\\\r\n]|\\.)*)"'
$formatted = [regex]'\$"((?:[^"\\\r\n]|\\.)*)"'
$helper = [regex]'\b(?:Text|Button|Help|Empty|Announce|Notice|Disclosure|SectionHeading|Category|StatusTitle)\(\s*(?:\w+\s*,\s*)?"((?:[^"\\\r\n]|\\.)*)"'
$withValues = [regex]'\b(?:Loc\.T|Prompt|Confirm)\(\s*"((?:[^"\\\r\n]|\\.)*)"'
$skipLine = [regex]'SetAutomationId|FindResource|SetResourceReference|Resources\[|Regex|\bcase\b|\bis \[|==|!=|nameof|DllImport|Environment\.|Registry|\.Equals\(|StartsWith|EndsWith|Contains\(|Path\.|File\.|Directory\.|Process|schtasks|powershell|\.exe|http'
# In the app every label goes through Loc.T where it is shown, so any word or sentence there can be a text on screen,
# even inside a comparison or a switch. Lines that only handle files, processes or patterns are left out.
$appSkip = [regex]'SetAutomationId|AutomationId|FindResource|SetResourceReference|Resources\[|Regex|DllImport|Registry|Path\.|File\.|Directory\.|Process\.|schtasks|powershell|\.exe|http|TryParseExact|Uri\('
$appWords = [regex]'^(?:[A-Z][a-z]+(?:[.…])?|\.?[A-Z][A-Za-z]*[a-z][A-Za-z]* ?[^\r\n]*|[a-z]+(?: [a-z]+)+|\.NET [^\r\n]*|1 [a-z][^\r\n]*|to|days|min|times|problem|problems)$'
# Words in the app that name things in code, never shown: theme brushes, modules, arguments.
$notText = [System.Collections.Generic.HashSet[string]]::new([string[]]@(Get-Content (Join-Path $root 'src/WinSteady.App/Languages/not-text.txt') -Encoding UTF8 | Where-Object { $_ -and -not $_.StartsWith('#') }), [StringComparer]::Ordinal)
function Plain([string]$s) { [regex]::Unescape($s) }
$found = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
$dynamic = [System.Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
foreach ($file in $sources) {
    $inApp = $file.DirectoryName -like '*WinSteady.App'
    $verificationScript = $false
    foreach ($line in [IO.File]::ReadLines($file.FullName)) {
        # The updater embeds raw PowerShell. Its backslashes are not C# escapes.
        if ($file.Name -eq 'Updater.cs' -and $line.Contains('"""')) {
            $verificationScript = !$verificationScript
            continue
        }
        if ($verificationScript) { continue }
        if ($line.TrimStart().StartsWith('//')) { continue }
        if ($inApp -and -not $appSkip.IsMatch($line)) {
            foreach ($m in $literal.Matches($line)) {
                $t = Plain $m.Groups[1].Value
                if ($t -match '\p{L}' -and $appWords.IsMatch($t) -and $t -notmatch '[\\<>=_#]|//|^[\w.-]+/|\{|^\p{IsPrivateUseArea}' -and -not $notText.Contains($t) -and $t -ne "WinSteady`n") { [void]$found.Add($t) }
            }
        }
        foreach ($m in $withValues.Matches($line)) { $t = Plain $m.Groups[1].Value; if ($t -match '\p{L}') { [void]$found.Add($t) } }
        foreach ($m in $helper.Matches($line)) { $t = Plain $m.Groups[1].Value; if ($t -match '\p{L}' -and $t -notmatch '^\p{IsPrivateUseArea}+$' -and $t -notmatch '\{') { [void]$found.Add($t) } }
        if ($skipLine.IsMatch($line)) { continue }
        foreach ($m in $formatted.Matches($line)) { $t = $m.Groups[1].Value; if ($t -match '[A-Za-z]{3,} [A-Za-z]{2,}') { [void]$dynamic.Add("$($file.Name): $t") } }
        foreach ($m in $literal.Matches($line)) {
            $t = Plain $m.Groups[1].Value
            # A sentence or a label with a space; single identifiers and paths are not texts.
            if ($t.Length -ge 6 -and $t -match '^[A-Z\d][^\r\n]*\s[^\r\n]*[a-z]' -and $t -notmatch '[\\/{}<>=_]' -and $t -notmatch '^\p{IsPrivateUseArea}') { [void]$found.Add($t) }
        }
    }
}
$options = [System.Text.Json.JsonSerializerOptions]::new()
$options.WriteIndented = $true
$options.Encoder = [System.Text.Encodings.Web.JavaScriptEncoder]::UnsafeRelaxedJsonEscaping
$table = [System.Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($t in $found) { $table[$t] = $t }
$json = ([System.Text.Json.JsonSerializer]::Serialize($table, $options) -replace "`r`n", "`n") + "`n"
$formatText = ($dynamic -join "`n") + "`n"
$jsonPath = Join-Path $target 'en-US.json'
$formatPath = Join-Path $target 'format.txt'
if ($Check) {
    $same = (Test-Path $jsonPath) -and ([IO.File]::ReadAllText($jsonPath) -replace "`r`n", "`n") -ceq $json
    if (-not $same) { throw 'Languages/en-US.json is out of date. Run ./scripts/extract-strings.ps1' }
    "en-US.json is up to date ($($found.Count) texts)."
    return
}
New-Item -ItemType Directory -Force $target | Out-Null
[IO.File]::WriteAllText($jsonPath, $json, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText($formatPath, $formatText, [Text.UTF8Encoding]::new($false))
"$($found.Count) texts in en-US.json, $($dynamic.Count) built with values in format.txt."
