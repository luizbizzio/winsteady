<p align="center">
  <img src="docs/images/logo.png" alt="WinSteady" width="96">
</p>

<h1 align="center">WinSteady</h1>

<p align="center">
  Keep Windows healthy, stable and reliable, on its own.
</p>

<p align="center">
  <img src="docs/images/overview.png" alt="WinSteady" width="760">
</p>

Windows already has the tools that keep it healthy: SFC, DISM, CHKDSK, TRIM, Defender and restore points. Almost nobody runs them until something breaks. WinSteady runs them for you on a schedule, repairs what is damaged, and keeps a plain history of what it did.

## Install

```powershell
winget install luizbizzio.WinSteady
```

Or download the installer from the [latest release](https://github.com/luizbizzio/winsteady/releases/latest).

## Features

- **Health check:** drives, Windows files, updates, Defender, recovery and power, with the fix one click away.
- **Daily maintenance:** system file check, component repair, disk scan, TRIM, Defender scans, cleanup and restore points.
- **Out of your way:** waits for mains power on a laptop, skips the hours you block, runs from the tray.
- **History:** every result by day, with a report you can share.
- **For every account:** anyone sees the status, only administrators change settings.
- **103 languages**, light and dark.

<table>
  <tr>
    <td><img src="docs/images/attention.png" alt="Overview"></td>
    <td><img src="docs/images/health.png" alt="Health"></td>
  </tr>
  <tr>
    <td><img src="docs/images/maintenance.png" alt="Maintenance"></td>
    <td><img src="docs/images/history.png" alt="History"></td>
  </tr>
</table>

## Privacy

No service, driver, account or telemetry. WinSteady only contacts GitHub to check for updates. It repairs Windows, but it does not replace a backup or an antivirus.

## License

[Apache-2.0](LICENSE) © Luiz Bizzio. Bundled .NET and Inno Setup keep their own licenses.

Windows 11 x64; Windows 10 and ARM64 are untested. [Docs](docs) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)
