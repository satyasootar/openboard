using System.Diagnostics;
using System.Text;

namespace OpenBoard.Core;

public static class ResourceUsage
{
    public static long DirectoryBytes(string path)
    {
        if (!Directory.Exists(path)) return 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.EnumerateFiles(path, "*", options).Sum(file => new FileInfo(file).Length);
    }

    public static async Task<(long Memory, double Cpu)> ProcessAsync()
    {
        using var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        await Task.Delay(500);
        process.Refresh();
        var percent = (process.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds
            / Environment.ProcessorCount * 100;
        return (process.WorkingSet64, Math.Clamp(percent, 0, 100));
    }

    public static long ProjectDataBytes(ProjectStore store, string projectId) =>
        Encoding.UTF8.GetByteCount(store.ExportProjectJson(projectId));
}
