using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;

namespace OpenBoard.App;

internal sealed class TaskAttachments
{
    private readonly AppModel model;
    private readonly MainWindow shell;
    private readonly ScreenshotFiles files;
    private readonly StackPanel images = new() { Spacing = 8 };
    private string? renderedTask;
    private string renderedImages = "";
    private bool busy;

    public FrameworkElement Element { get; }

    public TaskAttachments(MainWindow shell)
    {
        this.shell = shell;
        model = shell.Model;
        files = new ScreenshotFiles(model.Store);
        // An agent or the command can add or remove an image: look again whenever the store changed.
        model.Reloaded += () => Render(model.SelectedTask);
        var paste = Ui.Button("Paste screenshot", () => _ = RunAsync(PasteAsync)).Id("paste-screenshot");
        var cleanup = Ui.Button("Clean up…", () => _ = RunAsync(CleanupAsync)).Id("cleanup-screenshots");
        var actions = new FlowPanel { Spacing = 6 };
        actions.Children.Add(paste);
        actions.Children.Add(cleanup);
        Element = Ui.Column(8, Ui.BodyStrong("Attachments"), actions, images);
    }

    public void Render(TaskItem? task, bool refresh = false)
    {
        IReadOnlyList<Attachment> listed = [];
        Exception? failure = null;
        if (task is not null)
        {
            try { listed = files.List(task); }
            catch (Exception error) when (IsFileError(error)) { failure = error; }
        }
        // The previews are rebuilt only when the item or its images changed, so they don't flicker
        // on every reload.
        var names = failure?.Message ?? string.Join("|", listed.Select(image => image.Name));
        if (!refresh && task?.Id == renderedTask && names == renderedImages) return;
        renderedTask = task?.Id;
        renderedImages = names;
        images.Children.Clear();
        if (task is null) return;
        if (failure is not null)
        {
            images.Children.Add(Ui.Caption($"Screenshots unavailable. {failure.Message}"));
            return;
        }
        foreach (var image in listed)
        {
            var caption = Ui.Caption(Kind(image));
            var remove = Ui.Button("Delete…", () => _ = RunAsync(() => DeleteAsync(task, image.Path))).Id("delete-screenshot");
            var preview = new Image { MaxHeight = 240, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
            images.Children.Add(Ui.Column(4, Ui.Columns("*,auto", caption, remove), preview));
            _ = LoadPreviewAsync(image.Path, preview, caption);
        }
        if (images.Children.Count == 0) images.Children.Add(Ui.Caption("No screenshots"));
    }

    /// <summary>"PNG image · 240 KB": the core tells the kinds apart by their first bytes.</summary>
    private static string Kind(Attachment image)
    {
        var kind = image.MediaType.Replace("image/", "").ToUpperInvariant();
        var size = image.Size >= 1024 * 1024 ? $"{image.Size / (1024.0 * 1024.0):0.#} MB" : $"{Math.Max(1, image.Size / 1024)} KB";
        return $"{kind} image · {size}";
    }

    private static async Task LoadPreviewAsync(string path, Image preview, TextBlock caption)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked files are not screenshots.");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var stream = file.AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = 1000 };
            await bitmap.SetSourceAsync(stream);
            preview.Source = bitmap;
            preview.Id("screenshot-preview", "Attached screenshot");
        }
        catch (Exception error) when (IsFileError(error))
        {
            caption.Text = "Screenshot preview unavailable";
        }
    }

    private async Task PasteAsync()
    {
        if (model.SelectedTask is not { } task) return;
        var clipboard = Clipboard.GetContent();
        if (!clipboard.Contains(StandardDataFormats.Bitmap))
        {
            model.ErrorMessage = "Copy a screenshot before pasting it here.";
            return;
        }

        var reference = await clipboard.GetBitmapAsync();
        using var source = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        await files.SaveAsync(task, async file =>
        {
            using var stream = file.AsRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
        });
    }

    /// The notes toolbar's Image button: a picked image file joins the item's attachments.
    public void AddImage() => _ = RunAsync(AddImageAsync);

    private async Task AddImageAsync()
    {
        if (model.SelectedTask is not { } task) return;
        string? path = shell.Launch.IsTest ? Environment.GetEnvironmentVariable("APP_PICK_FILE") : null;
        if (path is null && !shell.Launch.IsTest)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary };
            foreach (var type in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp" }) picker.FileTypeFilter.Add(type);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, shell.Handle);
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        // The core checks that it is an image, and copies it.
        if (path is not null) model.Store.AddAttachment(task.Id, path);
    }

    private async Task DeleteAsync(TaskItem task, string path)
    {
        var dialog = DeleteDialog("Delete screenshot?", $"Remove the screenshot from {model.Identifier(task)} and delete its file.")
            .Id("delete-screenshot-dialog");
        dialog.PrimaryButtonText = "Delete screenshot";
        if (await shell.ShowDialog(dialog) == ContentDialogResult.Primary)
            files.Delete(task, Path.GetFileName(path));
    }

    private async Task CleanupAsync()
    {
        if (model.SelectedTask is not { } task) return;
        var items = new StackPanel { Spacing = 4 };
        var choices = new List<(TaskItem Task, List<string> Paths, CheckBox Box)>();
        foreach (var candidate in model.TasksFor(task.ProjectId).Concat(model.ArchivedTasks(task.ProjectId)).OrderBy(t => t.CreatedAt))
        {
            var paths = files.List(candidate).Select(image => image.Path).ToList();
            if (paths.Count == 0) continue;
            var identifier = model.Identifier(candidate);
            var status = candidate.ArchivedAt is not null ? "Archived" : candidate.Status == OpenBoard.Core.TaskStatus.Done ? "Done" : "Open";
            var box = new CheckBox
            {
                Content = Ui.Column(3, Ui.Text($"{identifier} · {candidate.Title}", 13),
                    Ui.Caption($"{status} · {paths.Count} screenshot(s)")),
            }.Id($"cleanup-{identifier}", $"{identifier} {candidate.Title}, {status}, {paths.Count} screenshots");
            ToolTipService.SetToolTip(box, string.Join("\n", paths.Select(Path.GetFileName)));
            choices.Add((candidate, paths, box));
            items.Children.Add(box);
        }
        if (choices.Count == 0)
        {
            model.ErrorMessage = "This project has no screenshots to clean up.";
            return;
        }

        var dialog = DeleteDialog("Clean up project screenshots", Ui.Column(8,
            Ui.Text("Select work items to delete their screenshot files. The work items and their history will be kept.", 13),
            new ScrollViewer { Content = items, MaxHeight = 320 })).Id("cleanup-screenshots-dialog");
        dialog.IsPrimaryButtonEnabled = false;
        foreach (var choice in choices)
        {
            choice.Box.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
            choice.Box.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = choices.Any(item => item.Box.IsChecked == true);
        }
        if (await shell.ShowDialog(dialog) != ContentDialogResult.Primary) return;

        var failures = new List<string>();
        foreach (var choice in choices.Where(item => item.Box.IsChecked == true))
        {
            foreach (var path in choice.Paths)
            {
                try { files.Delete(choice.Task, Path.GetFileName(path)); }
                catch (Exception error) when (IsFileError(error))
                {
                    failures.Add($"{model.Identifier(choice.Task)}: {error.Message}");
                }
            }
        }
        if (failures.Count > 0) model.ErrorMessage = $"Some screenshots could not be deleted. {string.Join("\n", failures.Distinct())}";
    }

    private ContentDialog DeleteDialog(string title, object content) => new()
    {
        Title = title,
        Content = content,
        PrimaryButtonText = "Delete screenshots",
        CloseButtonText = "Cancel",
        DefaultButton = ContentDialogButton.Close,
    };

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException)
        {
            model.ErrorMessage = $"Screenshot operation failed. {error.Message}";
        }
        finally
        {
            busy = false;
            Render(model.SelectedTask, refresh: true);
        }
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or COMException or CoreException;
}
