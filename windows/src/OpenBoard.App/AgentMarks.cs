using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// The small mark that says who made or finished a work item: an AI provider, an agent the core's
/// table doesn't know, the command line, or you. Which provider a name belongs to is the core's
/// answer (<c>AppModel.ProviderOf</c>); this only draws it.
/// A provider's mark is its own logo where the file could be taken from the provider's site
/// (<see cref="Logo"/>: the shapes as that file has them, only scaled), and a letter tile in the
/// app's own style for the others. The logos are trademarks of their owners, shown only to name the
/// agent that did the work; the README lists them. A logo is never drawn from memory: a provider
/// gets one when its file is at hand, with where and when it was taken written beside it.
/// </summary>
public static class AgentMarks
{
    // Cursor's cube: the first path of https://ptht05hbb1ssoooe.public.blob.vercel-storage.com/assets/brand/brand-logo-1.svg,
    // which https://cursor.com/brand offers (taken 2026-12-23). That file is the cube and the
    // wordmark, 1600 by 1000, #EDECEC on #1B1913; the cube sits in x 400 to 566.79, y 395 to 585.
    private const string CursorCube = "M563.463 439.971L487.344 396.057C484.899 394.646 481.883 394.646 479.439 396.057L403.323 439.971C401.269 441.156 400 443.349 400 445.723V534.276C400 536.647 401.269 538.843 403.323 540.029L479.443 583.943C481.887 585.353 484.903 585.353 487.347 583.943L563.466 540.029C565.521 538.843 566.79 536.651 566.79 534.276V445.723C566.79 443.352 565.521 441.156 563.466 439.971H563.463ZM558.681 449.273L485.199 576.451C484.703 577.308 483.391 576.958 483.391 575.966V492.691C483.391 491.027 482.501 489.488 481.058 488.652L408.887 447.016C408.03 446.52 408.38 445.209 409.373 445.209H556.337C558.424 445.209 559.728 447.47 558.685 449.276H558.681V449.273Z";

    // Mistral AI's mark: the ten rectangles of https://mistral.ai/favicon.svg (taken 2026-12-23), a
    // 183 by 183 file: x, y, width, height, fill. https://mistral.ai/brand offers the same mark as
    // PNG only, and says not to deform or recolor it and to use one color on a busy background.
    private static readonly (double X, double Y, double W, double H, string Fill)[] MistralBlocks =
    [
        (33, 33, 24, 23, "#FFAF01"), (33, 56, 47, 24, "#FF8204"), (33, 80, 118, 23, "#FA500F"),
        (127, 103, 24, 24, "#E10500"), (80, 103, 24, 24, "#E10500"), (33, 103, 24, 24, "#E10500"),
        (104, 127, 70, 23, "#C4001D"), (10, 127, 70, 23, "#C4001D"), (104, 56, 47, 24, "#FF8204"),
        (127, 33, 24, 23, "#FFAF01"),
    ];

