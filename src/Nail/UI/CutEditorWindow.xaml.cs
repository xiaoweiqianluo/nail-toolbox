using System;
using System.Collections.Generic;
using System.Linq;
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
using DrawingRectangle = System.Drawing.Rectangle;
using Vector2 = System.Numerics.Vector2;

namespace Nail.UI
{
    public partial class CutEditorWindow : Window
    {
        private readonly WindowTarget _target;
        private readonly DrawingRectangle _targetScreenBounds;
        private readonly List<CutLine> _lines = new List<CutLine>();
        private readonly float _separation;
        private DrawingRectangle _virtualScreen = DrawingRectangle.Empty;
        private DrawingRectangle _visibleTarget = DrawingRectangle.Empty;
        private Matrix _deviceToDip = Matrix.Identity;
        private IntPtr _hwnd;
        private IntPtr _keyboardHook;
        private NativeMethods.LowLevelKeyboardProc? _keyboardHookProc;
        private bool _completed;
        private bool _drawing;
        private DrawingPoint _drawStart;
        private Line? _previewLine;
        private int _piecesCount = 1;

        public event Action<IReadOnlyList<CutLine>>? Confirmed;
        public event Action? Cancelled;

        public CutEditorWindow(WindowTarget target, Cursor toolCursor)
        {
            InitializeComponent();
            _target = target;
            _targetScreenBounds = target.Bounds;
            Cursor = toolCursor;
            DrawSurface.Cursor = toolCursor;

            uint dpi = NativeMethods.GetDpiForWindow(target.Handle);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            _separation = (float)(10.0 * scale);

            UndoButton.IsEnabled = false;
            ConfirmButton.IsEnabled = false;
            ToolbarInfo.Text = "拖动画线";
            StatusText.Text = "在窗口上拖动画线；Shift 吸附 45°；Enter 确认，Backspace 撤销，Esc 取消";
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
            InstallEscapeHook();
        }

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            ApplyNativeBounds();
            BuildVisuals();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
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
            Point total = _deviceToDip.Transform(new Point(_virtualScreen.Width, _virtualScreen.Height));
            _visibleTarget = DrawingRectangle.Intersect(_targetScreenBounds, _virtualScreen);
            DimLayer.Children.Clear();

            if (_visibleTarget.Width > 0 && _visibleTarget.Height > 0)
            {
                Point topLeft = PhysicalToOverlay(_visibleTarget.Left, _visibleTarget.Top);
                Point bottomRight = PhysicalToOverlay(_visibleTarget.Right, _visibleTarget.Bottom);
                var dim = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
                dim.Freeze();

                AddDim(0, 0, total.X, topLeft.Y, dim);
                AddDim(0, bottomRight.Y, total.X, total.Y - bottomRight.Y, dim);
                AddDim(0, topLeft.Y, topLeft.X, bottomRight.Y - topLeft.Y, dim);
                AddDim(bottomRight.X, topLeft.Y, total.X - bottomRight.X, bottomRight.Y - topLeft.Y, dim);

                Canvas.SetLeft(TargetBorder, topLeft.X);
                Canvas.SetTop(TargetBorder, topLeft.Y);
                TargetBorder.Width = Math.Max(1, bottomRight.X - topLeft.X);
                TargetBorder.Height = Math.Max(1, bottomRight.Y - topLeft.Y);
                TargetBorder.Visibility = Visibility.Visible;
            }
            else
            {
                TargetBorder.Visibility = Visibility.Collapsed;
                var dim = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
                dim.Freeze();
                AddDim(0, 0, total.X, total.Y, dim);
            }

            RefreshLines();
        }

        private void AddDim(double left, double top, double width, double height, Brush brush)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var rectangle = new System.Windows.Shapes.Rectangle
            {
                Width = width,
                Height = height,
                Fill = brush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(rectangle, left);
            Canvas.SetTop(rectangle, top);
            DimLayer.Children.Add(rectangle);
        }

        private Point PhysicalToOverlay(double screenX, double screenY)
        {
            return _deviceToDip.Transform(new Point(
                screenX - _virtualScreen.Left,
                screenY - _virtualScreen.Top));
        }

        private void RefreshLines()
        {
            LineLayer.Children.Clear();
            _previewLine = null;
            foreach (CutLine line in _lines)
            {
                AddLineElement(line, Color.FromRgb(234, 200, 140), false);
            }

            UndoButton.IsEnabled = _lines.Count > 0;
            ConfirmButton.IsEnabled = _piecesCount > 1 && _lines.Count > 0;
            ToolbarInfo.Text = _lines.Count == 0
                ? "拖动画线"
                : $"{_lines.Count} 条线 · {_piecesCount} 块";
        }

        private void AddLineElement(CutLine localLine, Color color, bool preview)
        {
            if (!PolygonCutter.ClipLineToRect(
                    localLine,
                    _targetScreenBounds.Width,
                    _targetScreenBounds.Height,
                    out Vector2 localStart,
                    out Vector2 localEnd))
            {
                return;
            }

            Point start = PhysicalToOverlay(_targetScreenBounds.Left + localStart.X, _targetScreenBounds.Top + localStart.Y);
            Point end = PhysicalToOverlay(_targetScreenBounds.Left + localEnd.X, _targetScreenBounds.Top + localEnd.Y);
            var shape = new Line
            {
                X1 = start.X,
                Y1 = start.Y,
                X2 = end.X,
                Y2 = end.Y,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 2,
            };
            if (preview)
            {
                shape.StrokeDashArray = new DoubleCollection(new double[] { 4, 3 });
                _previewLine = shape;
            }

            LineLayer.Children.Add(shape);
        }

