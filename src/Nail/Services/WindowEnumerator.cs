using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Nail.Interop;

namespace Nail.Services
{
    public sealed record WindowTarget(
        IntPtr Handle,
        Rectangle Bounds,
        string Title,
        string ClassName,
        int ProcessId);

    public sealed class WindowEnumerator
    {
        private static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman",
            "WorkerW",
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "tooltips_class32",
            "#32768",
            "Windows.UI.Core.CoreWindow",
            "ImmersiveShell",
        };

        private readonly uint _ownProcessId = (uint)Environment.ProcessId;

        public WindowTarget? FindAt(Point screenPoint)
        {
            IntPtr hwnd = NativeMethods.GetTopWindow(IntPtr.Zero);
            while (hwnd != IntPtr.Zero)
            {
                if (NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd))
                {
                    NativeMethods.GetWindowThreadProcessId(hwnd, out uint processId);
                    if (processId != 0 && processId != _ownProcessId)
                    {
                        string className = WindowInfo.GetWindowClass(hwnd);
                        if (!IgnoredClasses.Contains(className)
                            && (NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64() & NativeMethods.WS_EX_TRANSPARENT) == 0
                            && !IsFullyTransparentLayered(hwnd)
                            && TryGetBounds(hwnd, out NativeMethods.RECT rect)
                            && screenPoint.X >= rect.Left
                            && screenPoint.X < rect.Right
                            && screenPoint.Y >= rect.Top
                            && screenPoint.Y < rect.Bottom
                            && !IsCloaked(hwnd))
                        {
                            string title = WindowInfo.GetWindowTitle(hwnd);
                            return new WindowTarget(
                                hwnd,
                                Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom),
                                title,
                                className,
                                (int)processId);
                        }
                    }
                }

                hwnd = NativeMethods.GetWindow(hwnd, NativeMethods.GW_HWNDNEXT);
            }

            return null;
        }

        private static bool TryGetBounds(IntPtr hwnd, out NativeMethods.RECT rect)
        {
            int hr = NativeMethods.DwmGetWindowAttributeRect(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                Marshal.SizeOf<NativeMethods.RECT>());

            if (hr != 0)
            {
                if (!NativeMethods.GetWindowRect(hwnd, out rect))
                {
                    rect = default;
                    return false;
                }
            }

            return rect.Right > rect.Left && rect.Bottom > rect.Top;
        }

        private static bool IsCloaked(IntPtr hwnd)
        {
            int hr = NativeMethods.DwmGetWindowAttributeInt(
                hwnd,
                NativeMethods.DWMWA_CLOAKED,
                out int cloaked,
                sizeof(int));
            return hr == 0 && cloaked != 0;
        }

        private static bool IsFullyTransparentLayered(IntPtr hwnd)
        {
            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((exStyle & NativeMethods.WS_EX_LAYERED) == 0)
            {
                return false;
            }

            // Some utilities and input-method side panels keep a full-screen,
            // topmost, WS_EX_LAYERED helper window at alpha 0. Windows skips it
            // for painting and hit-testing, so the window picker must skip it
            // too; otherwise it becomes the topmost "target" under every point.
            if (!NativeMethods.GetLayeredWindowAttributes(hwnd, out _, out byte alpha, out uint flags))
            {
                return false;
            }

            return (flags & NativeMethods.LWA_ALPHA) != 0 && alpha == 0;
        }
    }
}
