using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using Nail.Interop;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;
using WindowId = Windows.UI.WindowId;

namespace Nail.Services
{
    [ComImport]
    [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMemoryBufferByteAccess
    {
        void GetBuffer(out IntPtr buffer, out uint capacity);
    }

    /// <summary>
    /// A live window capture that hides the source window from the desktop while
    /// keeping its DWM/WGC surface alive. Clicks pass through the hidden source.
    /// </summary>
    public sealed class LiveWindowSurface : IDisposable
    {
        private static readonly object DeviceLock = new object();
        private static IDirect3DDevice? _device;

        private readonly IntPtr _hwnd;
        private readonly Rectangle _bounds;
        private readonly object _frameLock = new object();
        private readonly object _stateLock = new object();

        private GraphicsCaptureItem? _item;
        private Direct3D11CaptureFramePool? _framePool;
        private GraphicsCaptureSession? _session;
        private Bitmap? _frame;
        private WindowStyleSnapshot _style;
        private bool _styleHidden;
        private bool _disposed;
        private int _processing;

        public LiveWindowSurface(IntPtr hwnd, Rectangle bounds)
        {
            _hwnd = hwnd;
            _bounds = bounds;
        }

        public event Action? FrameUpdated;
        public event Action? Closed;

        public IntPtr SourceHandle => _hwnd;
        public Rectangle Bounds => _bounds;
        public int CaptureWidth { get; private set; }
        public int CaptureHeight { get; private set; }
        public Point ClientOrigin { get; private set; }
        public Size ClientSize { get; private set; }

        public bool Start(out string? error)
        {
            error = null;
            try
            {
                if (!NativeMethods.IsWindow(_hwnd) || !NativeMethods.IsWindowVisible(_hwnd))
                {
                    error = "窗口已不可用。";
                    return false;
                }

                if (!GraphicsCaptureSession.IsSupported())
                {
                    error = "当前系统不支持窗口实时捕获。";
                    return false;
                }

                GraphicsCaptureItem? item = GraphicsCaptureItem.TryCreateFromWindowId(
                    new WindowId((ulong)_hwnd.ToInt64()));
                if (item == null)
                {
                    error = "无法实时捕获这个窗口。";
                    return false;
                }

                _item = item;
                CaptureWidth = item.Size.Width;
                CaptureHeight = item.Size.Height;

                NativeMethods.GetClientRect(_hwnd, out NativeMethods.RECT clientRect);
                var clientPoint = new NativeMethods.POINT();
                NativeMethods.ClientToScreen(_hwnd, ref clientPoint);
                ClientOrigin = new Point(clientPoint.X, clientPoint.Y);
                ClientSize = new Size(clientRect.Right - clientRect.Left, clientRect.Bottom - clientRect.Top);

                IDirect3DDevice device = EnsureDevice();
                Direct3D11CaptureFramePool pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    device,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    2,
                    item.Size);
                _framePool = pool;
                pool.FrameArrived += OnFrameArrived;
                item.Closed += OnItemClosed;

                GraphicsCaptureSession session = pool.CreateCaptureSession(item);
                _session = session;
                try
                {
                    session.IsCursorCaptureEnabled = false;
                    session.IsBorderRequired = false;
                }
                catch
                {
                    // Older capture implementations may not expose every option.
                }

                session.StartCapture();

                if (!HideSource(out error))
                {
                    DisposeCaptureOnly();
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                DisposeCaptureOnly();
                return false;
            }
        }

        public bool DrawFrame(Graphics graphics, int destinationX, int destinationY)
        {
            lock (_frameLock)
            {
                if (_frame == null)
                {
                    return false;
                }

                graphics.DrawImage(
                    _frame,
                    new Rectangle(destinationX, destinationY, _frame.Width, _frame.Height),
                    0,
                    0,
                    _frame.Width,
                    _frame.Height,
                    GraphicsUnit.Pixel);
                return true;
            }
        }

        public unsafe bool CopyLatestFrame(IntPtr destination, int destinationStride)
        {
            lock (_frameLock)
            {
                if (_frame == null || destination == IntPtr.Zero)
                {
                    return false;
                }

                BitmapData data = _frame.LockBits(
                    new Rectangle(0, 0, _frame.Width, _frame.Height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = _frame.Width * 4;
                    for (int y = 0; y < _frame.Height; y++)
                    {
                        Buffer.MemoryCopy(
                            (byte*)data.Scan0 + y * data.Stride,
                            (byte*)destination + y * destinationStride,
                            destinationStride,
                            rowBytes);
                    }
                }
                finally
                {
                    _frame.UnlockBits(data);
                }

                return true;
            }
        }

        public bool HasFrame
        {
            get
            {
                lock (_frameLock)
                {
                    return _frame != null;
                }
            }
        }

        public void FocusWindow(IntPtr targetWindow)
        {
            IntPtr topLevel = targetWindow;
            uint targetThread = NativeMethods.GetWindowThreadProcessId(topLevel, out _);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            NativeMethods.AttachThreadInput(currentThread, targetThread, true);
            try
            {
                NativeMethods.SetForegroundWindow(_hwnd);
                NativeMethods.SetFocus(topLevel);
            }
            finally
            {
                NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            }
        }

        public void Dispose()
        {
            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            DisableSource();
            DisposeCaptureOnly();

            lock (_frameLock)
            {
                _frame?.Dispose();
                _frame = null;
            }
        }

        private void DisposeCaptureOnly()
        {
            if (_session != null)
            {
                try
                {
                    _session.Dispose();
                }
                catch
                {
                }

                _session = null;
            }

            if (_item != null)
            {
                try
                {
                    _item.Closed -= OnItemClosed;
                }
                catch
                {
                }

                _item = null;
            }

            if (_framePool != null)
            {
                _framePool.FrameArrived -= OnFrameArrived;
                try
                {
                    _framePool.Dispose();
                }
                catch
                {
                }

                _framePool = null;
            }
        }

        private void OnItemClosed(GraphicsCaptureItem sender, object args)
        {
            Closed?.Invoke();
        }

        private async void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            if (_disposed || Interlocked.Exchange(ref _processing, 1) != 0)
            {
                return;
            }

            try
            {
                using Direct3D11CaptureFrame? frame = sender.TryGetNextFrame();
                if (frame == null)
                {
                    return;
                }

                using SoftwareBitmap bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(
                    frame.Surface,
                    BitmapAlphaMode.Ignore);
                if (_disposed)
                {
                    return;
                }

                int width = bitmap.PixelWidth;
                int height = bitmap.PixelHeight;
                var newFrame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                BitmapData destination = newFrame.LockBits(
                    new Rectangle(0, 0, width, height),
                    ImageLockMode.WriteOnly,
                    PixelFormat.Format32bppArgb);

                using (BitmapBuffer buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
                using (var reference = buffer.CreateReference())
                {
                    var access = reference.As<IMemoryBufferByteAccess>();
                    access.GetBuffer(out IntPtr sourceBase, out _);
                    BitmapPlaneDescription plane = buffer.GetPlaneDescription(0);

                    unsafe
                    {
                        byte* source = (byte*)sourceBase + plane.StartIndex;
                        byte* target = (byte*)destination.Scan0;
                        int rowBytes = width * 4;
                        for (int y = 0; y < height; y++)
                        {
                            Buffer.MemoryCopy(
                                source + y * plane.Stride,
                                target + y * destination.Stride,
                                destination.Stride,
                                rowBytes);
                        }
                    }
                }

                newFrame.UnlockBits(destination);

                lock (_frameLock)
                {
                    _frame?.Dispose();
                    _frame = newFrame;
                }

                FrameUpdated?.Invoke();
            }
            catch
            {
                // A closed window or a disposed pool can interrupt an in-flight
                // frame. The manager will close the effect on window closure.
            }
            finally
            {
                Interlocked.Exchange(ref _processing, 0);
            }
        }

        private bool HideSource(out string? error)
        {
            error = null;
            long originalStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            bool hadLayerAttributes = false;
            uint colorKey = 0;
            byte alpha = 0;
            uint layerFlags = 0;

            if ((originalStyle & NativeMethods.WS_EX_LAYERED) != 0)
            {
                hadLayerAttributes = NativeMethods.GetLayeredWindowAttributes(
                    _hwnd,
                    out colorKey,
                    out alpha,
                    out layerFlags);
            }

            _style = new WindowStyleSnapshot(originalStyle, hadLayerAttributes, colorKey, alpha, layerFlags);

            long hiddenStyle = originalStyle | NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT;
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(hiddenStyle));

            if (!NativeMethods.SetLayeredWindowAttributes(_hwnd, 0, 0, NativeMethods.LWA_ALPHA))
            {
                error = "无法隐藏源窗口。";
                RestoreSourceStyle();
                return false;
            }

            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE
                | NativeMethods.SWP_NOSIZE
                | NativeMethods.SWP_NOZORDER
                | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_FRAMECHANGED);

            _styleHidden = true;
            return true;
        }

        /// <summary>
        /// Switches the hidden source between the normal (click-through,
        /// fully transparent) state and an invisible-but-hit-testable state
        /// used while a scissors piece has native pointer input.
        /// </summary>
        public bool SetNativeInputActive(bool active, out string? error)
        {
            error = null;
            if (!NativeMethods.IsWindow(_hwnd))
            {
                error = "源窗口已经不可用。";
                return false;
            }

            long currentStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            long newStyle = (currentStyle | NativeMethods.WS_EX_LAYERED) & ~NativeMethods.WS_EX_TRANSPARENT;
            if (!active)
            {
                newStyle |= NativeMethods.WS_EX_TRANSPARENT;
            }

            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(newStyle));
            bool attributesOk = NativeMethods.SetLayeredWindowAttributes(
                _hwnd,
                0,
                active ? (byte)1 : (byte)0,
                NativeMethods.LWA_ALPHA);
            if (!attributesOk)
            {
                NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(currentStyle));
                error = active ? "无法进入碎块原生输入模式。" : "无法恢复源窗口隐藏状态。";
                return false;
            }

            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE
                | NativeMethods.SWP_NOSIZE
                | NativeMethods.SWP_NOZORDER
                | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_FRAMECHANGED);
            return true;
        }

        private void DisableSource()
        {
            if (_styleHidden)
            {
                RestoreSourceStyle();
                _styleHidden = false;
            }
        }

        private void RestoreSourceStyle()
        {
            if (!NativeMethods.IsWindow(_hwnd))
            {
                return;
            }

            if (_style.HadLayerAttributes)
            {
                NativeMethods.SetLayeredWindowAttributes(
                    _hwnd,
                    _style.ColorKey,
                    _style.LayerAlpha,
                    _style.LayerFlags);
            }

            NativeMethods.SetWindowLongPtr(
                _hwnd,
                NativeMethods.GWL_EXSTYLE,
                new IntPtr(_style.ExStyle));

            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE
                | NativeMethods.SWP_NOSIZE
                | NativeMethods.SWP_NOZORDER
                | NativeMethods.SWP_NOACTIVATE
                | NativeMethods.SWP_FRAMECHANGED);
        }

        private static IDirect3DDevice EnsureDevice()
        {
            lock (DeviceLock)
            {
                if (_device != null)
                {
                    return _device;
                }

                _device = CreateDevice();
                return _device;
            }
        }

        private static IDirect3DDevice CreateDevice()
        {
            var dxgiDeviceIid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            int hr = WgcNative.D3D11CreateDevice(
                IntPtr.Zero,
                1,
                IntPtr.Zero,
                0x20,
                IntPtr.Zero,
                0,
                7,
                out IntPtr d3dDevice,
                out _,
                out IntPtr immediateContext);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            try
            {
                hr = Marshal.QueryInterface(d3dDevice, ref dxgiDeviceIid, out IntPtr dxgiDevice);
                if (hr < 0)
                {
                    Marshal.ThrowExceptionForHR(hr);
                }

                try
                {
                    hr = WgcNative.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out IntPtr inspectable);
                    if (hr < 0)
                    {
                        Marshal.ThrowExceptionForHR(hr);
                    }

                    try
                    {
                        return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                    }
                    finally
                    {
                        Marshal.Release(inspectable);
                    }
                }
                finally
                {
                    Marshal.Release(dxgiDevice);
                }
            }
            finally
            {
                Marshal.Release(d3dDevice);
                if (immediateContext != IntPtr.Zero)
                {
                    Marshal.Release(immediateContext);
                }
            }
        }

        private readonly struct WindowStyleSnapshot
        {
            public WindowStyleSnapshot(
                long exStyle,
                bool hadLayerAttributes,
                uint colorKey,
                byte layerAlpha,
                uint layerFlags)
            {
                ExStyle = exStyle;
                HadLayerAttributes = hadLayerAttributes;
                ColorKey = colorKey;
                LayerAlpha = layerAlpha;
                LayerFlags = layerFlags;
            }

            public long ExStyle { get; }
            public bool HadLayerAttributes { get; }
            public uint ColorKey { get; }
            public byte LayerAlpha { get; }
            public uint LayerFlags { get; }
        }
    }

    internal static class WgcNative
    {
        [DllImport("d3d11.dll")]
        public static extern int D3D11CreateDevice(
            IntPtr adapter,
            int driverType,
            IntPtr software,
            uint flags,
            IntPtr featureLevels,
            uint featureLevelCount,
            uint sdkVersion,
            out IntPtr device,
            out uint featureLevel,
            out IntPtr immediateContext);

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice")]
        public static extern int CreateDirect3D11DeviceFromDXGIDevice(
            IntPtr dxgiDevice,
            out IntPtr graphicsDevice);
    }
}
