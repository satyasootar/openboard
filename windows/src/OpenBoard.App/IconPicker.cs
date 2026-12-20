using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;

namespace OpenBoard.App;

public static class IconPicker
{
    public static FrameworkElement Build(MainWindow shell, Project project, Action<string> pick, bool compact = false)
    {
        var current = project.Icon;
        var iconTiles = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);

        var tabs = new SelectorBar();
        var emojiTab = new SelectorBarItem { Text = "Emoji" }.Id("icon-tab-emoji");
        var iconTab = new SelectorBarItem { Text = "Icon" }.Id("icon-tab-icon");
        var imageTab = new SelectorBarItem { Text = "Image" }.Id("icon-tab-image");
        tabs.Items.Add(emojiTab);
        tabs.Items.Add(iconTab);
        tabs.Items.Add(imageTab);
        var imagePreview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Center }.Id("icon-image-preview");
        var imageError = Ui.Text("", 12, null, Ui.Critical).Id("icon-image-error");
        var chooseImage = Ui.Button("Choose PNG…", () => { }).Id("icon-choose-image");
        var imagePane = Ui.Column(12, imagePreview, chooseImage, imageError);

        var emojiGrid = Grid(emoji: true);
        emojiGrid.Id("icon-emoji-grid");
        var iconGrid = Grid(emoji: false);
        iconGrid.Id("icon-symbol-grid");
        var search = new TextBox { PlaceholderText = "Search" }.Id("icon-search");
        var categories = new Grid();
        var emojiPane = new Grid { RowSpacing = 6 };
        emojiPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        emojiPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        emojiPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        emojiPane.Children.Add(search);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(emojiGrid, 1);
        emojiPane.Children.Add(emojiGrid);
        Microsoft.UI.Xaml.Controls.Grid.SetRow(categories, 2);
        emojiPane.Children.Add(categories);

        emojiGrid.ItemsSource = EmojiCatalog.All.ToList();
        var seenVisuals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ProjectIcons.All)
        {
            var visualKey = ProjectIcons.VectorPath(name) ?? ProjectIcons.Glyph(name);
            if (!seenVisuals.Add(visualKey)) continue;
            var tile = new Grid
            {
                Width = 34,
                Height = 34,
                Background = Ui.Transparent,
                Tag = name,
                Children = { Parts.ProjectIconGlyph(name, project.Color, 16) },
            }.Tip(name);
            iconTiles[name] = tile;
            iconGrid.Items.Add(tile);
        }
        void Select()
        {
            imagePreview.Content = Parts.ProjectIconGlyph(current, project.Color, 96);
            emojiGrid.SelectedItem = ProjectIcons.IsEmoji(current) ? current : null;
            iconGrid.SelectedItem = !ProjectIcons.IsEmoji(current) && current.Length > 0 && iconTiles.TryGetValue(current, out var found) ? found : null;
        }

        void Pick(string icon)
        {
            current = icon;
            pick(icon);
            Select();
        }
        chooseImage.Click += async (_, _) =>
        {
            chooseImage.IsEnabled = false;
            imageError.Text = "";
            try
            {
                string? path = shell.Launch.IsTest ? Environment.GetEnvironmentVariable("APP_PICK_FILE") : null;
                if (path is null)
                {
                    var picker = new Windows.Storage.Pickers.FileOpenPicker();
                    picker.FileTypeFilter.Add(".png");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, shell.Handle);
                    path = (await picker.PickSingleFileAsync())?.Path;
                }
                if (path is not null) Pick(await ProjectImage.ReadAsync(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                imageError.Text = "Could not open this PNG. Choose a valid image.";
            }
            finally { chooseImage.IsEnabled = true; }
        };
        emojiGrid.ItemClick += (_, e) => Pick((string)e.ClickedItem);
        iconGrid.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: string name }) Pick(name);
        };
        search.TextChanged += (_, _) =>
        {
            var query = search.Text.Trim();
            emojiGrid.ItemsSource = query.Length == 0 ? EmojiCatalog.All.ToList() : EmojiCatalog.Search(query);
            Select();
        };

        for (var index = 0; index < EmojiCatalog.Categories.Count; index++)
        {
            var category = EmojiCatalog.Categories[index];
            categories.ColumnDefinitions.Add(new ColumnDefinition());
            var button = new Button
            {
                Content = Ui.Icon(category.Glyph, 14, Ui.TextSecondary),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0, 5, 0, 5),
            }.Tip(category.Name).Id($"icon-category-{category.Id}");
            button.Click += (_, _) =>
            {
                if (search.Text.Length > 0) search.Text = "";
                if (category.Emoji.FirstOrDefault() is { } first) emojiGrid.ScrollIntoView(first, ScrollIntoViewAlignment.Leading);
            };
            Microsoft.UI.Xaml.Controls.Grid.SetColumn(button, index);
            categories.Children.Add(button);
        }

        var clear = Ui.IconButton("", "Remove the icon", () => Pick(""), 12).Id("icon-clear");
        var body = new Grid { Height = compact ? 280 : 330 };
        body.Children.Add(emojiPane);
        body.Children.Add(iconGrid);
        body.Children.Add(imagePane);
        void ShowTab()
        {
            var showsEmoji = tabs.SelectedItem == emojiTab;
            var showsImage = tabs.SelectedItem == imageTab;
            emojiPane.Visibility = showsEmoji ? Visibility.Visible : Visibility.Collapsed;
            iconGrid.Visibility = !showsEmoji && !showsImage ? Visibility.Visible : Visibility.Collapsed;
            imagePane.Visibility = showsImage ? Visibility.Visible : Visibility.Collapsed;
        }
        tabs.SelectionChanged += (_, _) => ShowTab();
        tabs.SelectedItem = current.StartsWith(ProjectImage.Prefix, StringComparison.Ordinal) ? imageTab :
            ProjectIcons.IsEmoji(current) ? emojiTab : iconTab;
        ShowTab();
        Select();

        var root = Ui.Column(8, Ui.Columns("*,auto", tabs, clear), body);
        root.Width = compact ? 300 : 316;
        root.Padding = compact ? new Thickness(0) : new Thickness(12);
        root.Id("icon-picker", "Project icon picker");
        return root;
    }

    private static GridView Grid(bool emoji)
    {
        var style = new Style(typeof(GridViewItem));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 34.0));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 34.0));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 34.0));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 34.0));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(Control.FontSizeProperty, emoji ? 20.0 : 16.0));
        if (!emoji) style.Setters.Add(new Setter(Control.FontFamilyProperty, Ui.Icons));
        else style.Setters.Add(new Setter(Control.FontFamilyProperty, new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Emoji")));
        return new GridView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            ItemContainerStyle = style,
            Padding = new Thickness(0),
        };
    }
}
