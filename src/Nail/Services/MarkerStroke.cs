using System.Collections.Generic;
using System.Windows.Media;
using DrawingPoint = System.Drawing.Point;

namespace Nail.Services
{
    /// <summary>
    /// A highlighter stroke. Points are physical pixels relative to the top-left
    /// of the target window's DWM extended frame; Thickness is in WPF DIPs.
    /// </summary>
    public sealed class MarkerStroke
    {
        public MarkerStroke(IReadOnlyList<DrawingPoint> points, Color color, double thickness)
        {
            Points = points;
            Color = color;
            Thickness = thickness;
        }

        public IReadOnlyList<DrawingPoint> Points { get; }
        public Color Color { get; }
        public double Thickness { get; }
    }
}
