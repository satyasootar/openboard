using System.Security.Cryptography;
using System.Text;

namespace OpenBoard.Core;

public sealed class ScreenshotFiles(string storePath)
{
    private readonly string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storePath))!,
        Path.GetFileName(storePath).Equals("OpenBoard.sqlite", StringComparison.OrdinalIgnoreCase)
            ? "Screenshots" : Path.GetFileName(storePath) + ".screenshots");

    private static string DirectoryKey(string id) => Guid.TryParseExact(id, "D", out var guid) && id == guid.ToString("D")
        ? id : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)));

    public long ProjectBytes(string projectId) => ResourceUsage.DirectoryBytes(Path.Combine(root, DirectoryKey(projectId)));

    private string Folder(TaskItem task, bool create)
    {
        var project = Path.Combine(root, DirectoryKey(task.ProjectId));
        var folder = Path.Combine(project, DirectoryKey(task.Id));
        foreach (var directory in new[] { root, project, folder })
        {
            if (create) Directory.CreateDirectory(directory);
            if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("The screenshots folder cannot be a link.");
        }
        return folder;
    }

    private static bool IsScreenshot(string name) =>
        name.EndsWith(".png", StringComparison.Ordinal) && Guid.TryParseExact(name[..^4], "N", out _);

    public IReadOnlyList<string> List(TaskItem task)
    {
        var folder = Folder(task, create: false);
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.png")
            .Where(path => IsScreenshot(Path.GetFileName(path)))
            .OrderByDescending(File.GetCreationTimeUtc)
            .ToArray();
    }

    public async Task SaveAsync(TaskItem task, Func<Stream, Task> write)
    {
        var folder = Folder(task, create: true);
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}");
        var pending = path + ".tmp";
        try
        {
            await using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await write(stream);
            File.Move(pending, path + ".png");
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public void Delete(TaskItem task, string name)
    {
        if (!IsScreenshot(name)) throw new ArgumentException("Invalid screenshot file name.", nameof(name));
        var folder = Folder(task, create: false);
        if (Directory.Exists(folder)) File.Delete(Path.Combine(folder, name));
    }
}
