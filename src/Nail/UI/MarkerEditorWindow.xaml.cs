using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Nail.Interop;
using Nail.Services;
using DrawingPoint = System.Drawing.Point;
using DrawingRectangle = System.Drawing.Rectangle;
using MediaColor = System.Windows.Media.Color;

namespace Nail.UI
{
    public partial class MarkerEditorWindow : Window
    {
        private static readonly MediaColor[] StrokeColors =
        {
            MediaColor.FromArgb(0xA8, 255, 228, 92),
            MediaColor.FromArgb(0xA8, 105, 219, 140),
            MediaColor.FromArgb(0xA8, 255, 120, 179),
            MediaColor.FromArgb(0xA8, 112, 185, 255),
        };

        private static readonly Brush UnselectedSwatchBorder = CreateFrozenBrush(0x46, 0x51, 0x5D);

        private readonly WindowTarget _target;
        private readonly DrawingRectangle _targetScreenBounds;
        private readonly List<MarkerStroke> _strokes = new List<MarkerStroke>();
        private readonly List<DrawingPoint> _currentPoints = new List<DrawingPoint>();
        private MarkerStroke? _currentStroke;
        private DrawingRectangle _virtualScreen = DrawingRectangle.Empty;
        private DrawingRectangle _visibleTarget = DrawingRectangle.Empty;
        private Matrix _deviceToDip = Matrix.Identity;
        private IntPtr _hwnd;
        private IntPtr _keyboardHook;
        private NativeMethods.LowLevelKeyboardProc? _keyboardHookProc;
        private bool _completed;
        private bool _drawing;
        private int _colorIndex;
        private double _thickness = 18.0;

        private const double MinThickness = 6.0;
        private const double MaxThickness = 40.0;
        private const double ThicknessStep = 4.0;

        public event Action<IReadOnlyList<MarkerStroke>>? Confirmed;
        public event Action? Cancelled;

        public MarkerEditorWindow(WindowTarget target, Cursor toolCursor)
        {
            InitializeComponent();
            _target = target;
            _targetScreenBounds = target.Bounds;
            Cursor = toolCursor;
            DrawSurface.Cursor = toolCursor;
            StatusText.Text = "在窗口内按住左键画线；1–4 换颜色，− / = 调笔粗；Enter 确认，Backspace 撤销，Esc 取消";
            UpdateUi();
        }

        private static Brush CreateFrozenBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(MediaColor.FromRgb(red, green, blue));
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
            UpdateUi();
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
            _visibleTarget = DrawingRectangle.Intersect(_targetScreenBounds, _virtualScreen);
            DimLayer.Children.Clear();

            if (_visibleTarget.Width > 0 && _visibleTarget.Height > 0)
            {
                Point topLeft = PhysicalToOverlay(_visibleTarget.Left, _visibleTarget.Top);
                Point bottomRight = PhysicalToOverlay(_visibleTarget.Right, _visibleTarget.Bottom);
                Point total = _deviceToDip.Transform(new Point(_virtualScreen.Width, _virtualScreen.Height));
                var dim = new SolidColorBrush(MediaColor.FromArgb(110, 0, 0, 0));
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
            }

            RefreshVisuals();
        }