    /// <summary>
    /// A provider's own logo at <paramref name="size"/>, or null for one that has only a letter tile.
    /// The shapes keep the file's coordinates and are moved and scaled as one, never reshaped.
    /// <paramref name="ink"/> draws it in one color, for dense rows; without it the logo has the
    /// file's colors (Cursor's has none of its own: it takes the text color).
    /// </summary>
    private static FrameworkElement? Logo(string providerId, double size, Brush? ink)
    {
        // The square of the file that holds the mark: its left, top, and side.
        var (left, top, side) = providerId switch { "cursor" => (388.395, 395.0, 190.0), "mistral" => (10.0, 9.5, 164.0), _ => (0, 0, 0) };
        if (side == 0) return null;
        var canvas = new Canvas { Width = side, Height = side };
        void Add(Shape shape, double x, double y)
        {
            Canvas.SetLeft(shape, x - left);
            Canvas.SetTop(shape, y - top);
            canvas.Children.Add(shape);
        }
        if (providerId == "cursor")
        {
            Add(new Microsoft.UI.Xaml.Shapes.Path { Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), CursorCube), Fill = ink ?? Ui.TextPrimary }, 0, 0);
        }
        else
        {
            foreach (var block in MistralBlocks)
                Add(new Rectangle { Width = block.W, Height = block.H, Fill = ink ?? Ui.HexBrush(block.Fill) }, block.X, block.Y);
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
    }

    /// <summary>A provider's letters and tile color (a palette token or a hex color).</summary>
    private static (string Letters, string Color) Look(string providerId) => providerId switch
    {
        "claude" => ("C", "orange"),
        "openai" => ("O", "green"),
        "gemini" => ("G", "blue"),
        "deepseek" => ("D", "indigo"),
        "grok" => ("X", "#737373"),
        "mistral" => ("M", "red"),
        "qwen" => ("Q", "purple"),
        "copilot" => ("Co", "#6E7781"),
        "cursor" => ("Cu", "teal"),
        _ => ("?", "#737373"),
    };

    /// <summary>
    /// The mark for an actor name from History: the provider's logo or its letter tile.
    /// <paramref name="quiet"/> draws it in the text color with no fill, for dense rows, so a board
    /// of cards doesn't turn into a rainbow.
    /// </summary>
    public static FrameworkElement Mark(AppModel model, string actor, double size = 16, bool quiet = false)
    {
        var provider = model.ProviderOf(actor);
        if (provider.Id is "you" or "cli")
        {
            // A person for the app, a prompt for the command line.
            return Ui.Icon(provider.Id == "you" ? "\uE77B" : "\uE756", size * 0.9, Ui.TextSecondary);
        }
        if (Logo(provider.Id, size, quiet ? Ui.TextSecondary : null) is { } logo) return logo;
        var known = provider.Id != "agent";
        var (letters, colorName) = known ? Look(provider.Id) : (actor.Trim()[..1].ToUpperInvariant(), "#737373");
        var color = Ui.Token(colorName);
        return new Border
        {
            Width = size,
            Height = size,
            // A rounded square for a provider, a circle for an agent only known by its name.
            CornerRadius = new CornerRadius(known ? size * 0.28 : size / 2),
            Background = quiet ? null : Ui.Solid(color),
            BorderBrush = quiet ? Ui.TextTertiary : null,
            BorderThickness = new Thickness(quiet ? 1 : 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = letters,
                FontSize = Math.Round(size * (letters.Length > 1 ? 0.46 : 0.6)),
                FontWeight = FontWeights.SemiBold,
                Foreground = quiet ? Ui.TextSecondary : Ui.Solid(Ui.ContrastInk(color)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextLineBounds = TextLineBounds.Tight,
            },
        };
    }

    /// <summary>
    /// For a Kanban card or a List row: the maker's mark, and on a done item the finisher's with a
    /// check. Nothing when the Display switch "Agents" is off.
    /// </summary>
    public static FrameworkElement? OnCard(AppModel model, TaskItem task)
    {
        if (!model.Settings.Bool(SettingKey.ShowAgents)) return null;
        var says = $"Created by {model.ActorTitle(task.CreatedBy)}";
        var row = Ui.Row(3, Mark(model, task.CreatedBy, 13, quiet: true));
        if (task.Status == TaskStatus.Done)
        {
            says += $", finished by {model.ActorTitle(task.CompletedBy)}";
            row.Children.Add(Ui.Row(1, Mark(model, task.CompletedBy, 13, quiet: true), Ui.Icon("\uE73E", 8, Ui.TextTertiary)));
        }
        return row.Tip(says).Id($"agents-{model.Identifier(task)}", says);
    }

    /// <summary>The mark with the name beside it: "Claude · claude-code".</summary>
    public static StackPanel Named(AppModel model, string actor, double size = 16, string? id = null)
    {
        var name = Ui.Text(model.ActorTitle(actor), 13, null, Ui.TextSecondary);
        if (id is not null) name.Id(id);
        return Ui.Row(6, Mark(model, actor, size), name);
    }
}
