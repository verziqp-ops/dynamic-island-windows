using System.IO;
using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public sealed class BatchRenameTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("atoll-rename-").FullName;

    [Fact]
    public void RejectsDuplicateTargetsBeforeChangingAnyFile()
    {
        var first = MakeFile("photo.jpg", "first");
        var second = MakeFile("photo.png", "second");

        Assert.Throws<IOException>(() => BatchRename.Plan([first, second], "", "", "webp"));
        Assert.Equal("first", File.ReadAllText(first));
        Assert.Equal("second", File.ReadAllText(second));
    }

    [Fact]
    public void CollisionAfterPreviewRestoresEarlierNamesWithoutOverwritingTheCollision()
    {
        var first = MakeFile("one.txt", "first");
        var second = MakeFile("two.txt", "second");
        var plan = BatchRename.Plan([first, second], "new-", "", "");

        var collision = MakeFile("new-two.txt", "keep this");
        Assert.NotEmpty(BatchRename.Execute(plan));
        Assert.Equal("first", File.ReadAllText(first));
        Assert.Equal("second", File.ReadAllText(second));
        Assert.Equal("keep this", File.ReadAllText(collision));
        Assert.False(File.Exists(plan[0].Destination));
    }

    private string MakeFile(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
