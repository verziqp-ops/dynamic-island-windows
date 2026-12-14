using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public sealed class ImageFileConversionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("atoll-convert-").FullName;
    // A single-pixel, static PNG; its transparent pixels also exercise the JPEG background.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNgYAAAAAMAASsJTYQAAAAASUVORK5CYII=");

    [Fact]
    public async Task WritesAJpegAndKeepsTheOriginalBytes()
    {
        var input = Path.Combine(_dir, "input.png");
        var output = Path.Combine(_dir, "input.jpg");
        File.WriteAllBytes(input, Png);

        var result = await ImageFileConversion.ConvertAsync([new(input, output)]);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Count);
        Assert.Equal(Png, File.ReadAllBytes(input));
        Assert.True(File.ReadAllBytes(output).AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }));
    }

    [Fact]
    public async Task AConflictAfterPreviewDoesNotOverwriteEitherFile()
    {
        var input = Path.Combine(_dir, "image.png");
        var output = Path.Combine(_dir, "image.jpg");
        File.WriteAllBytes(input, Png);
        var plan = BatchRename.Plan([input], "", "", "jpg");
        File.WriteAllText(output, "keep me");

        var result = await ImageFileConversion.ConvertAsync(plan);

        Assert.Equal(0, result.Count);
        Assert.Single(result.Errors);
        Assert.Equal("keep me", File.ReadAllText(output));
        Assert.Equal(Png, File.ReadAllBytes(input));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    public void Dispose() => Directory.Delete(_dir, true);
}
