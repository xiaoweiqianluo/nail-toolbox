using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;
using Nail.UI;

namespace Nail.Services
{
    public sealed class MarkerManager : IDisposable
    {
        private readonly PanelItemStore _panelItems;
        private readonly List<MarkerEffect> _effects = new List<MarkerEffect>();
        private readonly DispatcherTimer _followTimer;
        private bool _disposed;

        public MarkerManager(PanelItemStore panelItems)
        {
            _panelItems = panelItems;
            _followTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16),
            };
            _followTimer.Tick += (_, _) => FollowTargets();
        }

        public bool CreateEffect(
            WindowTarget target,
            IReadOnlyList<MarkerStroke> strokes,
            out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "程序正在退出。";
                return false;
            }

            if (strokes.Count == 0)
            {
                error = "没有可显示的标记。";
                return false;
            }

            if (!NativeMethods.IsWindow(target.Handle)
                || !WindowInfo.TryGetBounds(target.Handle, out Rectangle bounds))
            {
                error = "目标窗口已经不可用。";
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(target.Handle, out uint processId);
            if (processId == 0 || (int)processId != target.ProcessId)
            {
                error = "目标窗口已经不可用。";
                return false;
            }

            bool topmost = WindowInfo.IsTopmost(target.Handle);
            MarkerOverlayWindow overlay;
            try
            {
                overlay = new MarkerOverlayWindow(target.Handle, strokes, bounds, topmost);
            }
            catch (Exception ex)
            {
                error = "无法创建标注层：" + ex.Message;
                return false;
            }

            var effect = new MarkerEffect(
                target.Handle,
                target.ProcessId,
                string.IsNullOrWhiteSpace(target.Title) ? "窗口" : target.Title,
                strokes)
            {
                Overlay = overlay,
            };
            _effects.Add(effect);
            overlay.Closed += (_, _) => RemoveClosedEffect(effect);

            try
            {
                overlay.Show();
            }
            catch (Exception ex)
            {
                _effects.Remove(effect);
                effect.Overlay = null;
                try
                {
                    overlay.Close();
                }
                catch
                {
                }

                error = "无法显示标注层：" + ex.Message;
                return false;
            }

            if (!_effects.Contains(effect))
            {
                error = "目标窗口已经不可用。";
                return false;
            }

            effect.PanelItem = _panelItems.Add(
                "marker",
                "marker_tool.png",
                effect.TargetTitle,
                $"记号笔 · {strokes.Count} 笔",
                () => CloseEffect(effect),
                effect);
            if (!_followTimer.IsEnabled)
            {
                _followTimer.Start();
            }

            return true;
        }

        public void CloseEffect(MarkerEffect effect)
        {
            if (!_effects.Remove(effect))
            {
                return;
            }

            RemovePanelItem(effect);
            MarkerOverlayWindow? overlay = effect.Overlay;
            effect.Overlay = null;
            if (overlay != null)
            {
                try
                {
                    overlay.Close();
                }
                catch
                {
                }
            }

            if (_effects.Count == 0)
            {
                _followTimer.Stop();
            }
        }

        public void CloseAll()
        {
            foreach (MarkerEffect effect in _effects.ToList())
            {
                CloseEffect(effect);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _followTimer.Stop();
            CloseAll();
        }

        private void FollowTargets()
        {
            if (_disposed)
            {
                return;
            }

            foreach (MarkerEffect effect in _effects.ToList())
            {
                if (!NativeMethods.IsWindow(effect.TargetHandle))
                {
                    CloseEffect(effect);
                    continue;
                }

                NativeMethods.GetWindowThreadProcessId(effect.TargetHandle, out uint processId);
                if (processId == 0 || (int)processId != effect.ProcessId)
                {
                    CloseEffect(effect);
                    continue;
                }

                // The system hides owned windows while their owner is minimized.
                // Leave placement alone until the owner is restored.
                if (NativeMethods.IsIconic(effect.TargetHandle))
                {
                    continue;
                }

                if (!WindowInfo.TryGetBounds(effect.TargetHandle, out Rectangle bounds))
                {
                    continue;
                }

                effect.Overlay?.UpdateTargetPlacement(bounds, WindowInfo.IsTopmost(effect.TargetHandle));
            }
        }

        private void RemoveClosedEffect(MarkerEffect effect)
        {
            if (!_effects.Remove(effect))
            {
                return;
            }

            effect.Overlay = null;
            RemovePanelItem(effect);
            if (_effects.Count == 0)
            {
                _followTimer.Stop();
            }
        }

        private void RemovePanelItem(MarkerEffect effect)
        {
            if (effect.PanelItem != null)
            {
                _panelItems.Remove(effect.PanelItem);
                effect.PanelItem = null;
            }
        }
    }

    public sealed class MarkerEffect
    {
        public MarkerEffect(
            IntPtr targetHandle,
            int processId,
            string targetTitle,
            IReadOnlyList<MarkerStroke> strokes)
        {
            TargetHandle = targetHandle;
            ProcessId = processId;
            TargetTitle = targetTitle;
            Strokes = strokes;
        }

        public IntPtr TargetHandle { get; }
        public int ProcessId { get; }
        public string TargetTitle { get; }
        public IReadOnlyList<MarkerStroke> Strokes { get; }
        public MarkerOverlayWindow? Overlay { get; set; }
        public PanelItem? PanelItem { get; set; }
    }
}
