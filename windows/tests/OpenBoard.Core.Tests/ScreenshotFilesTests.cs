using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public sealed class ScreenshotFilesTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 4];

    private static (TaskItem First, TaskItem Other) TwoTasks(TempStore temp)
    {
        var one = temp.Store.CreateProject("One");
        var two = temp.Store.CreateProject("Two");
        var first = temp.Store.CreateTask(temp.Store.Lanes(one.Id)[1].Id, "First", atTop: false);
        var other = temp.Store.CreateTask(temp.Store.Lanes(two.Id)[1].Id, "Other", atTop: false);
        return (first, other);
    }

    [Fact]
    public async Task AttachmentsStayWithTheirTaskAndCleanupIsScoped()
    {
        using var temp = new TempStore();
        var (first, other) = TwoTasks(temp);
        var files = new ScreenshotFiles(temp.Store);
        var saved = await files.SaveAsync(first, stream => stream.WriteAsync(Png).AsTask());
        await files.SaveAsync(other, stream => stream.WriteAsync(Jpeg).AsTask());
        Assert.Equal("image/png", saved.MediaType);
        Assert.EndsWith(".png", saved.Name);

        Assert.Equal(Png.Length, files.ProjectBytes(first.ProjectId));
        Assert.Equal(Jpeg.Length, files.ProjectBytes(other.ProjectId));
        var image = Assert.Single(files.List(first with { Title = "New title" }));
        Assert.Equal(Png, File.ReadAllBytes(image.Path));
        // The folder the app has always used: Screenshots/<project id>/<task id>/ beside the store.
        Assert.Equal(Path.Combine(temp.Folder, "Screenshots", first.ProjectId, first.Id), Path.GetDirectoryName(image.Path));
        Assert.Equal("image/jpeg", Assert.Single(files.List(other)).MediaType);
        // The core records each image in the item's History.
        Assert.Contains(temp.Store.TaskHistory(first.Id), change => change.Field == "attachment" && change.NewValue == image.Name);

        Assert.Throws<CoreException>(() => files.Delete(first, "../outside.png"));
        files.Delete(first, image.Name);
        Assert.Empty(files.List(first));
        Assert.Equal(0, files.ProjectBytes(first.ProjectId));
        Assert.Single(files.List(other));
    }

    [Fact]
    public async Task ARefusedOrFailedWriteLeavesNoImageOrTemporaryFile()
    {
        using var temp = new TempStore();
        var (task, _) = TwoTasks(temp);
        var files = new ScreenshotFiles(temp.Store);
        await Assert.ThrowsAsync<IOException>(() => files.SaveAsync(task, async stream =>
        {
            await stream.WriteAsync(Png);
            throw new IOException("Write interrupted");
        }));
        // What isn't an image is refused by the core with the reason.
        var refused = await Assert.ThrowsAsync<CoreException>(() =>
            files.SaveAsync(task, stream => stream.WriteAsync(new byte[] { 1, 2, 3 }).AsTask()));
        Assert.Contains("not a PNG, JPEG, WebP, or GIF image", refused.Message);
        Assert.Empty(files.List(task));
        var folder = Path.Combine(temp.Folder, "Screenshots");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any());
        Assert.Empty(Directory.EnumerateFiles(Path.GetTempPath(), "openboard-paste-*.tmp"));
    }

    [Fact]
    public void ScreenshotsPastedBeforeTheCoreOwnedThemStillList()
    {
        using var temp = new TempStore();
        var (task, _) = TwoTasks(temp);
        var folder = Path.Combine(temp.Folder, "Screenshots", task.ProjectId, task.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, $"{Guid.NewGuid():N}.png"), Png);
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), [1]);
        var image = Assert.Single(new ScreenshotFiles(temp.Store).List(task));
        Assert.Equal(Png.Length, image.Size);
    }
}
