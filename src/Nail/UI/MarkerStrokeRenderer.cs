using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Nail.Services;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;

namespace Nail.UI
{
    internal static class MarkerStrokeRenderer
    {
        public static void Render(
            Canvas canvas,
            MarkerStroke stroke,
            DrawingRectangle virtualScreen,
            Matrix deviceToDip)
        {
            if (stroke.Points.Count == 0)
            {
                return;
            }

            Brush brush = new SolidColorBrush(stroke.Color);
            brush.Freeze();
            double thickness = Math.Max(1.0, stroke.Thickness);

            if (stroke.Points.Count == 1)
            {
                Point centre = ToOverlay(stroke.Points[0], virtualScreen, deviceToDip);
                var dot = new Ellipse
                {
                    Width = thickness,
                    Height = thickness,
                    Fill = brush,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(dot, centre.X - thickness / 2.0);
                Canvas.SetTop(dot, centre.Y - thickness / 2.0);
                canvas.Children.Add(dot);
                return;
            }

            var polyline = new Polyline
            {
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };

            foreach (DrawingPoint point in stroke.Points)
            {
                polyline.Points.Add(ToOverlay(point, virtualScreen, deviceToDip));
            }

            canvas.Children.Add(polyline);
        }

        private static Point ToOverlay(DrawingPoint point, DrawingRectangle virtualScreen, Matrix deviceToDip)
        {
            return deviceToDip.Transform(new Point(
                point.X - virtualScreen.Left,
                point.Y - virtualScreen.Top));
        }
    }
}
