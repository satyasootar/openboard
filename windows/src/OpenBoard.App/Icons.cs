using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// Draws the app's line icons (<see cref="LineIcon"/>, outlined in Core): the sidebar's and the
/// Work Items view switcher's. One weight at every size: a smaller icon is a smaller outline with
/// the same 1.5 px stroke.
/// </summary>
internal static class Icons
{
    public static Microsoft.UI.Xaml.Shapes.Path Of(LineIcon icon, Brush brush, double size = LineIcons.Grid)
    {
        var scale = size / LineIcons.Grid;
        var geometry = new PathGeometry();
        PathFigure? stroke = null;
        foreach (var step in icon.Steps())
        {
            var point = new Windows.Foundation.Point(step.X * scale, step.Y * scale);
            switch (step.Kind)
            {
                case 'M':
                    stroke = new PathFigure { StartPoint = point, IsClosed = false };
                    geometry.Figures.Add(stroke);
                    break;
                case 'L':
                    stroke?.Segments.Add(new LineSegment { Point = point });
                    break;
                case 'A':
                    stroke?.Segments.Add(new ArcSegment
                    {
                        Point = point,
                        Size = new Windows.Foundation.Size(step.Radius * scale, step.Radius * scale),
                        IsLargeArc = step.Large,
                        SweepDirection = step.Clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                    });
                    break;
                case 'Z':
                    if (stroke is not null) stroke.IsClosed = true;
                    break;
            }
        }
        return new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = brush,
            StrokeThickness = LineIcons.Stroke,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
