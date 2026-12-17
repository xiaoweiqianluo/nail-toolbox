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

namespace Nail.UI
{
    public partial class EraserEditorWindow : Window
    {
        private sealed class EditorStroke
        {
            public EditorStroke(int diameter)
            {
                Diameter = diameter;
            }

            public List<DrawingPoint> Points { get; } = new List<DrawingPoint>();
            public int Diameter { get; }
        }

        private readonly WindowTarget _target;
        private readonly List<EditorStroke> _strokes = new List<EditorStroke>();
        private DrawingRectangle _targetScreenBounds;
        private DrawingRectangle _virtualScreen = DrawingRectangle.Empty;
        private DrawingRectangle _visibleTarget = DrawingRectangle.Empty;
        private Matrix _deviceToDip = Matrix.Identity;
        private double _dipScale = 1.0;
        private double _dpiScale = 1.0;
        private int _brushDiameter;
        private int _brushStep;
        private int _minBrush;
        private int _maxBrush;
        private EditorStroke? _currentStroke;
        private _maskBuilder? _mask;
        private Ellipse? _brushRing;
        private IntPtr _hwnd;
        private IntPtr _keyboardHook;
        private NativeMethods.LowLevelKeyboardProc? _keyboardHookProc;
        private bool _completed;
        private bool _drawing;

        public event Action<IReadOnlyList<EraserStroke>>? Confirmed;
        public event Action? Cancelled;

        public EraserEditorWindow(WindowTarget target, Cursor toolCursor)
        {
            InitializeComponent();
            _target = target;
            _targetScreenBounds = target.Bounds;
            Cursor = toolCursor;
            DrawSurface.Cursor = toolCursor;

            uint dpi = NativeMethods.GetDpiForWindow(target.Handle);
            _dpiScale = dpi > 0 ? dpi / 96.0 : 1.0;
            _brushDiameter = (int)Math.Round(40.0 * _dpiScale);
            _brushStep = Math.Max(1, (int)Math.Round(8.0 * _dpiScale));
            _minBrush = Math.Max(4, (int)Math.Round(12.0 * _dpiScale));
            _maxBrush = Math.Max(_minBrush, (int)Math.Round(180.0 * _dpiScale));

            UndoButton.IsEnabled = false;
            ConfirmButton.IsEnabled = false;
            UpdateBrushUi();
            StatusText.Text = "按住左键拖动擦除；[ / ] 调整笔刷；Enter 确认，Backspace 撤销，Esc 取消";
        }

        private sealed class _maskBuilder
        {
            public Geometry Target { get; set; } = Geometry.Empty;
            public GeometryGroup Holes { get; } = new GeometryGroup { FillRule = FillRule.Nonzero };
            public Path? Path { get; set; }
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
            _dipScale = _deviceToDip.Transform(new Vector(1, 0)).Length;
            _visibleTarget = DrawingRectangle.Intersect(_targetScreenBounds, _virtualScreen);

            MaskLayer.Children.Clear();
            DecorLayer.Children.Clear();
            _mask = null;
            _brushRing = null;

            if (_visibleTarget.Width <= 0 || _visibleTarget.Height <= 0)
            {
                TargetBorder.Visibility = Visibility.Collapsed;
                return;
            }

            Point topLeft = PhysicalToOverlay(_visibleTarget.Left, _visibleTarget.Top);
            Point bottomRight = PhysicalToOverlay(_visibleTarget.Right, _visibleTarget.Bottom);
            Canvas.SetLeft(TargetBorder, topLeft.X);
            Canvas.SetTop(TargetBorder, topLeft.Y);
            TargetBorder.Width = Math.Max(1, bottomRight.X - topLeft.X);
            TargetBorder.Height = Math.Max(1, bottomRight.Y - topLeft.Y);
            TargetBorder.Visibility = Visibility.Visible;

