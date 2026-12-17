using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Nail.Interop;
using Nail.Services;
using DrawingPoint = System.Drawing.Point;
using DrawingPointF = System.Drawing.PointF;
using PointF = System.Drawing.PointF;
using DrawingRectangle = System.Drawing.Rectangle;
using MediaColor = System.Windows.Media.Color;

namespace Nail.UI
{
    public partial class DeformEditorWindow : Window
    {
        private static readonly Brush NormalHandleFill = CreateBrush(0xE6, 0x1C, 0x21, 0x27);
        private static readonly Brush SelectedHandleFill = CreateBrush(0xFF, 0xEA, 0xC8, 0x8C);
        private static readonly Brush HandleStroke = CreateBrush(0xFF, 0xF2, 0xD8, 0xA9);
        private static readonly Brush LineBrush = CreateBrush(0xCC, 0xE2, 0xC4, 0x8A);
        private static readonly Brush BoundaryLineBrush = CreateBrush(0xFF, 0xEA, 0xC8, 0x8C);

        private readonly DeformSession _session;
        private DrawingRectangle _virtualScreen = DrawingRectangle.Empty;
        private Matrix _deviceToDip = Matrix.Identity;
        private IntPtr _hwnd;
        private IntPtr _keyboardHook;
        private NativeMethods.LowLevelKeyboardProc? _keyboardHookProc;
        private bool _completed;
        private bool _dragging;
        private int _dragIndex = -1;

        public event Action? Confirmed;
        public event Action? Cancelled;

        public DeformEditorWindow(DeformSession session, Cursor toolCursor)
        {
            InitializeComponent();
            _session = session;
            Cursor = toolCursor;
            DrawSurface.Cursor = toolCursor;
            _session.Terminated += OnSessionTerminated;
            StatusText.Text = "拖动网格控制点扭曲画面；Enter 确认，Esc / 右键取消";
        }

