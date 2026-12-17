using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;

namespace Nail.Services
{
    public sealed class PinnedWindowManager : IDisposable
    {
        private readonly DispatcherTimer _guardTimer;
        private readonly PanelItemStore _panelItems;
        private readonly Dictionary<IntPtr, PanelItem> _panelItemByHandle = new Dictionary<IntPtr, PanelItem>();
        private bool _disposed;

        public ObservableCollection<PinnedWindow> PinnedWindows { get; } = new ObservableCollection<PinnedWindow>();
        public Func<IntPtr>? TopmostAnchorProvider { get; set; }

        public PinnedWindowManager(PanelItemStore panelItems)
        {
            _panelItems = panelItems;
            _guardTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(300),
            };
            _guardTimer.Tick += (_, _) => Guard();
            _guardTimer.Start();
        }

        public bool TryPinWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            {
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId == 0 || processId == (uint)Environment.ProcessId)
            {
                return false;
            }

            PinnedWindow? existing = PinnedWindows.FirstOrDefault(w => w.Handle == hwnd);
            if (existing != null)
            {
                if (!_panelItemByHandle.ContainsKey(hwnd))
                {
                    AddPanelItem(existing);
                }

                if (!WindowInfo.IsTopmost(hwnd))
                {
                    return SetTopmost(hwnd);
                }

                return true;
            }

            bool originallyTopmost = WindowInfo.IsTopmost(hwnd);
            if (!originallyTopmost && !SetTopmost(hwnd))
            {
                return false;
            }

            int pid = (int)processId;
            string title = WindowInfo.GetDisplayTitle(hwnd, pid);
            string processName = WindowInfo.GetProcessName(pid);
            var item = new PinnedWindow(hwnd, pid, title, processName, originallyTopmost);
            PinnedWindows.Add(item);
            AddPanelItem(item);
            return true;
        }

        public void Unpin(PinnedWindow item)
        {
            if (!PinnedWindows.Contains(item))
            {
                return;
            }

            if (!item.WasOriginallyTopmost && NativeMethods.IsWindow(item.Handle))
            {
                NativeMethods.GetWindowThreadProcessId(item.Handle, out uint processId);
                if ((int)processId == item.ProcessId && WindowInfo.IsTopmost(item.Handle))
                {
                    NativeMethods.SetWindowPos(
                        item.Handle,
                        NativeMethods.HWND_NOTOPMOST,
                        0,
                        0,
                        0,
                        0,
                        NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                }
            }

            PinnedWindows.Remove(item);
            RemovePanelItem(item);
        }

        public void UnpinAll()
        {
            foreach (PinnedWindow item in PinnedWindows.ToList())
            {
                Unpin(item);
            }
        }

        private void Guard()
        {
            if (_disposed)
            {
                return;
            }

            foreach (PinnedWindow item in PinnedWindows.ToList())
            {
                if (!NativeMethods.IsWindow(item.Handle))
                {
                    PinnedWindows.Remove(item);
                    RemovePanelItem(item);
                    continue;
                }

                NativeMethods.GetWindowThreadProcessId(item.Handle, out uint processId);
                if ((int)processId != item.ProcessId)
                {
                    PinnedWindows.Remove(item);
                    RemovePanelItem(item);
                    continue;
                }

                if (!WindowInfo.IsTopmost(item.Handle))
                {
                    SetTopmost(item.Handle);
                }

                string title = WindowInfo.GetDisplayTitle(item.Handle, item.ProcessId);
                if (!string.Equals(title, item.Title, StringComparison.Ordinal))
                {
                    item.UpdateTitle(title);
                    if (_panelItemByHandle.TryGetValue(item.Handle, out PanelItem? panelItem))
                    {
                        panelItem.Update(title, item.DetailText);
                    }
                }
            }
        }

        private void AddPanelItem(PinnedWindow item)
        {
            if (_panelItemByHandle.ContainsKey(item.Handle))
            {
                return;
            }

            PanelItem panelItem = _panelItems.Add(
                "nail",
                "nail_tool.png",
                item.Title,
                item.DetailText,
                () => Unpin(item),
                item);
            _panelItemByHandle[item.Handle] = panelItem;
        }

        private void RemovePanelItem(PinnedWindow item)
        {
            if (_panelItemByHandle.TryGetValue(item.Handle, out PanelItem? panelItem))
            {
                _panelItemByHandle.Remove(item.Handle);
                _panelItems.Remove(panelItem);
            }
        }

        private bool SetTopmost(IntPtr hwnd)
        {
            const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE;
            bool result = NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                flags);

            if (!result)
            {
                return false;
            }

            // The panel must stay above every pinned window. Insert our window
            // immediately below the panel instead of on top of the whole
            // topmost band.
            IntPtr anchor = TopmostAnchorProvider?.Invoke() ?? IntPtr.Zero;
            if (anchor != IntPtr.Zero && anchor != hwnd)
            {
                NativeMethods.SetWindowPos(hwnd, anchor, 0, 0, 0, 0, flags);
            }

            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _guardTimer.Stop();
        }
    }
}