        private void DrawSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_completed || _visibleTarget.Width <= 0 || _visibleTarget.Height <= 0)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return;
            }

            var screenPoint = new DrawingPoint(point.X, point.Y);
            if (!_visibleTarget.Contains(screenPoint))
            {
                return;
            }

            _drawing = true;
            _drawStart = screenPoint;
            DrawSurface.CaptureMouse();
            UpdatePreview(_drawStart, _drawStart);
            StatusText.Text = "移动鼠标确定裁切线";
        }

        private void DrawSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_drawing)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return;
            }

            UpdatePreview(_drawStart, new DrawingPoint(point.X, point.Y));
        }

        private void DrawSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!_drawing)
            {
                return;
            }

            NativeMethods.GetCursorPos(out NativeMethods.POINT point);
            _drawing = false;
            DrawSurface.ReleaseMouseCapture();
            TryCommitLine(_drawStart, new DrawingPoint(point.X, point.Y));
        }

        private void DrawSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelEdit();
        }

        private void UpdatePreview(DrawingPoint start, DrawingPoint current)
        {
            if (_previewLine != null)
            {
                LineLayer.Children.Remove(_previewLine);
                _previewLine = null;
            }

            DrawingPoint snapped = ApplySnap(start, current);
            CutLine localLine = ToLocalLine(start, snapped);
            AddLineElement(localLine, Color.FromRgb(243, 239, 229), true);
        }

        private DrawingPoint ApplySnap(DrawingPoint start, DrawingPoint current)
        {
            double dx = current.X - start.X;
            double dy = current.Y - start.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.01)
            {
                return current;
            }

            double angle = Math.Atan2(dy, dx);
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (shift)
            {
                double step = Math.PI / 4;
                angle = Math.Round(angle / step) * step;
            }
            else
            {
                double step = Math.PI / 2;
                double snapped = Math.Round(angle / step) * step;
                if (Math.Abs(angle - snapped) <= 0.035)
                {
                    angle = snapped;
                }
            }

            return new DrawingPoint(
                start.X + (int)Math.Round(Math.Cos(angle) * length),
                start.Y + (int)Math.Round(Math.Sin(angle) * length));
        }

        private CutLine ToLocalLine(DrawingPoint start, DrawingPoint end)
        {
            return new CutLine(
                new Vector2(start.X - _targetScreenBounds.Left, start.Y - _targetScreenBounds.Top),
                new Vector2(end.X - _targetScreenBounds.Left, end.Y - _targetScreenBounds.Top));
        }

        private void TryCommitLine(DrawingPoint start, DrawingPoint end)
        {
            _previewLine = null;
            // Preview elements are transient; rebuild the committed lines.
            RefreshLines();

            DrawingPoint snapped = ApplySnap(start, end);
            double length = Math.Sqrt(
                Math.Pow(snapped.X - start.X, 2) + Math.Pow(snapped.Y - start.Y, 2));
            if (length < 6)
            {
                UpdateStatus("裁切线太短，请拖动更长一些。");
                return;
            }

            CutLine candidate = ToLocalLine(start, snapped);
            var all = new List<CutLine>(_lines) { candidate };
            CutResult result = PolygonCutter.Cut(
                _targetScreenBounds.Width,
                _targetScreenBounds.Height,
                all,
                _separation);
            if (!result.Success)
            {
                UpdateStatus(result.Error ?? "这条线没有切开窗口。");
                return;
            }

            if (result.Pieces.Count <= _piecesCount)
            {
                UpdateStatus("这条线没有切到窗口内容。");
                return;
            }

            _lines.Add(candidate);
            _piecesCount = result.Pieces.Count;
            RefreshLines();
            StatusText.Text = "在窗口上拖动画线；Shift 吸附 45°；Enter 确认，Backspace 撤销，Esc 取消";
        }

        private void UpdateStatus(string message)
        {
            StatusText.Text = message;
        }

        private void Undo()
        {
            if (_completed || _lines.Count == 0)
            {
                return;
            }

            _lines.RemoveAt(_lines.Count - 1);
            CutResult result = PolygonCutter.Cut(
                _targetScreenBounds.Width,
                _targetScreenBounds.Height,
                _lines,
                _separation);
            _piecesCount = result.Success ? result.Pieces.Count : 1;
            RefreshLines();
        }

        private void Confirm()
        {
            if (_completed || _lines.Count == 0 || _piecesCount < 2)
            {
                UpdateStatus("请至少画一条能切开窗口的线。");
                return;
            }

            _completed = true;
            Confirmed?.Invoke(_lines.ToArray());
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

        private void UndoButton_Click(object sender, RoutedEventArgs e)
        {
            Undo();
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            Confirm();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelEdit();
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
            else if (e.Key == Key.Back)
            {
                e.Handled = true;
                Undo();
            }
        }

        private void InstallEscapeHook()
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
                && (wParam.ToInt32() == NativeMethods.WM_KEYDOWN || wParam.ToInt32() == NativeMethods.WM_SYSKEYDOWN))
            {
                NativeMethods.KBDLLHOOKSTRUCT info =
                    Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == 0x1B)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_completed && IsVisible)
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
