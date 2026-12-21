using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public sealed class ResourceUsageTests
{
    [Fact]
    public async Task UsageMeasuresFilesAndCurrentProcess()
    {
        using var temp = new TempStore();
        var folder = Path.Combine(temp.Folder, "usage");
        Directory.CreateDirectory(Path.Combine(folder, "nested"));
        File.WriteAllBytes(Path.Combine(folder, "first"), new byte[7]);
        File.WriteAllBytes(Path.Combine(folder, "nested", "second"), new byte[11]);
        Assert.Equal(18, ResourceUsage.DirectoryBytes(folder));
        File.Delete(Path.Combine(folder, "first"));
        Assert.Equal(11, ResourceUsage.DirectoryBytes(folder));
        var sample = await ResourceUsage.ProcessAsync();
        Assert.True(sample.Memory > 0);
        Assert.InRange(sample.Cpu, 0, 100);
    }
}
