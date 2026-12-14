using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public sealed class DesktopWindowLayoutTests
{
    [Fact]
    public void ColumnsKeepGapsAndTheFullWorkAreaOnAMonitorLeftOfPrimary()
    {
        var workArea = new DesktopWindowLayout.Bounds(-1600, 32, 1600, 860);
        var tiles = DesktopWindowLayout.Plan(workArea, 3, columns: true, gap: 12);

        Assert.Equal(3, tiles.Count);
        Assert.Equal(workArea.X + 12, tiles[0].X);
        Assert.Equal(workArea.X + workArea.Width - 12, tiles[^1].X + tiles[^1].Width);
        Assert.All(tiles, tile =>
        {
            Assert.Equal(workArea.Y + 12, tile.Y);
            Assert.Equal(workArea.Height - 24, tile.Height);
        });
        for (int i = 1; i < tiles.Count; i++)
            Assert.Equal(12, tiles[i].X - tiles[i - 1].X - tiles[i - 1].Width);
    }

    [Fact]
    public void GridUsesTheRemainingRowAndDoesNotOverlapTheFirst()
    {
        var tiles = DesktopWindowLayout.Plan(new(0, 20, 1000, 1000), 3, columns: false, gap: 10);

        Assert.Equal(3, tiles.Count);
        Assert.Equal(tiles[0].Y, tiles[1].Y);
        Assert.Equal(tiles[0].Y + tiles[0].Height + 10, tiles[2].Y);
        Assert.Equal(980, tiles[2].Width);
    }

    [Fact]
    public void TinyWorkAreasDoNotProduceInvalidTiles()
    {
        Assert.Empty(DesktopWindowLayout.Plan(new(0, 0, 300, 240), 4, columns: true, gap: 48));
    }
}
