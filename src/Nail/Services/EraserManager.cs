using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;

namespace Nail.Services
{
    public sealed class EraserStroke
    {
        public EraserStroke(IReadOnlyList<Point> points, int diameter)
        {
            Points = points;
            Diameter = diameter;
        }

        public IReadOnlyList<Point> Points { get; }
        public int Diameter { get; }
    }

    public sealed class EraserManager : IDisposable
    {
        private readonly PanelItemStore _panelItems;
        private readonly Dictionary<IntPtr, EraserTarget> _targets = new Dictionary<IntPtr, EraserTarget>();
        private readonly DispatcherTimer _validityTimer;
        private bool _disposed;

        public EraserManager(PanelItemStore panelItems)
        {
            _panelItems = panelItems;
            _validityTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(600),
            };
            _validityTimer.Tick += (_, _) => ValidateTargets();
            _validityTimer.Start();
        }

        public bool HasEffects(IntPtr hwnd)
        {
            return _targets.TryGetValue(hwnd, out EraserTarget? target) && target.Effects.Count > 0;
        }

        public bool CreateEffect(
            WindowTarget target,
            IReadOnlyList<EraserStroke> strokes,
            out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "程序正在退出。";
                return false;
            }

            if (!NativeMethods.IsWindow(target.Handle) || strokes.Count == 0)
            {
                error = "窗口不可用或没有擦除内容。";
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(target.Handle, out uint processId);
            if (!_targets.TryGetValue(target.Handle, out EraserTarget? state))
            {
                state = new EraserTarget(target.Handle, (int)processId);
                if (!state.CaptureOriginalRegion(out error))
                {
                    state.Dispose();
                    return false;
                }

                _targets[target.Handle] = state;
            }
            else if (state.ProcessId != (int)processId)
            {
                error = "目标窗口已经不可用。";
                return false;
            }

            var effect = new EraserEffect(state, target.Title, strokes);
            state.Effects.Add(effect);
            if (!state.RecomputeWindowRegion(out error))
            {
                state.Effects.Remove(effect);
                if (state.Effects.Count == 0)
                {
                    _targets.Remove(target.Handle);
                    state.Dispose();
                }
                else
                {
                    state.RecomputeWindowRegion(out _);
                }

                return false;
            }

            effect.PanelItem = _panelItems.Add(
                "eraser",
                "eraser_tool.png",
                string.IsNullOrWhiteSpace(target.Title) ? "窗口" : target.Title,
                $"橡皮 · 已擦除 {strokes.Count} 笔",
                () => CloseEffect(effect),
                effect);
            return true;
        }

        public void CloseEffect(EraserEffect effect)
        {
            if (!_targets.TryGetValue(effect.Target.Handle, out EraserTarget? state))
            {
                RemovePanelItem(effect);
                return;
            }

            if (!state.Effects.Remove(effect))
            {
                RemovePanelItem(effect);
                return;
            }

            RemovePanelItem(effect);
            if (state.Effects.Count == 0)
            {
                _targets.Remove(effect.Target.Handle);
                state.RestoreOriginalRegion();
                state.Dispose();
            }
            else
            {
                state.RecomputeWindowRegion(out _);
            }
        }

