using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Nail.Interop;

namespace Nail.Services
{
    internal static class WindowInfo
    {
        public static string GetWindowTitle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            {
                return string.Empty;
            }

            int length = NativeMethods.GetWindowTextLength(hwnd);
            if (length <= 0)
            {
                return string.Empty;
            }

            int capacity = Math.Min(length + 1, 1024);
            var buffer = new StringBuilder(capacity);
            NativeMethods.GetWindowText(hwnd, buffer, buffer.Capacity);
            return buffer.ToString().Trim();
        }

        public static string GetWindowClass(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
            {
                return string.Empty;
            }

            var buffer = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, buffer, buffer.Capacity);
            return buffer.ToString();
        }

        public static string GetProcessName(int processId)
        {
            try
            {
                using (var process = Process.GetProcessById(processId))
                {
                    return string.IsNullOrWhiteSpace(process.ProcessName) ? "未知进程" : process.ProcessName;
                }
            }
            catch
            {
                return "未知进程";
            }
        }

        public static string GetDisplayTitle(IntPtr hwnd, int processId)
        {
            string title = GetWindowTitle(hwnd);
            if (!string.IsNullOrWhiteSpace(title))
            {
                return title;
            }

            string processName = GetProcessName(processId);
            return string.IsNullOrWhiteSpace(processName) ? "未命名窗口" : processName;
        }

        public static bool IsTopmost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            {
                return false;
            }

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            return (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
        }

        public static bool TryGetBounds(IntPtr hwnd, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            {
                return false;
            }

            NativeMethods.RECT rect;
            int hr = NativeMethods.DwmGetWindowAttributeRect(
                hwnd,
                NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
                out rect,
                Marshal.SizeOf<NativeMethods.RECT>());
            if (hr != 0 && !NativeMethods.GetWindowRect(hwnd, out rect))
            {
                return false;
            }

            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return false;
            }

            bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return true;
        }
    }
}
