using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// The small mark that says who made or finished a work item: an AI provider, an agent the core's
/// table doesn't know, the command line, or you. Which provider a name belongs to is the core's
/// answer (<c>AppModel.ProviderOf</c>); this only draws it.
/// The provider marks are letter tiles in the app's own style, not the providers' logos: those are
/// trademarks, to be taken from each provider's press kit once their terms are read (OB-37).
/// </summary>
public static class AgentMarks
{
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
    /// The mark for an actor name from History. <paramref name="quiet"/> draws it in the text color
    /// with no fill, for dense rows, so a board of cards doesn't turn into a rainbow.
    /// </summary>
    public static FrameworkElement Mark(AppModel model, string actor, double size = 16, bool quiet = false)
    {
        var provider = model.ProviderOf(actor);
        if (provider.Id is "you" or "cli")
        {
            // A person for the app, a prompt for the command line.
            return Ui.Icon(provider.Id == "you" ? "\uE77B" : "\uE756", size * 0.9, Ui.TextSecondary);
        }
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
