using System.Text.Json;
using WinSteady.App;

namespace WinSteady.Tests;

public class LocalizationTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("ws-lang").FullName;
    public void Dispose() { Loc.Use("en-US"); Directory.Delete(folder, true); }

    [Fact]
    public void ATranslatedTextIsUsedAndAMissingOneStaysEnglish()
    {
        File.WriteAllText(Path.Combine(folder, "pt-BR.json"), """{"Clear history":"Apagar histórico","Run":""}""");
        Loc.Use("pt-BR", folder);
        Assert.Equal("Apagar histórico", Loc.T("Clear history"));
        Assert.Equal("Run", Loc.T("Run"));
        Assert.Equal("Never translated", Loc.T("Never translated"));
    }

    [Fact]
    public void TheLanguageAloneIsUsedWhenTheRegionHasNoFile()
    {
        File.WriteAllText(Path.Combine(folder, "es.json"), """{"Settings":"Ajustes"}""");
        Loc.Use("es-MX", folder);
        Assert.Equal("Ajustes", Loc.T("Settings"));
    }

    [Fact]
    public void ABrokenFileFallsBackToEnglish()
    {
        File.WriteAllText(Path.Combine(folder, "de-DE.json"), "{ not json");
        Loc.Use("de-DE", folder);
        Assert.Equal("Settings", Loc.T("Settings"));
    }

    [Fact]
    public void DynamicResultsPreserveCountsAndPartialFailures()
    {
        File.WriteAllText(Path.Combine(folder, "pt.json"), """{"System files repaired: {0}. The next automatic check confirms they stay clean.":"Reparados {0}.","Removed {0} old files.":"Removidos {0}.","Some eligible files could not be removed.":"Falha parcial."}""");
        Loc.Use("pt", folder);
        Assert.Equal("Reparados 3.", Readable.Detail("Corrupt system files were found and 3 were repaired. The next automatic check confirms they stay clean."));
        Assert.Equal("Removidos 2. (4 MB) Falha parcial.", Readable.Detail("Removed 2 old files (4 MB). Some eligible files could not be removed."));
    }

    [Fact]
    public void NullAndBlankValuesKeepTheEnglishText()
    {
        File.WriteAllText(Path.Combine(folder, "es.json"), """{"Run":null,"Open":"   ","Close":"Cerrar"}""");
        Loc.Use("es", folder);
        Assert.Equal("Run", Loc.T("Run"));
        Assert.Equal("Open", Loc.T("Open"));
        Assert.Equal("Cerrar", Loc.T("Close"));
    }

    [Fact]
    public void ValuesFillTheirPlaces()
    {
        File.WriteAllText(Path.Combine(folder, "fr-FR.json"), """{"Removed {0} files":"{0} fichiers supprimés"}""");
        Loc.Use("fr-FR", folder);
        Assert.Equal("3 fichiers supprimés", Loc.T("Removed {0} files", 3));
        Loc.Use("en-US", folder);
        Assert.Equal("Removed 3 files", Loc.T("Removed {0} files", 3));
    }

    [Fact]
    public void TheEnglishCatalogListsEveryTextAsItself()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Languages", "en-US.json");
        if (!File.Exists(path)) path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/WinSteady.App/Languages/en-US.json"));
        var table = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
        Assert.True(table.Count > 100);
        Assert.All(table, pair => Assert.Equal(pair.Key, pair.Value));
        Assert.Contains("Clear history", table.Keys);
    }
}
