using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;
using Nail.UI;

namespace Nail.Services
{
    public sealed class ScissorsManager : IDisposable
    {
        private readonly PanelItemStore _panelItems;
        private readonly List<ScissorsInstance> _instances = new List<ScissorsInstance>();
        private readonly DispatcherTimer _nativeInputTimer;
        private ScissorsInstance? _nativeInstance;
        private ScissorsPieceWindow? _nativePiece;
        private bool _disposed;

        public ScissorsManager(PanelItemStore panelItems)
        {
            _panelItems = panelItems;
            _nativeInputTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(20),
            };
            _nativeInputTimer.Tick += (_, _) => OnNativeInputTick();
        }

        public Func<IntPtr>? TopmostAnchorProvider { get; set; }

        public bool HasEffect(IntPtr hwnd)
        {
            return _instances.Any(item => item.TargetHandle == hwnd);
        }

        public bool CreateEffect(WindowTarget target, IReadOnlyList<CutLine> lines, out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "程序正在退出。";
                return false;
            }

            if (HasEffect(target.Handle))
            {
                error = "这个窗口已经有剪刀状态。";
                return false;
            }

            double dpiScale = 1.0;
            uint dpi = NativeMethods.GetDpiForWindow(target.Handle);
            if (dpi > 0)
            {
                dpiScale = dpi / 96.0;
            }

            float separation = (float)(10.0 * dpiScale);
            CutResult result = PolygonCutter.Cut(
                target.Bounds.Width,
                target.Bounds.Height,
                lines,
                separation);
            if (!result.Success)
            {
                error = result.Error ?? "无法裁切这个窗口。";
                return false;
            }

            if (result.Pieces.Count < 2)
            {
                error = "至少需要一条能切开窗口的线。";
                return false;
            }

            bool nativeInputSupported = false;
            if (NativeMethods.IsWindow(target.Handle))
            {
                long originalStyle = NativeMethods.GetWindowLongPtr(
                    target.Handle,
                    NativeMethods.GWL_EXSTYLE).ToInt64();
                nativeInputSupported = !NativeMethods.IsZoomed(target.Handle)
                    && !NativeMethods.IsIconic(target.Handle)
                    && (originalStyle & (NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT)) == 0;
            }

            var surface = new LiveWindowSurface(target.Handle, target.Bounds);
            ScissorsInstance? instance = null;
            try
            {
                if (!surface.Start(out string? startError))
                {
                    error = startError ?? "无法实时捕获这个窗口。";
                    surface.Dispose();
                    return false;
                }

                if (surface.CaptureWidth <= 1 || surface.CaptureHeight <= 1)
                {
                    error = "捕获到的窗口尺寸无效。";
                    surface.Dispose();
                    return false;
                }

                instance = new ScissorsInstance(this, target, surface, nativeInputSupported);
                surface.FrameUpdated += instance.OnFrameUpdated;
                surface.Closed += instance.OnSourceClosed;

                int margin = (int)Math.Ceiling(separation) + 4;
                foreach (CutPiece piece in result.Pieces)
                {
                    var window = new ScissorsPieceWindow(surface, piece, target.Bounds, margin);
                    instance.Pieces.Add(window);
                }

                foreach (ScissorsPieceWindow window in instance.Pieces)
                {
                    window.Show();
                }

                instance.PanelItem = _panelItems.Add(
                    "scissors",
                    "scissors_tool.png",
                    string.IsNullOrWhiteSpace(target.Title) ? "窗口" : target.Title,
                    $"剪刀 · {result.Pieces.Count} 块 · 实时镜像",
                    () => CloseInstance(instance),
                    instance);
                _instances.Add(instance);
                if (!_nativeInputTimer.IsEnabled)
                {
                    _nativeInputTimer.Start();
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                if (instance != null)
                {
                    CloseInstance(instance);
                }
                else
                {
                    surface.Dispose();
                }

                return false;
            }
        }

