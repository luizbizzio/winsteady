using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinSteady.App;

namespace WinSteady.Tests;

public class AdaptivePresentation
{
    [Theory]
    [InlineData(372, true)]
    [InlineData(300, false)]
    public async Task SettingsEditorStaysBesideItsLabelUntilItNeedsToStack(int width, bool sideBySide)
    {
        await OnSta(() =>
        {
            var label = new TextBlock { Text = "Apply the monitoring schedule", TextWrapping = TextWrapping.Wrap };
            var editor = new Border { Width = 188, Height = 32, Background = Brushes.Teal };
            var row = new DetailRow { Children = { label, editor } };
            row.Measure(new Size(width, double.PositiveInfinity));
            row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));
            var position = editor.TranslatePoint(new Point(), row);
            Assert.Equal(sideBySide, position.Y < label.DesiredSize.Height);
            Assert.Equal(width, position.X + editor.ActualWidth, precision: 3);
            Assert.Equal(sideBySide, label.ActualWidth < width);
        });
    }

    [Theory]
    [InlineData(550, false)]
    [InlineData(680, true)]
    public async Task UnequalColumnsRespectTheWidthOfTheSmallerColumn(int width, bool sideBySide)
    {
        await OnSta(() =>
        {
            var first = new Border { Height = 40 };
            var second = new Border { Height = 45 };
            var layout = new AdaptiveLayout { MinimumColumn = 220, FirstColumnRatio = 0.62, Children = { first, second } };
            layout.Measure(new Size(width, double.PositiveInfinity));
            layout.Arrange(new Rect(0, 0, width, layout.DesiredSize.Height));
            Assert.Equal(sideBySide, second.TranslatePoint(new Point(), layout).X > 0);
            Assert.True(second.ActualWidth >= layout.MinimumColumn);
        });
    }

    [Theory]
    [InlineData(96, 720, true)]
    [InlineData(120, 720, true)]
    [InlineData(144, 720, false)]
    [InlineData(192, 720, false)]
    [InlineData(144, 1440, true)]
    [InlineData(192, 2560, true)]
    public async Task RendersReadableColumnsAtScaledViewportWidths(int dpi, int physicalWidth, bool columns)
    {
        await OnSta(() =>
        {
            double width = physicalWidth * 96d / dpi;
            var first = new Border { Background = Brushes.Teal, Height = 50 };
            var second = new Border { Background = Brushes.Orange, Height = 50 };
            var layout = new AdaptiveLayout { MinimumColumn = 248, Gap = 14, Children = { first, second } };
            layout.Measure(new Size(width, double.PositiveInfinity));
            layout.Arrange(new Rect(0, 0, width, layout.DesiredSize.Height));
            layout.UpdateLayout();
            Point position = second.TranslatePoint(new Point(), layout);
            Assert.Equal(columns, position.X > 0);
            Assert.Equal(!columns, position.Y > 0);
            Assert.True(position.X + second.ActualWidth <= width + 0.001);
            int height = (int)Math.Ceiling(layout.ActualHeight * dpi / 96d);
            var raster = new RenderTargetBitmap(physicalWidth, height, dpi, dpi, PixelFormats.Pbgra32);
            raster.Render(layout);
            byte[] sample = new byte[4];
            int x = (int)(position.X * dpi / 96d) + 10;
            int y = (int)(position.Y * dpi / 96d) + 10;
            raster.CopyPixels(new Int32Rect(x, y, 1, 1), sample, 4, 0);
            Assert.Equal(Colors.Orange.R, sample[2]);
            Assert.Equal(Colors.Orange.A, sample[3]);
        });
    }

    static async Task OnSta(Action action)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); finished.SetResult(); }
            catch (Exception ex) { finished.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