            var maskBuilder = new _maskBuilder
            {
                Target = new RectangleGeometry(new Rect(topLeft, bottomRight)),
            };
            var dim = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0));
            dim.Freeze();
            var path = new Path
            {
                Fill = dim,
                IsHitTestVisible = false,
            };
            maskBuilder.Path = path;
            MaskLayer.Children.Add(path);
            _mask = maskBuilder;

            _brushRing = new Ellipse
            {
                Stroke = new SolidColorBrush(Color.FromRgb(243, 239, 229)),
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            DecorLayer.Children.Add(_brushRing);
            RefreshHoles();
            UpdateBrushRing();
        }

        private Point PhysicalToOverlay(double screenX, double screenY)
        {
            return _deviceToDip.Transform(new Point(
                screenX - _virtualScreen.Left,
                screenY - _virtualScreen.Top));
        }

        private void RefreshHoles()
        {
            if (_mask == null)
            {
                return;
            }

            _mask.Holes.Children.Clear();
            foreach (EditorStroke stroke in _strokes)
            {
                AddStrokeGeometry(stroke);
            }

            if (_currentStroke != null)
            {
                AddStrokeGeometry(_currentStroke);
            }

            ApplyMaskGeometry();
        }

        private void AddStrokeGeometry(EditorStroke stroke)
        {
            if (_mask == null)
            {
                return;
            }

            double radius = stroke.Diameter / 2.0 * _dipScale;
            foreach (DrawingPoint point in stroke.Points)
            {
                Point centre = PhysicalToOverlay(point.X, point.Y);
                _mask.Holes.Children.Add(new EllipseGeometry(centre, radius, radius));
            }
        }

