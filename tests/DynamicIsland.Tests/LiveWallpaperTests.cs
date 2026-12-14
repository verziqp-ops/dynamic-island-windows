using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public sealed class LiveWallpaperTests
{
    [Theory]
    [InlineData(@"\\example.invalid\videos\clip.mp4")]
    [InlineData(@"\\?\C:\clip.mp4")]
    [InlineData("https://example.invalid/clip.mp4")]
    [InlineData("clip.mp4")]
    [InlineData(@"C:\wallpaper.html")]
    public void RejectsNetworkDeviceRelativeAndUnsupportedSources(string path) =>
        Assert.Throws<InvalidDataException>(() => LiveWallpaperHost.LocalVideo(path));

    [Fact]
    public void ExistingLocalMp4BecomesAFileUriAndMissingFileIsRejected()
    {
        var dir = Directory.CreateTempSubdirectory("atoll-video-wallpaper-").FullName;
        try
        {
            var path = Path.Combine(dir, "clip sample.MP4");
            Assert.Throws<FileNotFoundException>(() => LiveWallpaperHost.LocalVideo(path));
            // This tests source validation; decoding happens in the playback surface.
            File.WriteAllBytes(path, []);
            Assert.Equal(path, LiveWallpaperHost.LocalVideo(path).LocalPath);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
