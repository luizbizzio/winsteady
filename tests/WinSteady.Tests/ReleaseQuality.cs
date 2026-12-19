using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using WinSteady.App;
using WinSteady.Core;

namespace WinSteady.Tests;

public class ReleaseQuality
{
    [Fact]
    public void ConfigurationExampleMatchesEverySerializedDefault()
    {
        using var example = typeof(ReleaseQuality).Assembly.GetManifestResourceStream("defaults.json")!;
        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(new Settings()), JsonNode.Parse(example)));
    }

    [Fact]
    public void NumericShortcutsOnlySelectAvailablePages()
    {
        Assert.Null(Presentation.Shortcut(Key.D0));
        for (int i = 0; i < 9; i++)
            Assert.Same(Presentation.Navigation.ElementAtOrDefault(i), Presentation.Shortcut(Key.D1 + i));
        Assert.Null(Presentation.Shortcut(Key.F5));
    }

    [Fact]
    public void AlertIconOwnsIndependentCopy()
    {
        for (int i = 0; i < 32; i++)
        {
            using var icon = MainWindow.WithDot(System.Drawing.SystemIcons.Application);
            using var bitmap = icon.ToBitmap();
            Assert.Equal(32, bitmap.Width);
        }
    }
}
