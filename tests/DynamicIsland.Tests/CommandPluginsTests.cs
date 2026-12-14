using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class CommandPluginsTests
{
    private const string Valid = """
        {"schemaVersion":1,"id":"sample.links","name":"Sample links","actions":[{"title":"Documentation","url":"https://example.org/docs","keywords":["help","manual"]}]}
        """;

    [Fact]
    public void ReadsRestrictedWebAction()
    {
        var plugin = CommandPlugins.Parse(Valid);
        Assert.Equal("sample.links", plugin.Id);
        Assert.Equal("https://example.org/docs", Assert.Single(plugin.Actions).Url);
    }

    [Theory]
    [InlineData("file:///C:/Windows/system32/cmd.exe")]
    [InlineData("http://example.org")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:pass@example.org")]
    public void RejectsUnsafeActionUrl(string url) =>
        Assert.Throws<InvalidDataException>(() => CommandPlugins.Parse(Valid.Replace("https://example.org/docs", url)));

    [Fact]
    public void DiscoversOnlyTopLevelManifestsAndReportsInvalidOnes()
    {
        var folder = Path.Combine(Path.GetTempPath(), "atoll-plugins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        try
        {
            File.WriteAllText(Path.Combine(folder, "good.json"), Valid);
            File.WriteAllText(Path.Combine(folder, "bad.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "nested", "hidden.json"), Valid);
            var found = CommandPlugins.Discover(folder);
            Assert.Equal(2, found.Count);
            Assert.Single(found, entry => entry.Plugin?.Id == "sample.links");
            Assert.Single(found, entry => entry.Error != null);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
