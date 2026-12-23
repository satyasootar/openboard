using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;

namespace OpenBoard.App;

internal static class ResourceUsageView
{
    public static FrameworkElement Build(AppModel model)
    {
        var rows = new StackPanel { Spacing = 8 };
        var refresh = Ui.Button("Refresh usage", () => { }).Id("resource-refresh");
        var result = Ui.Column(8, refresh, rows);
        static string Size(long bytes) => $"{bytes / 1048576.0:N2} MB";
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            rows.Children.Clear();
            try
            {
                var sample = await ResourceUsage.ProcessAsync();
                rows.Children.Add(Ui.Text($"Memory {Size(sample.Memory)} · CPU {sample.Cpu:N1}%", 13).Id("resource-process"));
                var folder = Path.GetDirectoryName(Path.GetFullPath(model.StorePath))!;
                var data = await Task.Run(() => ResourceUsage.DirectoryBytes(folder));
                var install = await Task.Run(() => ResourceUsage.DirectoryBytes(AppContext.BaseDirectory));
                var installationInsideData = Path.GetFullPath(AppContext.BaseDirectory).StartsWith(
                    folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                rows.Children.Add(Ui.Text($"Total disk usage {Size(data + (installationInsideData ? 0 : install))}", 13).Id("resource-total"));
                rows.Children.Add(Ui.Caption($"App files {Size(install)} · Local data {Size(data)}"));
                var screenshots = new ScreenshotFiles(model.Store);
                foreach (var project in model.Store.Projects(includeArchived: true))
                {
                    var images = screenshots.ProjectBytes(project.Id);
                    var estimate = ResourceUsage.ProjectDataBytes(model.Store, project.Id);
                    rows.Children.Add(Ui.Text($"{project.Name} · Screenshots {Size(images)} · Board data estimate {Size(estimate)}", 13)
                        .Id($"resource-project-{project.Key}"));
                }
                // Prototypes: their files beside the store (in local data above), and what the web view and the cards keep elsewhere.
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var launch = Program.Launch;
                var files = model.Store.Projects(includeArchived: true).Sum(project => model.Store.PrototypesSize(project.Id));
                var kept = await Task.Run(() => ResourceUsage.DirectoryBytes(PrototypeSite.DataFolder(launch.StorePath, launch.IsTest, local))
                    + ResourceUsage.DirectoryBytes(PrototypePictures.Folder(launch)));
                rows.Children.Add(Ui.Text($"Prototypes · Files {Size(files)} · Web view data and card pictures {Size(kept)}", 13).Id("resource-prototypes"));
                rows.Children.Add(Ui.Text("Board data estimates use exported JSON sizes. The database, backups, and shared files are included once in local data.", 12, null, Ui.TextSecondary));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CoreException)
            {
                rows.Children.Add(Ui.Text($"Could not measure all usage. {error.Message}", 13, null, Ui.Critical).Id("resource-error"));
            }
            finally { refresh.IsEnabled = true; }
        };
        return result;
    }
}