        private void ApplyMaskGeometry()
        {
            if (_mask?.Path == null)
            {
                return;
            }

            _mask.Path.Data = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                _mask.Target,
                _mask.Holes);
        }

        private void DrawSurface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_completed || _drawing)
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

            _currentStroke = new EditorStroke(_brushDiameter);
            _currentStroke.Points.Add(screenPoint);
            _drawing = true;
            DrawSurface.CaptureMouse();
            if (_mask != null)
            {
                double radius = _currentStroke.Diameter / 2.0 * _dipScale;
                Point centre = PhysicalToOverlay(screenPoint.X, screenPoint.Y);
                _mask.Holes.Children.Add(new EllipseGeometry(centre, radius, radius));
                ApplyMaskGeometry();
            }

            UpdateBrushRing(screenPoint);
        }

        private void DrawSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return;
            }

            var screenPoint = new DrawingPoint(point.X, point.Y);
            UpdateBrushRing(screenPoint);
            if (!_drawing || _currentStroke == null || _completed)
            {
                return;
            }

            if (!_visibleTarget.Contains(screenPoint))
            {
                return;
            }

            DrawingPoint last = _currentStroke.Points[_currentStroke.Points.Count - 1];
            double distance = Math.Sqrt(
                Math.Pow(screenPoint.X - last.X, 2) + Math.Pow(screenPoint.Y - last.Y, 2));
            int step = Math.Max(2, (int)Math.Round(_currentStroke.Diameter * 0.28));
            if (distance < step)
            {
                return;
            }

            int count = (int)(distance / step);
            double radius = _currentStroke.Diameter / 2.0 * _dipScale;
            for (int i = 1; i <= count; i++)
            {
                double t = (i * step) / distance;
                var sample = new DrawingPoint(
                    last.X + (int)Math.Round((screenPoint.X - last.X) * t),
                    last.Y + (int)Math.Round((screenPoint.Y - last.Y) * t));
                if (!_visibleTarget.Contains(sample))
                {
                    continue;
                }

                _currentStroke.Points.Add(sample);
                if (_mask != null)
                {
                    Point centre = PhysicalToOverlay(sample.X, sample.Y);
                    _mask.Holes.Children.Add(new EllipseGeometry(centre, radius, radius));
                }
            }

            if (_visibleTarget.Contains(screenPoint))
            {
                _currentStroke.Points.Add(screenPoint);
                if (_mask != null)
                {
                    Point centre = PhysicalToOverlay(screenPoint.X, screenPoint.Y);
                    _mask.Holes.Children.Add(new EllipseGeometry(centre, radius, radius));
                }
            }

            ApplyMaskGeometry();
        }

        private void DrawSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!_drawing || _currentStroke == null)
            {
                return;
            }

            _drawing = false;
            DrawSurface.ReleaseMouseCapture();
            _strokes.Add(_currentStroke);
            _currentStroke = null;
            UpdateButtons();
        }

        private void DrawSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelEdit();
        }

        private void DrawSurface_MouseLeave(object sender, MouseEventArgs e)
        {
            if (_brushRing != null)
            {
                _brushRing.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateBrushRing(DrawingPoint? screenPoint = null)
        {
            if (_brushRing == null)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT cursor))
            {
                _brushRing.Visibility = Visibility.Collapsed;
                return;
            }

            var point = new DrawingPoint(cursor.X, cursor.Y);
            if (!_visibleTarget.Contains(point))
            {
                _brushRing.Visibility = Visibility.Collapsed;
                return;
            }

            double diameter = _brushDiameter * _dipScale;
            Point centre = PhysicalToOverlay(point.X, point.Y);
            _brushRing.Width = Math.Max(2, diameter);
            _brushRing.Height = Math.Max(2, diameter);
            Canvas.SetLeft(_brushRing, centre.X - diameter / 2.0);
            Canvas.SetTop(_brushRing, centre.Y - diameter / 2.0);
            _brushRing.Visibility = Visibility.Visible;
        }

        private void Undo()
        {
            if (_completed || _drawing || _strokes.Count == 0)
            {
                return;
            }

            _strokes.RemoveAt(_strokes.Count - 1);
            RefreshHoles();
            UpdateButtons();
        }

        private void AdjustBrush(int direction)
        {
            if (_completed || _drawing)
            {
                return;
            }

            _brushDiameter = Math.Max(
                _minBrush,
                Math.Min(_maxBrush, _brushDiameter + direction * _brushStep));
            UpdateBrushUi();
            UpdateBrushRing();
        }

        private void UpdateBrushUi()
        {
            BrushSizeText.Text = "笔刷 " + Math.Round(_brushDiameter / _dpiScale);
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            UndoButton.IsEnabled = !_completed && !_drawing && _strokes.Count > 0;
            ConfirmButton.IsEnabled = !_completed && !_drawing && _strokes.Count > 0;
            ToolbarInfo.Text = _strokes.Count == 0
                ? "按住左键拖动擦除"
                : $"{_strokes.Count} 笔";
        }

        private void Confirm()
        {
            if (_completed || _drawing || _strokes.Count == 0)
            {
                StatusText.Text = "请先擦除至少一笔。";
                return;
            }

            if (!NativeMethods.IsWindow(_target.Handle)
                || !NativeMethods.GetWindowRect(_target.Handle, out NativeMethods.RECT windowRect))
            {
                StatusText.Text = "源窗口已经不可用。";
                return;
            }

            var result = new List<EraserStroke>(_strokes.Count);
            foreach (EditorStroke stroke in _strokes)
            {
                var points = stroke.Points
                    .Select(point => new DrawingPoint(point.X - windowRect.Left, point.Y - windowRect.Top))
                    .ToList();
                result.Add(new EraserStroke(points, stroke.Diameter));
            }

            _completed = true;
            Confirmed?.Invoke(result);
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

        private void BrushMinusButton_Click(object sender, RoutedEventArgs e)
        {
            AdjustBrush(-1);
        }

        private void BrushPlusButton_Click(object sender, RoutedEventArgs e)
        {
            AdjustBrush(1);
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
            else if (e.Key == Key.OemOpenBrackets || e.Key == Key.Subtract)
            {
                e.Handled = true;
                AdjustBrush(-1);
            }
            else if (e.Key == Key.OemCloseBrackets || e.Key == Key.Add)
            {
                e.Handled = true;
                AdjustBrush(1);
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
