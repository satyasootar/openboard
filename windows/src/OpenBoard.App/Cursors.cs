using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace OpenBoard.App;

/// <summary>
/// The hand pointer over what does something on a click. Plain elements with a click handler
/// (cards, rows) call <see cref="Hand"/> where they are built; buttons and the other clickable
/// controls get it from <see cref="Watch"/>, once for everything under a root, so no button has to ask.
/// Text fields keep their I-beam and the resize grips their arrows: they set their own.
/// </summary>
internal static class Cursors
{
    // WinUI lets only a subclass set an element's cursor (`ProtectedCursor`), so the one setter is reached by reflection.
    private static readonly PropertyInfo? Property =
        typeof(UIElement).GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);
    private static InputCursor? hand;

    public static T Hand<T>(this T element) where T : UIElement
    {
        Property?.SetValue(element, hand ??= InputSystemCursor.Create(InputSystemCursorShape.Hand));
        return element;
    }

    /// <summary>
    /// Gives the hand to each button, menu button, checkbox, switch, and picker under `root` as the
    /// pointer first moves onto it. A flyout or dialog is its own root: its content isn't under the window's.
    /// </summary>
    public static void Watch(UIElement root)
    {
        object? last = null;
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            // Moving inside one element asks nothing new.
            if (ReferenceEquals(e.OriginalSource, last)) return;
            last = e.OriginalSource;
            for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                // Scroll bar arrows and a slider's track are RepeatButtons: not what "clickable" means here.
                if (current is RepeatButton) return;
                if (current is ButtonBase or ToggleSwitch or ComboBox or NavigationViewItem)
                {
                    ((UIElement)current).Hand();
                    return;
                }
                if (ReferenceEquals(current, root)) return;
            }
        }), true);
    }
}
