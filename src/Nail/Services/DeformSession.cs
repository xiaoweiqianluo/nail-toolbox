using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;
using Nail.UI;
using DrawingRectangle = System.Drawing.Rectangle;

namespace Nail.Services
{
    public sealed class DeformSession : IDisposable
    {
        private readonly WindowTarget _target;
        private readonly int _targetProcessId;
        private readonly Dispatcher _dispatcher;
        private readonly DispatcherTimer _timer;
        private readonly PointF[] _controlPoints;
        private readonly Rectangle _meshBounds;
        private DrawingRectangle _targetBounds;
        private DrawingRectangle _virtualScreen;
        private LiveWindowSurface? _surface;
        private DeformProxyWindow? _proxy;
        private IntPtr _frameBuffer;
        private int _captureWidth;
        private int _captureHeight;
        private int _frameAvailable;
        private bool _geometryDirty = true;
        private bool _renderPending;
        private bool _topmost;
        private bool _disposed;
        private bool _terminationRaised;

        public event Action? Terminated;

        public WindowTarget Target => _target;
        public IntPtr TargetHandle => _target.Handle;
        public PanelItem? PanelItem { get; set; }
        public bool Committed { get; internal set; }
        public int ControlPointCount => _controlPoints.Length;
        public Point TargetOrigin => _targetBounds.Location;
        public bool IsDisposed => _disposed;
        public string? LastError { get; private set; }

        public DeformSession(WindowTarget target)
        {
            _target = target;
            _targetProcessId = target.ProcessId;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _virtualScreen = GetVirtualScreenRect();
            _meshBounds = target.Bounds;
            _targetBounds = target.Bounds;
            _controlPoints = MeshWarpGeometry.CreateRegularGrid(new DrawingRectangle(0, 0, _meshBounds.Width, _meshBounds.Height));

            _timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            _timer.Tick += OnTimerTick;
        }

        public bool Start(out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "变形会话已经关闭。";
                return false;
            }

            if (!NativeMethods.IsWindow(_target.Handle)
                || !WindowInfo.TryGetBounds(_target.Handle, out DrawingRectangle bounds))
            {
                error = "目标窗口已经不可用。";
                return false;
            }

            _virtualScreen = GetVirtualScreenRect();
            if (_virtualScreen.Width <= 0 || _virtualScreen.Height <= 0)
            {
                error = "无法获取桌面范围。";
                return false;
            }

            _targetBounds = bounds;
            _topmost = WindowInfo.IsTopmost(_target.Handle);

            var surface = new LiveWindowSurface(_target.Handle, bounds);
            _surface = surface;
            surface.FrameUpdated += OnFrameUpdated;
            surface.Closed += OnSourceClosed;
            if (!surface.Start(out error))
            {
                DetachSurface();
                _surface = null;
                return false;
            }

            if (surface.CaptureWidth <= 1 || surface.CaptureHeight <= 1)
            {
                error = "捕获到的窗口尺寸无效。";
                CleanupAfterFailedStart();
                return false;
            }

            _captureWidth = surface.CaptureWidth;
            _captureHeight = surface.CaptureHeight;

            try
            {
                var proxy = new DeformProxyWindow(_virtualScreen, _topmost);
                _proxy = proxy;
                proxy.FormClosed += OnProxyClosed;
                proxy.Show();
                if (!string.IsNullOrEmpty(proxy.InitializationError))
                {
                    throw new InvalidOperationException(proxy.InitializationError);
                }

                proxy.EnsureAboveTarget(_target.Handle, _topmost);
                if (_captureWidth > 0 && _captureHeight > 0)
                {
                    _frameBuffer = Marshal.AllocHGlobal(_captureWidth * _captureHeight * 4);
                }
            }
            catch (Exception ex)
            {
                error = "无法创建变形画面：" + ex.Message;
                CleanupAfterFailedStart();
                return false;
            }

            _geometryDirty = true;
            _timer.Start();
            return true;
        }

        public PointF[] GetScreenControlPoints()
        {
            var points = new PointF[_controlPoints.Length];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new PointF(
                    _targetBounds.Left + _controlPoints[i].X,
                    _targetBounds.Top + _controlPoints[i].Y);
            }

