using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Nail.Interop;
using Nail.Services;

namespace Nail.UI
{
    /// <summary>
    /// A topmost, no-activate window with a polygon region that draws one
    /// cropped piece of a live mirrored window.
    /// </summary>
    internal sealed class ScissorsPieceWindow : Form
    {
        private const int WmNcHitTest = 0x0084;
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;
        private const int CsDblClks = 0x0008;

        private readonly LiveWindowSurface _surface;
        private readonly CutPiece _piece;
        private readonly SourceInputRelay _input;
        private readonly Rectangle _clipBounds;
        private readonly PointF[] _shapePoints;
        private readonly int _frameOffsetX;
        private readonly int _frameOffsetY;
        private readonly int _margin;
        private bool _moving;
        private Point _dragStartCursor;
        private Point _dragStartLocation;

        public ScissorsPieceWindow(
            LiveWindowSurface surface,
            CutPiece piece,
            Rectangle sourceBounds,
            int margin)
        {
            _surface = surface;
            _piece = piece;
            _margin = margin;

            int offsetX = (int)Math.Round(piece.Offset.X);
            int offsetY = (int)Math.Round(piece.Offset.Y);
            int frameX = margin + offsetX;
            int frameY = margin + offsetY;
            _frameOffsetX = frameX;
            _frameOffsetY = frameY;
            _input = new SourceInputRelay(surface, frameX, frameY);

            var points = new PointF[piece.Points.Length];
            float minX = float.MaxValue;
            float minY = float.MaxValue;
            float maxX = float.MinValue;
            float maxY = float.MinValue;
            for (int i = 0; i < piece.Points.Length; i++)
            {
                float x = piece.Points[i].X + offsetX + margin;
                float y = piece.Points[i].Y + offsetY + margin;
                points[i] = new PointF(x, y);
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
            _shapePoints = points;

            _clipBounds = Rectangle.FromLTRB(
                (int)Math.Floor(minX) - 1,
                (int)Math.Floor(minY) - 1,
                (int)Math.Ceiling(maxX) + 1,
                (int)Math.Ceiling(maxY) + 1);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            BackColor = Color.Black;
            Location = new Point(sourceBounds.Left - margin, sourceBounds.Top - margin);
            Size = new Size(surface.CaptureWidth + margin * 2, surface.CaptureHeight + margin * 2);
            Text = "钉子碎块";

            SetStyle(
                ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer,
                true);
            DoubleBuffered = true;

            using (var path = new GraphicsPath())
            {
                path.AddPolygon(points);
                Region = new Region(path);
            }
        }

        protected override bool ShowWithoutActivation => true;

        public int FrameOffsetX => _frameOffsetX;
        public int FrameOffsetY => _frameOffsetY;

        public bool ContainsScreenPoint(Point screenPoint)
        {
            if (!Visible || !Bounds.Contains(screenPoint) || _shapePoints.Length < 3)
            {
                return false;
            }

            Point localPoint = PointToClient(screenPoint);
            bool inside = false;
            int previous = _shapePoints.Length - 1;
            for (int i = 0; i < _shapePoints.Length; i++)
            {
                PointF a = _shapePoints[previous];
                PointF b = _shapePoints[i];
                if (((a.Y > localPoint.Y) != (b.Y > localPoint.Y))
                    && (localPoint.X < (b.X - a.X) * (localPoint.Y - a.Y) / (b.Y - a.Y) + a.X))
                {
                    inside = !inside;
                }

                previous = i;
            }

            return inside;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
                parameters.ClassStyle |= CsDblClks;
                return parameters;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Black);
            e.Graphics.SetClip(_clipBounds);
            _surface.DrawFrame(e.Graphics, _margin + (int)Math.Round(_piece.Offset.X), _margin + (int)Math.Round(_piece.Offset.Y));
        }

        protected override void WndProc(ref Message m)
        {
            uint msg = unchecked((uint)m.Msg);
            if (msg == WmMouseActivate)
            {
                m.Result = new IntPtr(MaNoActivate);
                return;
            }

            if (msg == NativeMethods.WM_LBUTTONDOWN)
            {
                if ((Control.ModifierKeys & Keys.Control) == Keys.Control)
                {
                    BeginMove();
                }
                else if (_input.HandleMouse(msg, m.WParam, m.LParam))
                {
                    NativeMethods.SetCapture(Handle);
                }

                m.Result = IntPtr.Zero;
                return;
            }

            if (msg == NativeMethods.WM_MOUSEMOVE)
            {
                if (_moving)
                {
                    UpdateMove();
                }
                else
                {
                    _input.HandleMouse(msg, m.WParam, m.LParam);
                }

                m.Result = IntPtr.Zero;
                return;
            }

            if (msg == NativeMethods.WM_LBUTTONUP
                || msg == NativeMethods.WM_RBUTTONUP
                || msg == NativeMethods.WM_MBUTTONUP)
            {
                if (msg == NativeMethods.WM_LBUTTONUP && _moving)
                {
                    EndMove();
                }
                else
                {
                    _input.HandleMouse(msg, m.WParam, m.LParam);
                }

                if (!_input.IsDragging && !_moving)
                {
                    NativeMethods.ReleaseCapture();
                }

                m.Result = IntPtr.Zero;
                return;
            }

            if (msg == NativeMethods.WM_LBUTTONDBLCLK
                || msg == NativeMethods.WM_RBUTTONDOWN
                || msg == NativeMethods.WM_RBUTTONDBLCLK
                || msg == NativeMethods.WM_MBUTTONDOWN)
            {
                if (_input.HandleMouse(msg, m.WParam, m.LParam))
                {
                    NativeMethods.SetCapture(Handle);
                }

                m.Result = IntPtr.Zero;
                return;
            }

            if (msg == NativeMethods.WM_MOUSEWHEEL)
            {
                _input.HandleMouse(msg, m.WParam, m.LParam);
                m.Result = IntPtr.Zero;
                return;
            }

            if (msg == 0x0008) // WM_KILLFOCUS
            {
                // Not focused; kept for completeness.
            }

            base.WndProc(ref m);
        }

        public void RefreshFrame()
        {
            Invalidate();
        }

        private void BeginMove()
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT cursor))
            {
                return;
            }

            _dragStartCursor = new Point(cursor.X, cursor.Y);
            _dragStartLocation = Location;
            _moving = true;
            NativeMethods.SetCapture(Handle);
        }

        private void UpdateMove()
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT cursor))
            {
                return;
            }

            int x = _dragStartLocation.X + (cursor.X - _dragStartCursor.X);
            int y = _dragStartLocation.Y + (cursor.Y - _dragStartCursor.Y);
            NativeMethods.SetWindowPos(
                Handle,
                IntPtr.Zero,
                x,
                y,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private void EndMove()
        {
            _moving = false;
            NativeMethods.ReleaseCapture();
        }
    }
}