        private void OnNativeInputTick()
        {
            if (_instances.Count == 0 || !NativeMethods.GetCursorPos(out NativeMethods.POINT cursorPoint))
            {
                return;
            }

            // Never switch the owner in the middle of a mouse gesture. While a
            // button is down the source window (or the piece, for the fallback
            // path) must keep receiving the complete gesture.
            if (IsAnyMouseButtonDown())
            {
                return;
            }

            if (IsKeyDown(NativeMethods.VK_CONTROL))
            {
                DeactivateNativeInput();
                return;
            }

            var cursor = new Point(cursorPoint.X, cursorPoint.Y);
            if (_nativeInstance != null
                && _nativePiece != null
                && _nativePiece.ContainsScreenPoint(cursor))
            {
                return;
            }

            if (_nativeInstance != null)
            {
                DeactivateNativeInput();
            }

            if (_nativeInstance != null)
            {
                return;
            }

            IntPtr hit = NativeMethods.WindowFromPoint(cursorPoint);
            if (hit == IntPtr.Zero)
            {
                return;
            }

            foreach (ScissorsInstance instance in _instances)
            {
                if (!instance.NativeInputSupported)
                {
                    continue;
                }

                ScissorsPieceWindow? piece = instance.Pieces.FirstOrDefault(item => item.Handle == hit);
                if (piece == null)
                {
                    continue;
                }

                IntPtr anchor = TopmostAnchorProvider?.Invoke() ?? IntPtr.Zero;
                if (instance.TryEnterNative(piece, anchor, out _))
                {
                    _nativeInstance = instance;
                    _nativePiece = piece;
                }
                else
                {
                    instance.NativeInputSupported = false;
                }

                return;
            }
        }

        private void DeactivateNativeInput()
        {
            ScissorsInstance? instance = _nativeInstance;
            _nativeInstance = null;
            _nativePiece = null;
            instance?.ExitNative();
        }