            return points;
        }

        public PointF[] GetRelativeControlPoints()
        {
            var points = new PointF[_controlPoints.Length];
            Array.Copy(_controlPoints, points, points.Length);
            return points;
        }

        public void SetControlPointFromScreen(int index, PointF screenPoint)
        {
            if (_disposed || index < 0 || index >= _controlPoints.Length)
            {
                return;
            }

            _controlPoints[index] = new PointF(
                screenPoint.X - _targetBounds.Left,
                screenPoint.Y - _targetBounds.Top);
            _geometryDirty = true;
        }

        public void ResetControlPoints()
        {
            if (_disposed)
            {
                return;
            }

            PointF[] fresh = MeshWarpGeometry.CreateRegularGrid(
                new DrawingRectangle(0, 0, _meshBounds.Width, _meshBounds.Height));
            Array.Copy(fresh, _controlPoints, fresh.Length);
            _geometryDirty = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            if (_surface != null)
            {
                DetachSurface();
                _surface.Dispose();
                _surface = null;
            }

            if (_proxy != null)
            {
                _proxy.FormClosed -= OnProxyClosed;
                try
                {
                    _proxy.Close();
                }
                catch
                {
                }

                try
                {
                    _proxy.Dispose();
                }
                catch
                {
                }

                _proxy = null;
            }

            if (_frameBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_frameBuffer);
                _frameBuffer = IntPtr.Zero;
            }

            Terminated = null;
        }

        private void DetachSurface()
        {
            if (_surface == null)
            {
                return;
            }

            _surface.FrameUpdated -= OnFrameUpdated;
            _surface.Closed -= OnSourceClosed;
        }

        private void CleanupAfterFailedStart()
        {
            if (_proxy != null)
            {
                _proxy.FormClosed -= OnProxyClosed;
                try
                {
                    _proxy.Close();
                }
                catch
                {
                }

                try
                {
                    _proxy.Dispose();
                }
                catch
                {
                }

                _proxy = null;
            }

            if (_surface != null)
            {
                DetachSurface();
                _surface.Dispose();
                _surface = null;
            }

            if (_frameBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_frameBuffer);
                _frameBuffer = IntPtr.Zero;
            }
        }

        private void OnFrameUpdated()
        {
            Interlocked.Exchange(ref _frameAvailable, 1);
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            Tick();
        }

        private void OnSourceClosed()
        {
            if (_dispatcher.CheckAccess())
            {
                RaiseTerminated();
            }
            else
            {
                _dispatcher.BeginInvoke(new Action(RaiseTerminated));
            }
        }

        private void OnProxyClosed(object? sender, System.Windows.Forms.FormClosedEventArgs e)
        {
            if (!_disposed)
            {
                RaiseTerminated();
            }
        }

        private void RaiseTerminated()
        {
            if (_disposed || _terminationRaised)
            {
                return;
            }

            _terminationRaised = true;
            Terminated?.Invoke();
        }

        private void Tick()
        {
            if (_disposed || _terminationRaised || _surface == null || _proxy == null)
            {
                return;
            }

            try
            {
                if (!NativeMethods.IsWindow(_target.Handle))
                {
                    RaiseTerminated();
                    return;
                }

                NativeMethods.GetWindowThreadProcessId(_target.Handle, out uint processId);
                if (processId == 0 || (int)processId != _targetProcessId)
                {
                    RaiseTerminated();
                    return;
                }

                // The unowned proxy does not hide automatically when the target is
                // minimized, so hide it ourselves and stop rendering until restored.
                if (NativeMethods.IsIconic(_target.Handle))
                {
                    _proxy.SetSuppressed(true);
                    return;
                }
                _proxy.SetSuppressed(false);

                if (WindowInfo.TryGetBounds(_target.Handle, out DrawingRectangle bounds))
                {
                    if (bounds.Location != _targetBounds.Location)
                    {
                        _targetBounds = bounds;
                        _geometryDirty = true;
                    }
                }

                bool topmost = WindowInfo.IsTopmost(_target.Handle);
                if (topmost != _topmost)
                {
                    _topmost = topmost;
                    _proxy.SetTopmost(topmost);
                }
                _proxy.EnsureAboveTarget(_target.Handle, topmost);

                if (Interlocked.Exchange(ref _frameAvailable, 0) == 1)
                {
                    if (_frameBuffer != IntPtr.Zero
                        && _surface.CopyLatestFrame(_frameBuffer, _captureWidth * 4))
                    {
                        _proxy.UploadFrame(_frameBuffer, _captureWidth, _captureHeight, _captureWidth * 4);
                        _renderPending = true;
                    }
                }

                if (_geometryDirty)
                {
                    MeshWarpVertex[] vertices = MeshWarpGeometry.BuildVertices(
                        _controlPoints,
                        _targetBounds.Location,
                        _virtualScreen);
                    _proxy.UpdateMesh(vertices);
                    _geometryDirty = false;
                    _renderPending = true;
                }

                if (_renderPending)
                {
                    _proxy.Render();
                    _renderPending = false;
                }
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                RaiseTerminated();
            }
        }

        private static DrawingRectangle GetVirtualScreenRect()
        {
            return new DrawingRectangle(
                NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN),
                NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        }
    }
}
