using System;
using System.Windows.Interop;
using Nail.Interop;

namespace Nail.Services
{
    public sealed class GlobalHotkey : IDisposable
    {
        private const int HotkeyId = 0x4E41;
        private readonly HwndSource _source;
        private readonly HwndSourceHook _hook;
        private bool _disposed;

        public bool IsRegistered { get; }
        public event Action? Pressed;

        public GlobalHotkey()
        {
            var parameters = new HwndSourceParameters("Nail.HotkeySink")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
            };

            _source = new HwndSource(parameters);
            _hook = WndProc;
            _source.AddHook(_hook);
            IsRegistered = NativeMethods.RegisterHotKey(
                _source.Handle,
                HotkeyId,
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                NativeMethods.VK_N);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
            {
                handled = true;
                Pressed?.Invoke();
            }

            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (IsRegistered)
            {
                NativeMethods.UnregisterHotKey(_source.Handle, HotkeyId);
            }

            _source.RemoveHook(_hook);
            _source.Dispose();
        }
    }
}