        public void CloseAll()
        {
            foreach (EraserTarget target in _targets.Values.ToList())
            {
                foreach (EraserEffect effect in target.Effects.ToList())
                {
                    CloseEffect(effect);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _validityTimer.Stop();
            CloseAll();
        }

        private void ValidateTargets()
        {
            foreach (EraserTarget target in _targets.Values.ToList())
            {
                if (!NativeMethods.IsWindow(target.Handle))
                {
                    RemoveInvalidTarget(target);
                    continue;
                }

                NativeMethods.GetWindowThreadProcessId(target.Handle, out uint processId);
                if ((int)processId != target.ProcessId)
                {
                    RemoveInvalidTarget(target);
                }
            }
        }

        private void RemoveInvalidTarget(EraserTarget target)
        {
            _targets.Remove(target.Handle);
            foreach (EraserEffect effect in target.Effects.ToList())
            {
                RemovePanelItem(effect);
            }

            target.Effects.Clear();
            target.Dispose();
        }

        private void RemovePanelItem(EraserEffect effect)
        {
            if (effect.PanelItem != null)
            {
                _panelItems.Remove(effect.PanelItem);
                effect.PanelItem = null;
            }
        }
    }

    public sealed class EraserEffect
    {
        internal EraserEffect(EraserTarget target, string title, IReadOnlyList<EraserStroke> strokes)
        {
            Target = target;
            Title = title;
            Strokes = strokes;
        }

        internal EraserTarget Target { get; }
        public string Title { get; }
        public IReadOnlyList<EraserStroke> Strokes { get; }
        public PanelItem? PanelItem { get; set; }
    }

    internal sealed class EraserTarget : IDisposable
    {
        private readonly IntPtr _hwnd;
        private readonly float _regionScale;
        private readonly bool _backdropTypeRead;
        private readonly int _originalBackdropType;
        private readonly bool _micaEffectRead;
        private readonly int _originalMicaEffect;
        private IntPtr _originalRegion;
        private bool _hasOriginalRegion;
        private bool _backdropSuppressed;

        public EraserTarget(IntPtr hwnd, int processId)
        {
            _hwnd = hwnd;
            ProcessId = processId;

            // SetWindowRgn uses the target window's logical coordinate system. A
            // DPI-unaware target is virtualized against the monitor DPI, while a
            // per-monitor-aware target uses physical pixels. Work out which one
            // we are dealing with so eraser holes land on the pixels the user
            // actually painted.
            uint windowDpi = NativeMethods.GetDpiForWindow(hwnd);
            IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, 2);
            uint monitorDpi = 0;
            if (monitor != IntPtr.Zero)
            {
                NativeMethods.GetDpiForMonitor(monitor, 0, out monitorDpi, out _);
            }

            _regionScale = windowDpi > 0 && monitorDpi > 0
                ? windowDpi / (float)monitorDpi
                : 1f;

            // DWM system backdrops (Mica in the title bar, Acrylic behind the
            // window, etc.) are composited by DWM and are not clipped by
            // SetWindowRgn. If we leave them enabled, a "hole" in the window
            // shows the blurred backdrop instead of what is actually behind the
            // window. Remember the original backdrop and temporarily clear it
            // while an eraser effect is active.
            _backdropTypeRead = NativeMethods.DwmGetWindowAttributeInt(
                hwnd,
                NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE,
                out _originalBackdropType,
                sizeof(int)) == 0;
            _micaEffectRead = NativeMethods.DwmGetWindowAttributeInt(
                hwnd,
                NativeMethods.DWMWA_MICA_EFFECT,
                out _originalMicaEffect,
                sizeof(int)) == 0;
        }

        public IntPtr Handle => _hwnd;
        public int ProcessId { get; }
        public List<EraserEffect> Effects { get; } = new List<EraserEffect>();

        public bool CaptureOriginalRegion(out string? error)
        {
            error = null;
            IntPtr region = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            int type = NativeMethods.GetWindowRgn(Handle, region);
            if (type == NativeMethods.RGN_ERROR)
            {
                NativeMethods.DeleteObject(region);
                _hasOriginalRegion = false;
                _originalRegion = IntPtr.Zero;
                return true;
            }

            NativeMethods.DeleteObject(region);
            error = "该窗口已有自定义形状，暂不支持橡皮，以免破坏原形状。";
            return false;
        }

        public bool RecomputeWindowRegion(out string? error)
        {
            error = null;
            if (!EnsureSystemBackdropDisabled(out error))
            {
                return false;
            }

            IntPtr baseRegion = CreateBaseRegion();
            if (baseRegion == IntPtr.Zero)
            {
                error = "无法读取窗口形状。";
                return false;
            }

            IntPtr holes = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            try
            {
                foreach (EraserEffect effect in Effects)
                {
                    foreach (EraserStroke stroke in effect.Strokes)
                    {
                        int radius = Math.Max(1, stroke.Diameter / 2);
                        int scaledRadius = Math.Max(1, (int)Math.Round(radius * _regionScale));
                        foreach (Point point in stroke.Points)
                        {
                            int cx = (int)Math.Round(point.X * _regionScale);
                            int cy = (int)Math.Round(point.Y * _regionScale);
                            IntPtr ellipse = NativeMethods.CreateEllipticRgn(
                                cx - scaledRadius,
                                cy - scaledRadius,
                                cx + scaledRadius,
                                cy + scaledRadius);
                            if (ellipse == IntPtr.Zero)
                            {
                                continue;
                            }

                            NativeMethods.CombineRgn(holes, holes, ellipse, NativeMethods.RGN_OR);
                            NativeMethods.DeleteObject(ellipse);
                        }
                    }
                }

                IntPtr result = NativeMethods.CreateRectRgn(0, 0, 0, 0);
                if (NativeMethods.CombineRgn(
                        result,
                        baseRegion,
                        holes,
                        NativeMethods.RGN_DIFF) == NativeMethods.RGN_ERROR)
                {
                    NativeMethods.DeleteObject(result);
                    error = "无法计算窗口擦除区域。";
                    return false;
                }

                int applied = NativeMethods.SetWindowRgn(Handle, result, true);
                if (applied == 0)
                {
                    NativeMethods.DeleteObject(result);
                    error = "无法修改窗口形状。";
                    return false;
                }

                return true;
            }
            finally
            {
                NativeMethods.DeleteObject(baseRegion);
                NativeMethods.DeleteObject(holes);
            }
        }

        public void RestoreOriginalRegion()
        {
            if (!NativeMethods.IsWindow(Handle))
            {
                return;
            }

            if (!_hasOriginalRegion)
            {
                NativeMethods.SetWindowRgn(Handle, IntPtr.Zero, true);
                return;
            }

            IntPtr copy = NativeMethods.CreateRectRgn(0, 0, 0, 0);
            NativeMethods.CombineRgn(copy, _originalRegion, IntPtr.Zero, NativeMethods.RGN_COPY);
            if (NativeMethods.SetWindowRgn(Handle, copy, true) == 0)
            {
                NativeMethods.DeleteObject(copy);
            }
        }

        private IntPtr CreateBaseRegion()
        {
            if (_hasOriginalRegion)
            {
                IntPtr copy = NativeMethods.CreateRectRgn(0, 0, 0, 0);
                NativeMethods.CombineRgn(copy, _originalRegion, IntPtr.Zero, NativeMethods.RGN_COPY);
                return copy;
            }

            if (!NativeMethods.GetWindowRect(Handle, out NativeMethods.RECT rect))
            {
                return IntPtr.Zero;
            }

            return NativeMethods.CreateRectRgn(
                0,
                0,
                (int)Math.Round((rect.Right - rect.Left) * _regionScale),
                (int)Math.Round((rect.Bottom - rect.Top) * _regionScale));
        }

        private bool EnsureSystemBackdropDisabled(out string? error)
        {
            error = null;
            if (_backdropTypeRead)
            {
                int none = NativeMethods.DWMSBT_NONE;
                int hr = NativeMethods.DwmSetWindowAttributeInt(
                    _hwnd,
                    NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE,
                    ref none,
                    sizeof(int));
                if (hr == 0)
                {
                    _backdropSuppressed = true;
                }
                else if (_originalBackdropType >= 2)
                {
                    // The window asked for an explicit system backdrop and we
                    // could not turn it off. Refuse the operation rather than
                    // leaving a blurred "hole" that looks transparent but is not.
                    error = "该窗口使用了系统背景效果，暂时无法关闭，孔洞无法完全透明。";
                    return false;
                }
            }

            if (_micaEffectRead && _originalMicaEffect != 0)
            {
                int off = 0;
                if (NativeMethods.DwmSetWindowAttributeInt(
                        _hwnd,
                        NativeMethods.DWMWA_MICA_EFFECT,
                        ref off,
                        sizeof(int)) != 0)
                {
                    error = "该窗口使用了旧版云母背景，暂时无法关闭，孔洞无法完全透明。";
                    return false;
                }
            }

            return true;
        }

        private void RestoreSystemBackdrop()
        {
            if (!NativeMethods.IsWindow(_hwnd))
            {
                return;
            }

            if (_backdropTypeRead && _backdropSuppressed)
            {
                int original = _originalBackdropType;
                NativeMethods.DwmSetWindowAttributeInt(
                    _hwnd,
                    NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE,
                    ref original,
                    sizeof(int));
                _backdropSuppressed = false;
            }

            if (_micaEffectRead && _originalMicaEffect != 0)
            {
                int original = _originalMicaEffect;
                NativeMethods.DwmSetWindowAttributeInt(
                    _hwnd,
                    NativeMethods.DWMWA_MICA_EFFECT,
                    ref original,
                    sizeof(int));
            }
        }

        public void Dispose()
        {
            RestoreSystemBackdrop();

            if (_hasOriginalRegion && _originalRegion != IntPtr.Zero)
            {
                NativeMethods.DeleteObject(_originalRegion);
                _originalRegion = IntPtr.Zero;
                _hasOriginalRegion = false;
            }
        }
    }
}
