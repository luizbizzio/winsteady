# Translating WinSteady

One file per language, named with the Windows language tag: `pt-BR.json`, `es-ES.json`, `de-DE.json`. A file named with the language alone (`pt.json`) is used for every region that has no file of its own.

1. Copy `en-US.json` to `<tag>.json`.
2. Translate only the **values** (the text on the right). Never change the keys on the left: they are how WinSteady finds the text.
3. Leave a value empty, or delete its line, to keep the English text. A missing text is always shown in English.
4. Keep punctuation, `·` and `{0}` style places as they are.

`en-US.json` is made by `scripts/extract-strings.ps1`; run it again after the program's texts change (`-Check` only tells you whether it is out of date).

`format.txt` lists the texts that are built with numbers, dates or names in them. They cannot be translated until each one is rewritten as `Loc.T("... {0} ...", value)` in the code, so they are not in `en-US.json` yet.

Every language in `Languages.cs` has a file, except English variants, which use `en-US.json`. A text that a file lacks, or leaves empty, shows in English, so a missing translation never breaks the app. Product and technical names (WinSteady, Microsoft Defender, BitLocker, Intel PMC and similar) stay in English on purpose.

When texts change, run `scripts/extract-strings.ps1`, then remove keys that `en-US.json` no longer has from every language file and translate the new ones. `scripts/test-localization.ps1 -ListMissing` lists what each language still lacks and fails on a mismatched `{0}` place.

Texts saved in the history by an earlier run stay in the language they were written in.
