# Contributing

Thanks for helping. Bug reports, translations and fixes are all welcome.

## Reporting a problem

[Open an issue](https://github.com/luizbizzio/winsteady/issues/new) with the WinSteady version, your Windows version and what happened. **About → System info → Copy** puts both versions on the clipboard. A report from **History → Export** helps; it is redacted, but read it before attaching.

For a security problem, follow the [security policy](SECURITY.md) instead.

## Changing the code

1. Fork the repository and make a branch.
2. Build and test with the pinned .NET 10 SDK on Windows:

   ```powershell
   dotnet restore WinSteady.slnx --locked-mode
   dotnet build WinSteady.slnx --no-restore -c Release
   dotnet test tests/WinSteady.Tests --no-build -c Release
   ```

3. Check interface changes in the [Design Preview](docs/Design-Preview.md), which shows the window with simulated data and changes nothing on the PC.
4. Open a pull request that says what changed and why. Every pull request runs clean installs and upgrades on disposable GitHub machines.

The installation and maintenance test scripts remove installations, change Windows settings and run real repairs. Run them only on a disposable machine, never on your own PC.

## Guidelines

- Use what Windows already has. WinSteady adds no service, driver, account or telemetry.
- Keep text short and plain, so it reads well in every language.
- Add a test for a fix or a new rule.
- New interface text goes through `scripts/extract-strings.ps1`, which updates `en-US.json`.

## Translations

The app speaks 103 languages. To fix a translation, edit `src/WinSteady.App/Languages/<language>.json` and open a pull request. Keep `{0}`-style placeholders as they are.

## Code of conduct

This project follows the [Code of Conduct](CODE_OF_CONDUCT.md).

By contributing, you agree that your work is licensed under [Apache-2.0](LICENSE).
