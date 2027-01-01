# Writes the winget manifests for a release from the installers in artifacts/.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version,[string]$Repository='luizbizzio/winsteady')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$id='luizbizzio.WinSteady'
$schema='1.28.0'
$out=Join-Path $root 'artifacts/winget'
New-Item -ItemType Directory -Force $out | Out-Null
$installers=foreach($arch in 'x64','arm64'){
    $file=Join-Path $root "artifacts/WinSteady-Setup-$arch.exe"
    if(!(Test-Path $file)){throw "Missing $file"}
    @"
- Architecture: $arch
  InstallerUrl: https://github.com/$Repository/releases/download/v$Version/WinSteady-Setup-$arch.exe
  InstallerSha256: $((Get-FileHash $file).Hash)
"@
}
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $schema
"@ | Set-Content "$out/$id.yaml" -Encoding utf8
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
InstallerType: inno
Scope: machine
ElevationRequirement: elevationRequired
UpgradeBehavior: install
MinimumOSVersion: 10.0.19041.0
ProductCode: '{BB6FB310-F5DE-458C-A395-4EA003BBF348}_is1'
Installers:
$($installers -join "`n")
ManifestType: installer
ManifestVersion: $schema
"@ | Set-Content "$out/$id.installer.yaml" -Encoding utf8
@"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$schema.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: Luiz Bizzio
PublisherUrl: https://github.com/luizbizzio
PublisherSupportUrl: https://github.com/$Repository/issues
Author: Luiz Bizzio
PackageName: WinSteady
PackageUrl: https://github.com/$Repository
License: Apache-2.0
LicenseUrl: https://github.com/$Repository/blob/main/LICENSE
Copyright: Copyright (c) 2026 Luiz Bizzio
ShortDescription: Keeps Windows healthy, stable and reliable on its own.
Description: |-
  WinSteady checks your PC and runs the repair tools Windows already has on a schedule: system file check (SFC), component scan and repair (DISM), disk scan (CHKDSK), SSD TRIM, Defender scans, temporary file cleanup and restore points.
  It waits for mains power on a laptop, skips the hours you block, keeps a plain history of every result, and adds no service, driver, account or telemetry.
Moniker: winsteady
Tags:
- windows
- maintenance
- health
- repair
- sfc
- dism
- chkdsk
- trim
- defender
ReleaseNotesUrl: https://github.com/$Repository/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: $schema
"@ | Set-Content "$out/$id.locale.en-US.yaml" -Encoding utf8
