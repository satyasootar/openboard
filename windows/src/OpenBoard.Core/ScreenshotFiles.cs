namespace OpenBoard.Core;

/// <summary>
/// A work item's images, for the app. The core owns them (<c>core/src/attachments.rs</c>: the folder
/// beside the store, the checks, the History entries), so the command and agents see the same files;
/// this only adapts its calls to what the views use.
/// </summary>
public sealed class ScreenshotFiles(ProjectStore store)
{
    public long ProjectBytes(string projectId) => store.AttachmentsSize(projectId);

    /// <summary>The item's images, newest first.</summary>
    public IReadOnlyList<Attachment> List(TaskItem task) => store.Attachments(task.Id);

    /// <summary>
    /// Adds an image the caller writes (a pasted screenshot): it goes to a temporary file first, and
    /// the core checks and copies it, so a failed write leaves nothing on the item.
    /// </summary>
    public async Task<Attachment> SaveAsync(TaskItem task, Func<Stream, Task> write)
    {
        var pending = Path.Combine(Path.GetTempPath(), $"openboard-paste-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await write(stream);
            return store.AddAttachment(task.Id, pending);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public void Delete(TaskItem task, string name) => store.RemoveAttachment(task.Id, name);
}
