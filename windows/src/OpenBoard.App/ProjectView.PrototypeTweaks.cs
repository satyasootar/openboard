using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenBoard.Core;

namespace OpenBoard.App;

/// Tweaks (the knobs a prototype's `tweaks.json` lists, moved while the page runs) and variants
/// (up to three takes on one version, of which the user picks one).
public sealed partial class ProjectView
{
    private List<TweakKnob> prototypeKnobs = new();
    private string? prototypeKnobsKey;
    /// The values while the Tweaks flyout is open and moving them; they are saved as it closes.
    private Dictionary<string, object>? tweakValues;

    /// The knobs of the version on screen, read once per version from its `tweaks.json`.
    private List<TweakKnob> KnobsOf(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var key = $"{shown.Id}|{shown.Version}|{shown.Variant}";
        if (key == prototypeKnobsKey) return prototypeKnobs;
        prototypeKnobsKey = key;
        prototypeKnobs = new List<TweakKnob>();
        try
        {
            var folder = Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant);
            if (PrototypeSite.FileIn(folder, "tweaks.json") is { } path && File.Exists(path)) prototypeKnobs = PrototypeTweaks.Read(File.ReadAllText(path));
        }
        catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
        {
            // No knobs: the page still runs at its own values.
        }
        return prototypeKnobs;
    }

    private Button? TweaksButton(Prototype prototype, List<TweakKnob> knobs)
    {
        if (knobs.Count == 0) return null;
        Button button = null!;
        button = Ui.IconButton("\uE9E9", "Tweaks: move the values this prototype offers", () => ShowTweaks(button, prototype, knobs), 14);
        return button.Id("prototype-tweaks", "Tweaks");
    }

    private void ShowTweaks(Button anchor, Prototype prototype, List<TweakKnob> knobs)
    {
        var web = prototypeWeb!;
        var saved = PrototypeTweaks.Saved(prototype.Tweaks);
        var values = new Dictionary<string, object>(saved, StringComparer.Ordinal);
        tweakValues = values;
        // The page follows at once; the store gets the values once, as the flyout closes.
        void Set(TweakKnob knob, object value)
        {
            values[knob.Name] = value;
            web.SetVariables(PrototypeTweaks.Variables(knobs, values));
        }

        var flyout = new Flyout();
        var rows = Ui.Column(12);
        foreach (var knob in knobs)
        {
            var value = PrototypeTweaks.Value(knob, values);
            var id = $"prototype-tweak-{knob.Name}";
            FrameworkElement control;
            switch (knob.Kind)
            {
                case "number":
                {
                    var says = Ui.Text(PrototypeTweaks.Css(knob, value), 12, null, Ui.TextSecondary).Width(56);
                    var slider = new Slider { Minimum = knob.Min, Maximum = knob.Max, StepFrequency = knob.Step, SmallChange = knob.Step, Value = (double)value, Width = 180 }.Id(id, knob.Name);
                    slider.ValueChanged += (_, e) =>
                    {
                        Set(knob, e.NewValue);
                        says.Text = PrototypeTweaks.Css(knob, e.NewValue);
                    };
                    control = Ui.Row(8, slider, says.Align(vertical: VerticalAlignment.Center));
                    break;
                }
                case "switch":
                {
                    var toggle = new ToggleSwitch { IsOn = (bool)value, OnContent = "On", OffContent = "Off", MinWidth = 0 }.Id(id, knob.Name);
                    toggle.Toggled += (_, _) => Set(knob, toggle.IsOn);
                    control = toggle;
                    break;
                }
                case "choice":
                {
                    var box = new ComboBox { MinWidth = 140 }.Id(id, knob.Name);
                    foreach (var option in knob.Options) box.Items.Add(option);
                    box.SelectedItem = (string)value;
                    box.SelectionChanged += (_, _) =>
                    {
                        if (box.SelectedItem is string picked) Set(knob, picked);
                    };
                    control = box;
                    break;
                }
                default:
                {
                    var hex = SixDigits((string)value);
                    var swatch = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Background = Ui.HexBrush(hex), BorderBrush = Ui.CardStroke, BorderThickness = new Thickness(1) };
                    var says = Ui.Text(hex, 12, null, Ui.TextSecondary);
                    var button = new Button { Content = Ui.Row(8, swatch, says), Padding = new Thickness(8, 4, 8, 4) }.Id(id, $"{knob.Name}, {hex}");
                    button.Click += (_, _) =>
                    {
                        var picker = new ColorPicker
                        {
                            Color = Ui.Hex(SixDigits((string)PrototypeTweaks.Value(knob, values))),
                            IsAlphaEnabled = false,
                            IsMoreButtonVisible = false,
                            IsColorChannelTextInputVisible = false,
                            IsHexInputVisible = true,
                        }.Id($"{id}-picker", knob.Name);
                        picker.ColorChanged += (_, e) =>
                        {
                            var now = Ui.ToHex(e.NewColor).ToLowerInvariant();
                            Set(knob, now);
                            swatch.Background = Ui.HexBrush(now);
                            says.Text = now;
                        };
                        Ui.Flyout(button, picker);
                    };
                    control = button;
                    break;
                }
            }
            var name = Ui.Text(knob.Name, 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            rows.Children.Add(Ui.Columns("*,auto", name.Align(vertical: VerticalAlignment.Center).Margin(0, 0, 16, 0), control));
        }
        var reset = Ui.Button("Reset", () =>
        {
            // Back to where the file starts every knob.
            values.Clear();
            web.SetVariables(PrototypeTweaks.Variables(knobs, values));
            flyout.Hide();
        }).Tip("Back to the prototype's own values").Id("prototype-tweaks-reset");
        reset.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Ui.Column(14, Ui.BodyStrong("Tweaks"), rows,
            Ui.Text("The page changes as you move them. Where you leave them is saved with the prototype, and your agent reads it.", 12, null, Ui.TextTertiary, wrap: true),
            reset).Width(340).Id("prototype-tweaks-list", "Tweaks");
        flyout.Content = content;
        Cursors.Watch(content);
        flyout.Closed += (_, _) =>
        {
            tweakValues = null;
            // Only this version's knobs are kept, each at a value it allows; untouched, nothing is written.
            var kept = values.Count == 0
                ? values
                : knobs.Where(knob => values.ContainsKey(knob.Name)).ToDictionary(knob => knob.Name, knob => PrototypeTweaks.Value(knob, values), StringComparer.Ordinal);
            var same = kept.Count == saved.Count && kept.All(value => saved.TryGetValue(value.Key, out var before) && Equals(before, value.Value));
            if (!same && Model.Attempt(() => { Model.Store.SetPrototypeTweaks(prototype.Id, kept); })) Model.PrototypesChanged();
        };
        flyout.ShowAt(anchor);
    }

    /// #abc as #aabbcc: the color helpers take six digits.
    private static string SixDigits(string hex) =>
        hex.Length == 4 ? $"#{hex[1]}{hex[1]}{hex[2]}{hex[2]}{hex[3]}{hex[3]}" : hex;

    /// A, B, C when the version on screen has more than one take, and the one the user goes on with.
    private FrameworkElement? VariantButtons(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        var versions = Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>();
        var variants = versions.Where(version => version.Number == shown.Version).Select(version => version.Variant).OrderBy(variant => variant, StringComparer.Ordinal).ToList();
        if (variants.Count < 2) return null;
        var buttons = Segments("prototype-variant", "Variant", variants.Select(variant => new Segment(
            $"prototype-variant-{variant}", $"Variant {variant}" + (prototype.Variant == variant && shown.Version == prototype.Version ? ", picked" : ""),
            $"Variant {variant}", Ui.Text(variant, 13, null, variant == shown.Variant ? Ui.TextPrimary : Ui.TextSecondary), variant == shown.Variant, () =>
            {
                if (Model.OpenPrototype is not { } open) return;
                _ = prototypeWeb!.Show(open, shown.Version, variant);
                prototypeCodeFile = null;
                RedrawPrototype();
            })));
        // Picking is about the newest version: that is the one the agent goes on from.
        if (shown.Version != prototype.Version) return buttons;
        var picked = prototype.Variant == shown.Variant;
        var pick = new ToggleButton { Content = Ui.Text(picked ? $"{shown.Variant} picked" : $"Pick {shown.Variant}", 12), IsChecked = picked, Padding = new Thickness(8, 4, 8, 5) };
        pick.Click += (_, _) =>
        {
            if (Model.Attempt(() => { Model.Store.PickPrototypeVariant(prototype.Id, picked ? "" : shown.Variant); })) Model.PrototypesChanged();
        };
        pick.Tip(picked ? "Your agent goes on from this variant. Click to pick none." : "Go on with this variant: your agent reads which one you picked")
            .Id("prototype-variant-pick", picked ? $"Variant {shown.Variant} is picked" : $"Pick variant {shown.Variant}");
        return Ui.Row(6, buttons, pick);
    }
}
