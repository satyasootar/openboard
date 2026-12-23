using OpenBoard.Core;

namespace OpenBoard.Core.Tests;

public sealed class TempStore : IDisposable
{
    public string Folder { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "openboard-tests-" + Guid.NewGuid().ToString("N"));
    public string Path => System.IO.Path.Combine(Folder, "OpenBoard.sqlite");
    public ProjectStore Store { get; }

    public TempStore(bool seeded = false)
    {
        Directory.CreateDirectory(Folder);
        Store = ProjectStore.Open(Path);
        if (seeded) SeedData.FillIfEmpty(Store);
    }

    public AppModel Model(AppSettings? settings = null) => new(Store, Path, settings ?? AppSettings.InMemory());

    public void Dispose()
    {
        Store.Dispose();
        try
        {
            // A prototype's stored files are read-only, and Directory.Delete refuses those.
            foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
