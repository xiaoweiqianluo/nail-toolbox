using System;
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

namespace Nail.UI
{
    public partial class SelectionOverlayWindow : Window
    {
        private readonly WindowEnumerator _windowEnumerator;
        private DrawingRectangle _virtualScreen = DrawingRectangle.Empty;
        private WindowTarget? _currentTarget;
        private IntPtr _hwnd;
        private IntPtr _keyboardHook;
        private NativeMethods.LowLevelKeyboardProc? _keyboardHookProc;
        private bool _closing;

        public event Action<WindowTarget>? TargetSelected;
        public event Action? Cancelled;

        public SelectionOverlayWindow(
            WindowEnumerator windowEnumerator,
            Cursor toolCursor,
            string title,
            string hint)
        {
            InitializeComponent();
            _windowEnumerator = windowEnumerator;
            Cursor = toolCursor;
            Root.Cursor = toolCursor;
            HintTitle.Text = title;
            HintText.Text = hint;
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
            Activate();
            Focus();
            Root.Focus();
            Keyboard.Focus(Root);
            NativeMethods.SetForegroundWindow(_hwnd);
            InstallEscapeHook();
            UpdateTargetFromCursor();
        }

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            ApplyNativeBounds();
        }

        private void Window_Closed(object? sender, EventArgs e)
        {
            _currentTarget = null;
            if (_keyboardHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_keyboardHook);
                _keyboardHook = IntPtr.Zero;
            }

            _keyboardHookProc = null;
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

        private void Window_MouseMove(object sender, MouseEventArgs e)
        {
            UpdateTargetFromCursor();
        }

        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            WindowTarget? target = GetTargetAtCursor();
            if (target != null)
            {
                _closing = true;
                TargetSelected?.Invoke(target);
                Close();
            }
        }

        private void Window_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            CancelAndClose();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAndClose();
            }
        }

        private void CancelAndClose()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            Cancelled?.Invoke();
            Close();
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
                        if (!_closing && IsVisible)
                        {
                            CancelAndClose();
                        }
                    }));
                    return new IntPtr(1);
                }
            }

            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        private WindowTarget? GetTargetAtCursor()
        {
            if (!NativeMethods.GetCursorPos(out NativeMethods.POINT point))
            {
                return null;
            }

            return _windowEnumerator.FindAt(new DrawingPoint(point.X, point.Y));
        }

        private void UpdateTargetFromCursor()
        {
            WindowTarget? target = GetTargetAtCursor();
            _currentTarget = target;
            if (target == null)
            {
                Highlight.Visibility = Visibility.Collapsed;
                return;
            }

            DrawingRectangle visibleBounds = DrawingRectangle.Intersect(target.Bounds, _virtualScreen);
            if (visibleBounds.Width <= 0 || visibleBounds.Height <= 0)
            {
                Highlight.Visibility = Visibility.Collapsed;
                return;
            }

            PresentationSource? source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null)
            {
                Highlight.Visibility = Visibility.Collapsed;
                return;
            }

            Matrix transform = source.CompositionTarget.TransformFromDevice;
            Point topLeft = transform.Transform(new Point(
                visibleBounds.Left - _virtualScreen.Left,
                visibleBounds.Top - _virtualScreen.Top));
            Point bottomRight = transform.Transform(new Point(
                visibleBounds.Right - _virtualScreen.Left,
                visibleBounds.Bottom - _virtualScreen.Top));

            Canvas.SetLeft(Highlight, topLeft.X);
            Canvas.SetTop(Highlight, topLeft.Y);
            Highlight.Width = Math.Max(1, bottomRight.X - topLeft.X);
            Highlight.Height = Math.Max(1, bottomRight.Y - topLeft.Y);
            Highlight.Visibility = Visibility.Visible;
        }
    }
}
