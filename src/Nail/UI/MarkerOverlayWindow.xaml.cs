using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Nail.Interop;
using Nail.Services;
using DrawingRectangle = System.Drawing.Rectangle;

namespace Nail.UI
{
    /// <summary>
    /// A click-through WPF window owned by the marked target. Owning it in Win32
    /// gives us the z-order we need: the annotation is above its target, moves
    /// with it, is minimized with it, and is covered by any window above the target.
    /// </summary>
    public partial class MarkerOverlayWindow : Window
    {
        private readonly IntPtr _targetHandle;
        private readonly IReadOnlyList<MarkerStroke> _strokes;
        private DrawingRectangle _targetBounds;
        private Matrix _deviceToDip = Matrix.Identity;
        private IntPtr _hwnd;
        private bool _topmost;

        public MarkerOverlayWindow(
            IntPtr targetHandle,
            IReadOnlyList<MarkerStroke> strokes,
            DrawingRectangle initialBounds,
            bool topmost)
        {
            _targetHandle = targetHandle;
            _strokes = strokes;
            _targetBounds = initialBounds;
            _topmost = topmost;
            InitializeComponent();

            new WindowInteropHelper(this).Owner = targetHandle;
            Topmost = topmost;
            DpiChanged += (_, _) => BuildVisuals();
        }

        private void Window_SourceInitialized(object? sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long exStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            exStyle |= NativeMethods.WS_EX_LAYERED
                | NativeMethods.WS_EX_TRANSPARENT
                | NativeMethods.WS_EX_NOACTIVATE
                | NativeMethods.WS_EX_TOOLWINDOW;
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
            ApplyNativeBounds();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            ApplyNativeBounds();
            BuildVisuals();
        }

        private void Window_ContentRendered(object? sender, EventArgs e)
        {
            ApplyNativeBounds();
            BuildVisuals();
        }

        public void UpdateTargetPlacement(DrawingRectangle bounds, bool topmost)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            bool boundsChanged = _targetBounds != bounds;
            bool sizeChanged = _targetBounds.Width != bounds.Width
                || _targetBounds.Height != bounds.Height;
            bool topmostChanged = _topmost != topmost;
            if (!boundsChanged && !topmostChanged)
            {
                return;
            }

            _targetBounds = bounds;
            _topmost = topmost;
            if (topmostChanged)
            {
                Topmost = topmost;
            }

            if (boundsChanged && _hwnd != IntPtr.Zero)
            {
                ApplyNativeBounds();
            }

            if (sizeChanged)
            {
                BuildVisuals();
            }
        }

        private void ApplyNativeBounds()
        {
            if (_hwnd == IntPtr.Zero || _targetBounds.Width <= 0 || _targetBounds.Height <= 0)
            {
                return;
            }

            NativeMethods.SetWindowPos(
                _hwnd,
                IntPtr.Zero,
                _targetBounds.Left,
                _targetBounds.Top,
                _targetBounds.Width,
                _targetBounds.Height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }

        private void BuildVisuals()
        {
            if (_targetBounds.Width <= 0 || _targetBounds.Height <= 0)
            {
                return;
            }

            PresentationSource? source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget == null)
            {
                return;
            }

            _deviceToDip = source.CompositionTarget.TransformFromDevice;
            StrokeLayer.Children.Clear();
            var localBounds = new DrawingRectangle(0, 0, _targetBounds.Width, _targetBounds.Height);
            foreach (MarkerStroke stroke in _strokes)
            {
                MarkerStrokeRenderer.Render(StrokeLayer, stroke, localBounds, _deviceToDip);
            }
        }
    }
}
