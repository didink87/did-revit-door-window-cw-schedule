using DwcSchedule.Revit.Ui;

namespace DwcSchedule.Ui.Tests;

public class PackagingTests
{
    [Fact]
    public void Seed_file_ships_next_to_assembly()
    {
        var folder = Path.GetDirectoryName(typeof(ChooserWindow).Assembly.Location)!;

        var seed = new FileInfo(Path.Combine(folder, "DID_Seed_R2026.rvt"));

        Assert.True(seed.Exists, seed.FullName);
        Assert.True(seed.Length > 0);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void Ribbon_icon_is_embedded(int size)
    {
        var icon = Icons.Get(size);

        Assert.Equal((size, size), (icon.PixelWidth, icon.PixelHeight));
    }
}