        private static bool IsKeyDown(int virtualKey)
        {
            return (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
        }

        private static bool IsAnyMouseButtonDown()
        {
            return IsKeyDown(NativeMethods.VK_LBUTTON)
                || IsKeyDown(NativeMethods.VK_RBUTTON)
                || IsKeyDown(NativeMethods.VK_MBUTTON)
                || IsKeyDown(NativeMethods.VK_XBUTTON1)
                || IsKeyDown(NativeMethods.VK_XBUTTON2);
        }

        public void CloseAll()
        {
            foreach (ScissorsInstance instance in _instances.ToList())
            {
                CloseInstance(instance);
            }
        }

        internal void CloseInstance(ScissorsInstance instance)
        {
            if (instance.Closed)
            {
                return;
            }

            if (ReferenceEquals(_nativeInstance, instance))
            {
                DeactivateNativeInput();
            }

            instance.Closed = true;
            _instances.Remove(instance);

            instance.Surface.FrameUpdated -= instance.OnFrameUpdated;
            instance.Surface.Closed -= instance.OnSourceClosed;
            instance.RestoreNativePlacement();

            foreach (ScissorsPieceWindow piece in instance.Pieces)
            {
                try
                {
                    piece.Close();
                }
                catch
                {
                }
            }

            instance.Pieces.Clear();
            instance.Surface.Dispose();
            if (instance.PanelItem != null)
            {
                _panelItems.Remove(instance.PanelItem);
                instance.PanelItem = null;
            }

            if (_instances.Count == 0)
            {
                _nativeInputTimer.Stop();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _nativeInputTimer.Stop();
            CloseAll();
        }
    }

    internal sealed class ScissorsInstance
    {
        private readonly ScissorsManager _owner;
        private readonly NativeMethods.RECT _originalWindowRect;
        private readonly int _dwmInsetX;
        private readonly int _dwmInsetY;
        private readonly bool _originalTopmost;
        private readonly IntPtr _originalAboveWindow;
        private readonly bool _placementCaptured;
        private int _invalidationQueued;
        private bool _movedForNative;
        private bool _zOrderChanged;
        private bool _nativeInputActive;

        internal ScissorsInstance(
            ScissorsManager owner,
            WindowTarget target,
            LiveWindowSurface surface,
            bool nativeInputSupported)
        {
            _owner = owner;
            Target = target;
            Surface = surface;
            NativeInputSupported = nativeInputSupported;

            if (nativeInputSupported
                && NativeMethods.GetWindowRect(target.Handle, out NativeMethods.RECT windowRect))
            {
                _originalWindowRect = windowRect;
                _dwmInsetX = target.Bounds.Left - windowRect.Left;
                _dwmInsetY = target.Bounds.Top - windowRect.Top;
                _originalTopmost = WindowInfo.IsTopmost(target.Handle);
                _originalAboveWindow = NativeMethods.GetWindow(target.Handle, NativeMethods.GW_HWNDPREV);
                _placementCaptured = true;
            }
            else
            {
                NativeInputSupported = false;
            }
        }

        public WindowTarget Target { get; }
        public IntPtr TargetHandle => Target.Handle;
        public LiveWindowSurface Surface { get; }
        public bool NativeInputSupported { get; set; }
        public List<ScissorsPieceWindow> Pieces { get; } = new List<ScissorsPieceWindow>();
        public PanelItem? PanelItem { get; set; }
        public bool Closed { get; set; }

        public bool TryEnterNative(ScissorsPieceWindow piece, IntPtr anchor, out string? error)
        {
            error = null;
            if (!NativeInputSupported || !_placementCaptured)
            {
                error = "该窗口不支持原生输入。";
                return false;
            }

            if (_nativeInputActive)
            {
                return true;
            }

            if (!NativeMethods.IsWindow(Target.Handle)
                || NativeMethods.IsIconic(Target.Handle)
                || NativeMethods.IsZoomed(Target.Handle))
            {
                NativeInputSupported = false;
                error = "窗口状态已变化。";
                return false;
            }

            int desiredBoundsLeft = piece.Left + piece.FrameOffsetX;
            int desiredBoundsTop = piece.Top + piece.FrameOffsetY;
            int x = desiredBoundsLeft - _dwmInsetX;
            int y = desiredBoundsTop - _dwmInsetY;

            if (!NativeMethods.SetWindowPos(
                    Target.Handle,
                    NativeMethods.HWND_TOPMOST,
                    x,
                    y,
                    0,
                    0,
                    NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE))
            {
                NativeInputSupported = false;
                error = "无法移动源窗口以接管输入。";
                return false;
            }

            _movedForNative = true;
            _zOrderChanged = true;

            if (anchor != IntPtr.Zero && NativeMethods.IsWindow(anchor))
            {
                // Keep the panel usable while pieces are in native-input mode.
                NativeMethods.SetWindowPos(
                    anchor,
                    NativeMethods.HWND_TOPMOST,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                if (!NativeMethods.SetWindowPos(
                        Target.Handle,
                        anchor,
                        0,
                        0,
                        0,
                        0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE))
                {
                    NativeInputSupported = false;
                    error = "无法调整源窗口层级。";
                    ExitNative();
                    return false;
                }
            }

            if (!Surface.SetNativeInputActive(true, out error))
            {
                NativeInputSupported = false;
                ExitNative();
                return false;
            }

            _nativeInputActive = true;
            return true;
        }

        public void ExitNative()
        {
            if (NativeMethods.IsWindow(Target.Handle))
            {
                Surface.SetNativeInputActive(false, out _);
            }

            _nativeInputActive = false;
            RestoreNativePlacement();
        }

        public void RestoreNativePlacement()
        {
            if (!_placementCaptured)
            {
                return;
            }

            if (_movedForNative)
            {
                NativeMethods.SetWindowPos(
                    Target.Handle,
                    IntPtr.Zero,
                    _originalWindowRect.Left,
                    _originalWindowRect.Top,
                    0,
                    0,
                    NativeMethods.SWP_NOSIZE
                    | NativeMethods.SWP_NOZORDER
                    | NativeMethods.SWP_NOACTIVATE);
                _movedForNative = false;
            }

            if (!_zOrderChanged)
            {
                return;
            }

            const uint flags = NativeMethods.SWP_NOMOVE
                | NativeMethods.SWP_NOSIZE
                | NativeMethods.SWP_NOACTIVATE;
            bool aboveValid = _originalAboveWindow != IntPtr.Zero
                && NativeMethods.IsWindow(_originalAboveWindow);
            if (_originalTopmost)
            {
                IntPtr insertAfter = aboveValid && WindowInfo.IsTopmost(_originalAboveWindow)
                    ? _originalAboveWindow
                    : NativeMethods.HWND_TOPMOST;
                NativeMethods.SetWindowPos(Target.Handle, insertAfter, 0, 0, 0, 0, flags);
            }
            else
            {
                IntPtr insertAfter = aboveValid && !WindowInfo.IsTopmost(_originalAboveWindow)
                    ? _originalAboveWindow
                    : NativeMethods.HWND_NOTOPMOST;
                NativeMethods.SetWindowPos(Target.Handle, insertAfter, 0, 0, 0, 0, flags);
            }

            _zOrderChanged = false;
        }

        public void OnFrameUpdated()
        {
            if (Interlocked.Exchange(ref _invalidationQueued, 1) != 0)
            {
                return;
            }

            Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                Interlocked.Exchange(ref _invalidationQueued, 0);
                return;
            }

            dispatcher.BeginInvoke(
                DispatcherPriority.Render,
                new Action(() =>
                {
                    Interlocked.Exchange(ref _invalidationQueued, 0);
                    if (Closed)
                    {
                        return;
                    }

                    foreach (ScissorsPieceWindow piece in Pieces)
                    {
                        piece.RefreshFrame();
                    }
                }));
        }

        public void OnSourceClosed()
        {
            Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            dispatcher.BeginInvoke(new Action(() => _owner.CloseInstance(this)));
        }
    }
}
