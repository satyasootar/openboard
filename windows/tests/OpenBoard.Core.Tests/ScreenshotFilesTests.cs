using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public sealed class ScreenshotFilesTests
{
    [Fact]
    public async Task AttachmentsStayWithTheirTaskAndCleanupIsScoped()
    {
        using var temp = new TempStore();
        var first = new TaskItem { Id = "item", ProjectId = "project-one" };
        var other = first with { ProjectId = "project-two" };
        var files = new ScreenshotFiles(temp.Path);
        await files.SaveAsync(first, stream => stream.WriteAsync(new byte[] { 1, 2, 3 }).AsTask());
        await files.SaveAsync(other, stream => stream.WriteAsync(new byte[] { 4 }).AsTask());

        var reopened = new ScreenshotFiles(temp.Path);
        Assert.Equal(3, reopened.ProjectBytes(first.ProjectId));
        Assert.Equal(1, reopened.ProjectBytes(other.ProjectId));
        var path = Assert.Single(reopened.List(first with { Title = "New title" }));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.Throws<ArgumentException>(() => reopened.Delete(first, "../outside.png"));
        reopened.Delete(first, Path.GetFileName(path));
        Assert.Empty(reopened.List(first));
        Assert.Equal(0, reopened.ProjectBytes(first.ProjectId));
        Assert.Single(reopened.List(other));
    }

    [Fact]
    public async Task FailedWriteLeavesNoScreenshotOrTemporaryFile()
    {
        using var temp = new TempStore();
        var task = new TaskItem { Id = "item", ProjectId = "project" };
        var files = new ScreenshotFiles(temp.Path);
        await Assert.ThrowsAsync<IOException>(() => files.SaveAsync(task, async stream =>
        {
            await stream.WriteAsync(new byte[] { 1 });
            throw new IOException("Write interrupted");
        }));
        Assert.Empty(files.List(task));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(temp.Folder, "Screenshots"), "*", SearchOption.AllDirectories));
    }
}
