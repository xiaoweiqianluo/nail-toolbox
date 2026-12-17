using System;
using System.Drawing;
using Nail.Interop;

namespace Nail.Services
{
    /// <summary>
    /// Forwards mouse messages from a mirrored piece back to the source window.
    /// Keyboard input is routed to the source by activating it on mouse down.
    /// </summary>
    internal sealed class SourceInputRelay
    {
        private readonly LiveWindowSurface _surface;
        private readonly int _frameOffsetX;
        private readonly int _frameOffsetY;
        private IntPtr _capturedTarget;
        private uint _capturedButtonUp;

        public SourceInputRelay(LiveWindowSurface surface, int frameOffsetX, int frameOffsetY)
        {
            _surface = surface;
            _frameOffsetX = frameOffsetX;
            _frameOffsetY = frameOffsetY;
        }

        public bool IsDragging => _capturedTarget != IntPtr.Zero;

        public bool HandleMouse(uint msg, IntPtr wParam, IntPtr lParam)
        {
            int x = unchecked((short)((long)lParam & 0xFFFF));
            int y = unchecked((short)(((long)lParam >> 16) & 0xFFFF));
            var content = new Point(x - _frameOffsetX, y - _frameOffsetY);

            switch (msg)
            {
                case NativeMethods.WM_MOUSEMOVE:
                    if (_capturedTarget != IntPtr.Zero)
                    {
                        ForwardMessage(_capturedTarget, content, wParam, msg);
                        return true;
                    }

                    if (!IsInsideFrame(content))
                    {
                        return false;
                    }

                    ResolvedTarget? hover = Resolve(content);
                    if (hover.HasValue)
                    {
                        ForwardMessage(hover.Value.Window, content, wParam, msg);
                        return true;
                    }

                    return false;

                case NativeMethods.WM_LBUTTONDOWN:
                case NativeMethods.WM_LBUTTONDBLCLK:
                case NativeMethods.WM_RBUTTONDOWN:
                case NativeMethods.WM_RBUTTONDBLCLK:
                case NativeMethods.WM_MBUTTONDOWN:
                    if (!IsInsideFrame(content))
                    {
                        return false;
                    }

                    ResolvedTarget? down = Resolve(content);
                    if (!down.HasValue)
                    {
                        return false;
                    }

                    _surface.FocusWindow(down.Value.Window);
                    _capturedTarget = down.Value.Window;
                    _capturedButtonUp = ButtonUpFor(msg);
                    ForwardMessage(_capturedTarget, content, wParam, msg);
                    return true;

                case NativeMethods.WM_LBUTTONUP:
                case NativeMethods.WM_RBUTTONUP:
                case NativeMethods.WM_MBUTTONUP:
                    if (_capturedTarget != IntPtr.Zero)
                    {
                        ForwardMessage(_capturedTarget, content, wParam, msg);
                        if (msg == _capturedButtonUp)
                        {
                            _capturedTarget = IntPtr.Zero;
                        }

                        return true;
                    }

                    return false;

                case NativeMethods.WM_MOUSEWHEEL:
                    if (!IsInsideFrame(content))
                    {
                        return false;
                    }

                    ResolvedTarget? wheel = Resolve(content);
                    if (wheel.HasValue)
                    {
                        Point sourcePoint = SourceScreenPoint(content);
                        IntPtr wheelParam = MakeLParam(sourcePoint.X, sourcePoint.Y);
                        NativeMethods.SendMessage(wheel.Value.Window, msg, wParam, wheelParam);
                        return true;
                    }

                    return false;

                default:
                    return false;
            }
        }

        private static uint ButtonUpFor(uint down)
        {
            return down switch
            {
                NativeMethods.WM_LBUTTONDOWN or NativeMethods.WM_LBUTTONDBLCLK => NativeMethods.WM_LBUTTONUP,
                NativeMethods.WM_RBUTTONDOWN or NativeMethods.WM_RBUTTONDBLCLK => NativeMethods.WM_RBUTTONUP,
                NativeMethods.WM_MBUTTONDOWN => NativeMethods.WM_MBUTTONUP,
                _ => 0,
            };
        }

        private bool IsInsideFrame(Point content)
        {
            return content.X >= 0
                && content.Y >= 0
                && content.X < _surface.CaptureWidth
                && content.Y < _surface.CaptureHeight;
        }

        private Point SourceScreenPoint(Point content)
        {
            return new Point(_surface.Bounds.Left + content.X, _surface.Bounds.Top + content.Y);
        }

        private ResolvedTarget? Resolve(Point content)
        {
            Point sourceScreen = SourceScreenPoint(content);
            int clientX = sourceScreen.X - _surface.ClientOrigin.X;
            int clientY = sourceScreen.Y - _surface.ClientOrigin.Y;
            if (clientX < 0
                || clientY < 0
                || clientX >= _surface.ClientSize.Width
                || clientY >= _surface.ClientSize.Height)
            {
                return null;
            }

            IntPtr window = _surface.SourceHandle;
            while (true)
            {
                var parentPoint = new NativeMethods.POINT { X = sourceScreen.X, Y = sourceScreen.Y };
                NativeMethods.ScreenToClient(window, ref parentPoint);
                IntPtr child = NativeMethods.RealChildWindowFromPoint(window, parentPoint);
                if (child == IntPtr.Zero || child == window)
                {
                    break;
                }

                window = child;
            }

            return new ResolvedTarget(window);
        }

        private void ForwardMessage(IntPtr window, Point content, IntPtr wParam, uint msg)
        {
            Point sourceScreen = SourceScreenPoint(content);
            var screenPoint = new NativeMethods.POINT { X = sourceScreen.X, Y = sourceScreen.Y };
            NativeMethods.ScreenToClient(window, ref screenPoint);
            NativeMethods.SendMessage(
                window,
                msg,
                wParam,
                MakeLParam(screenPoint.X, screenPoint.Y));
        }

        private static IntPtr MakeLParam(int x, int y)
        {
            int packed = unchecked((y << 16) | (x & 0xFFFF));
            return new IntPtr(packed);
        }

        private readonly struct ResolvedTarget
        {
            public ResolvedTarget(IntPtr window)
            {
                Window = window;
            }

            public IntPtr Window { get; }
        }
    }
}