        private Point PhysicalToOverlay(double screenX, double screenY)
        {
            return _deviceToDip.Transform(new Point(
                screenX - _virtualScreen.Left,
                screenY - _virtualScreen.Top));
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

        private void RefreshVisuals()
        {
            StrokeLayer.Children.Clear();
            foreach (MarkerStroke stroke in _strokes)
            {
                MarkerStrokeRenderer.Render(StrokeLayer, stroke, _virtualScreen, _deviceToDip);
            }

            if (_currentStroke != null)
            {
                MarkerStrokeRenderer.Render(StrokeLayer, _currentStroke, _virtualScreen, _deviceToDip);
            }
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

            if (!_visibleTarget.Contains(point.X, point.Y))
            {
                return;
            }

            _currentPoints.Clear();
            _currentPoints.Add(new DrawingPoint(point.X, point.Y));
            _currentStroke = new MarkerStroke(_currentPoints, StrokeColors[_colorIndex], _thickness);
            _drawing = true;
            DrawSurface.CaptureMouse();
            RefreshVisuals();
        }

        private void DrawSurface_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_drawing || _currentStroke == null || _completed)
            {
                return;
            }

            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return;
            }

            if (!_visibleTarget.Contains(point.X, point.Y) || _currentPoints.Count == 0)
            {
                return;
            }

            DrawingPoint last = _currentPoints[_currentPoints.Count - 1];
            int dx = point.X - last.X;
            int dy = point.Y - last.Y;
            if (dx * dx + dy * dy < 2)
            {
                return;
            }

            _currentPoints.Add(new DrawingPoint(point.X, point.Y));
            RefreshVisuals();
        }

        private void DrawSurface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!_drawing || _currentStroke == null)
            {
                return;
            }

            _drawing = false;
            if (DrawSurface.IsMouseCaptured)
            {
                DrawSurface.ReleaseMouseCapture();
            }

            // _currentPoints is reused for the next stroke; keep a copy for this committed one.
            var committedPoints = new List<DrawingPoint>(_currentPoints);
            _strokes.Add(new MarkerStroke(committedPoints, _currentStroke.Color, _currentStroke.Thickness));
            _currentStroke = null;
            _currentPoints.Clear();
            RefreshVisuals();
            UpdateUi();
        }

        private void DrawSurface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelEdit();
        }

        private void Undo()
        {
            if (_completed || _drawing || _strokes.Count == 0)
            {
                return;
            }

            _strokes.RemoveAt(_strokes.Count - 1);
            RefreshVisuals();
            UpdateUi();
        }

        private void ClearAll()
        {
            if (_completed || _drawing || _strokes.Count == 0)
            {
                return;
            }

            _strokes.Clear();
            RefreshVisuals();
            UpdateUi();
        }

        private void AdjustThickness(int direction)
        {
            if (_completed)
            {
                return;
            }

            _thickness = Math.Max(
                MinThickness,
                Math.Min(MaxThickness, _thickness + direction * ThicknessStep));
            UpdateUi();
        }

        private void SelectColor(int index)
        {
            if (_completed)
            {
                return;
            }

            _colorIndex = Math.Max(0, Math.Min(StrokeColors.Length - 1, index));
            UpdateUi();
        }

        private void UpdateUi()
        {
            WidthText.Text = "笔粗 " + _thickness.ToString("0");
            MarkSwatch(YellowSwatch, _colorIndex == 0);
            MarkSwatch(GreenSwatch, _colorIndex == 1);
            MarkSwatch(PinkSwatch, _colorIndex == 2);
            MarkSwatch(BlueSwatch, _colorIndex == 3);

            UndoButton.IsEnabled = !_completed && !_drawing && _strokes.Count > 0;
            ClearButton.IsEnabled = !_completed && !_drawing && _strokes.Count > 0;
            ConfirmButton.IsEnabled = !_completed && !_drawing && _strokes.Count > 0;
            ToolbarInfo.Text = _strokes.Count == 0 ? "拖动画线" : $"{_strokes.Count} 笔";
            StatusText.Text = _strokes.Count == 0
                ? "在窗口内按住左键画线；1–4 换颜色，− / = 调笔粗；Enter 确认，Backspace 撤销，Esc 取消"
                : "在窗口内继续画线；Backspace 撤销上一笔，Delete 清空，Enter 确认，Esc 取消";
        }

        private static void MarkSwatch(Border swatch, bool selected)
        {
            swatch.BorderThickness = new Thickness(selected ? 2.0 : 1.0);
            swatch.BorderBrush = selected ? Brushes.White : UnselectedSwatchBorder;
        }

        private void Confirm()
        {
            if (_completed)
            {
                return;
            }

            if (_drawing || _strokes.Count == 0)
            {
                StatusText.Text = "请先画至少一笔。";
                return;
            }

            if (!NativeMethods.IsWindow(_target.Handle))
            {
                StatusText.Text = "目标窗口已经不可用。";
                return;
            }

            var result = new List<MarkerStroke>(_strokes.Count);
            foreach (MarkerStroke stroke in _strokes)
            {
                var points = new List<DrawingPoint>(stroke.Points.Count);
                foreach (DrawingPoint point in stroke.Points)
                {
                    points.Add(new DrawingPoint(
                        point.X - _targetScreenBounds.Left,
                        point.Y - _targetScreenBounds.Top));
                }

                result.Add(new MarkerStroke(points, stroke.Color, stroke.Thickness));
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

        private void ColorSwatch_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (sender is not Border { Tag: string name })
            {
                return;
            }

            switch (name)
            {
                case "Yellow":
                    SelectColor(0);
                    break;
                case "Green":
                    SelectColor(1);
                    break;
                case "Pink":
                    SelectColor(2);
                    break;
                case "Blue":
                    SelectColor(3);
                    break;
            }
        }

        private void WidthMinusButton_Click(object sender, RoutedEventArgs e)
        {
            AdjustThickness(-1);
        }

        private void WidthPlusButton_Click(object sender, RoutedEventArgs e)
        {
            AdjustThickness(1);
        }

        private void UndoButton_Click(object sender, RoutedEventArgs e)
        {
            Undo();
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            ClearAll();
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
            else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                e.Handled = true;
                Undo();
            }
            else if (e.Key == Key.D1 || e.Key == Key.NumPad1)
            {
                e.Handled = true;
                SelectColor(0);
            }
            else if (e.Key == Key.D2 || e.Key == Key.NumPad2)
            {
                e.Handled = true;
                SelectColor(1);
            }
            else if (e.Key == Key.D3 || e.Key == Key.NumPad3)
            {
                e.Handled = true;
                SelectColor(2);
            }
            else if (e.Key == Key.D4 || e.Key == Key.NumPad4)
            {
                e.Handled = true;
                SelectColor(3);
            }
            else if (e.Key == Key.OemOpenBrackets
                || e.Key == Key.Subtract
                || e.Key == Key.OemMinus)
            {
                e.Handled = true;
                AdjustThickness(-1);
            }
            else if (e.Key == Key.OemCloseBrackets
                || e.Key == Key.Add
                || e.Key == Key.OemPlus)
            {
                e.Handled = true;
                AdjustThickness(1);
            }
            else if (e.Key == Key.Delete)
            {
                e.Handled = true;
                ClearAll();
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
                // The hook is global while this editor is open. Only consume the
                // marker shortcuts while the editor is actually in the foreground;
                // leave other apps (for example a UAC prompt or a message box) alone.
                if (NativeMethods.GetForegroundWindow() != _hwnd)
                {
                    return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                }

                NativeMethods.KBDLLHOOKSTRUCT info =
                    Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                Action? shortcut = null;
                switch (info.vkCode)
                {
                    case 0x1B:
                        shortcut = CancelEdit;
                        break;
                    case 0x0D:
                        shortcut = Confirm;
                        break;
                    case 0x08:
                        shortcut = Undo;
                        break;
                    case 0x2E:
                        shortcut = ClearAll;
                        break;
                    case 0x31:
                    case 0x61:
                        shortcut = () => SelectColor(0);
                        break;
                    case 0x32:
                    case 0x62:
                        shortcut = () => SelectColor(1);
                        break;
                    case 0x33:
                    case 0x63:
                        shortcut = () => SelectColor(2);
                        break;
                    case 0x34:
                    case 0x64:
                        shortcut = () => SelectColor(3);
                        break;
                    case 0xDB:
                    case 0xBD:
                    case 0x6D:
                        shortcut = () => AdjustThickness(-1);
                        break;
                    case 0xDD:
                    case 0xBB:
                    case 0x6B:
                        shortcut = () => AdjustThickness(1);
                        break;
                    case 0x5A:
                        if ((NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0)
                        {
                            shortcut = Undo;
                        }
                        break;
                }

                if (shortcut != null)
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_completed && IsVisible)
                        {
                            shortcut();
                        }
                    }));
                    return new IntPtr(1);
                }
            }

            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
    }
}