        private static Brush CreateBrush(byte alpha, byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(MediaColor.FromArgb(alpha, red, green, blue));
            brush.Freeze();
            return brush;
        }

        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            UpdateVirtualScreenBounds();
            ApplyNativeBounds();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateVirtualScreenBounds();
            ApplyNativeBounds();
            BuildVisuals();
            Activate();
            Focus();
            Keyboard.Focus(this);
            InstallKeyboardHook();
        }

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            ApplyNativeBounds();
            BuildVisuals();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _session.Terminated -= OnSessionTerminated;
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }

            _keyboardHookProc = null;
            if (!_completed)
            {
                _completed = true;
                Cancelled?.Invoke();
            }
        }

        private void UpdateVirtualScreenBounds()
        {
            _virtualScreen = new DrawingRectangle(
                NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        }

        private void ApplyNativeBounds()
        {
            if (_hwnd == IntPtr.Zero || _virtualScreen.Width <= 0 || _virtualScreen.Height <= 0)
            {
                return;
            }

            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                _virtualScreen.Left,
                _virtualScreen.Top,
                _virtualScreen.Width,
                _virtualScreen.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        private void BuildVisuals()
        {
            if (_virtualScreen.Width <= 0 || _virtualScreen.Height <= 0)
            {
                return;
            }

            PresentationSource? source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null)
            {
                return;
            }

            _deviceToDip = source.CompositionTarget.TransformFromDevice;
            UpdateVisuals();
        }

        private void UpdateVisuals()
        {
            GridLayer.Children.Clear();
            PointF[] points = _session.GetScreenControlPoints();
            int columns = MeshWarpGeometry.Columns;
            int rows = MeshWarpGeometry.Rows;

            var dips = new Point[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                dips[i] = ToDip(points[i].X, points[i].Y);
            }

            for (int row = 0; row < rows; row++)
            {
                var line = new Polyline
                {
                    Stroke = row == 0 || row == rows - 1 ? BoundaryLineBrush : LineBrush,
                    StrokeThickness = row == 0 || row == rows - 1 ? 1.9 : 1.2,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false,
                };
                for (int column = 0; column < columns; column++)
                {
                    line.Points.Add(dips[row * columns + column]);
                }

                GridLayer.Children.Add(line);
            }

            for (int column = 0; column < columns; column++)
            {
                var line = new Polyline
                {
                    Stroke = column == 0 || column == columns - 1 ? BoundaryLineBrush : LineBrush,
                    StrokeThickness = column == 0 || column == columns - 1 ? 1.9 : 1.2,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false,
                };
                for (int row = 0; row < rows; row++)
                {
                    line.Points.Add(dips[row * columns + column]);
                }

                GridLayer.Children.Add(line);
            }

            const double outerSize = 15.0;
            const double innerSize = 9.0;
            for (int i = 0; i < dips.Length; i++)
            {
                var outer = new Ellipse
                {
                    Width = outerSize,
                    Height = outerSize,
                    Fill = i == _dragIndex ? SelectedHandleFill : NormalHandleFill,
                    Stroke = HandleStroke,
                    StrokeThickness = 1.7,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(outer, dips[i].X - outerSize / 2.0);
                Canvas.SetTop(outer, dips[i].Y - outerSize / 2.0);
                GridLayer.Children.Add(outer);

                var inner = new Ellipse
                {
                    Width = innerSize,
                    Height = innerSize,
                    Fill = i == _dragIndex ? NormalHandleFill : SelectedHandleFill,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(inner, dips[i].X - innerSize / 2.0);
                Canvas.SetTop(inner, dips[i].Y - innerSize / 2.0);
                GridLayer.Children.Add(inner);
            }

            ToolbarInfo.Text = $"{columns}×{rows} 网格";
        }

        private Point ToDip(double screenX, double screenY)
        {
            return _deviceToDip.Transform(new Point(
                screenX - _virtualScreen.Left,
                screenY - _virtualScreen.Top));
        }

        private Point? GetCursorDip()
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return null;
            }

            return ToDip(point.X, point.Y);
        }

        private int FindHandleAt(Point dipCursor)
        {
            PointF[] screenPoints = _session.GetScreenControlPoints();
            int best = -1;
            double bestDistance = 12.0 * 12.0;
            for (int i = 0; i < screenPoints.Length; i++)
            {
                Point p = ToDip(screenPoints[i].X, screenPoints[i].Y);
                double dx = p.X - dipCursor.X;
                double dy = p.Y - dipCursor.Y;
                double distance = dx * dx + dy * dy;
                if (distance <= bestDistance)
                {
                    bestDistance = distance;
                    best = i;
                }
            }

            return best;
        }

        private void DrawSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_completed || _dragging || _session.IsDisposed)
            {
                return;
            }

            Point? cursor = GetCursorDip();
            if (cursor == null)
            {
                return;
            }

            int index = FindHandleAt(cursor.Value);
            if (index < 0)
            {
                return;
            }

            _dragIndex = index;
            _dragging = true;
            DrawSurface.CaptureMouse();
            UpdateVisuals();
        }

        private void DrawSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _dragIndex < 0 || _completed)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return;
            }

            int x = Math.Max(_virtualScreen.Left, Math.Min(_virtualScreen.Right - 1, point.X));
            int y = Math.Max(_virtualScreen.Top, Math.Min(_virtualScreen.Bottom - 1, point.Y));
            _session.SetControlPointFromScreen(_dragIndex, new DrawingPointF(x, y));
            UpdateVisuals();
            e.Handled = true;
        }

        private void DrawSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!_dragging)
            {
                return;
            }

            _dragging = false;
            _dragIndex = -1;
            if (DrawSurface.IsMouseCaptured)
            {
                DrawSurface.ReleaseMouseCapture();
            }

            UpdateVisuals();
        }

        private void DrawSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelEdit();
        }

        private void DrawSurface_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                _dragIndex = -1;
                UpdateVisuals();
            }
        }

        private void ResetButton_Click(object sender, RoutedEventArgs e)
        {
            if (_completed || _dragging || _session.IsDisposed)
            {
                return;
            }

            _session.ResetControlPoints();
            UpdateVisuals();
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            Confirm();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelEdit();
        }

        private void Confirm()
        {
            if (_completed || _dragging)
            {
                return;
            }

            if (_session.IsDisposed)
            {
                StatusText.Text = "目标窗口已经不可用。";
                return;
            }

            _completed = true;
            Confirmed?.Invoke();
            Close();
        }

        private void CancelEdit()
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            Cancelled?.Invoke();
            Close();
        }

        private void OnSessionTerminated()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_completed)
                {
                    _completed = true;
                }

                Close();
            }));
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelEdit();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Confirm();
            }
        }

        private void InstallKeyboardHook()
        {
            if (_keyboardHook != IntPtr.Zero)
            {
                return;
            }

            _keyboardHookProc = KeyboardHookProc;
            IntPtr module = NativeMethods.GetModuleHandle(null);
            _keyboardHook = NativeMethods.SetWindowsHookEx(
                NativeMethods.WH_KEYBOARD_LL,
                _keyboardHookProc,
                module,
                0);
        }

        private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0
                && (wParam.ToInt32() == NativeMethods.WM_KEYDOWN || wParam.ToInt32() == NativeMethods.WM_SYSKEYDOWN)
                && _hwnd != IntPtr.Zero
                && NativeMethods.GetForegroundWindow() == _hwnd)
            {
                NativeMethods.KBDLLHOOKSTRUCT info =
                    Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == 0x1B || info.vkCode == 0x0D)
                {
                    bool confirm = info.vkCode == 0x0D;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_completed || !IsVisible)
                        {
                            return;
                        }

                        if (confirm)
                        {
                            Confirm();
                        }
                        else
                        {
                            CancelEdit();
                        }
                    }));
                    return new IntPtr(1);
                }
            }

            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
    }
}
