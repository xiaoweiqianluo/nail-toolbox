using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Nail.Services;
using Nail.UI;

namespace Nail.Tools
{
    public sealed class NailTool : ITool
    {
        private readonly PinnedWindowManager _pinnedWindows;
        private readonly WindowEnumerator _windowEnumerator;
        private readonly Cursor _cursor;
        private SelectionOverlayWindow? _overlay;
        private bool _pinFailed;

        public string Id => "nail";
        public string DisplayName => "钉子";
        public string? MenuIconResource => "Assets/nail_tool.png";
        public bool IsActive => _overlay != null;

        public NailTool(PinnedWindowManager pinnedWindows, WindowEnumerator windowEnumerator)
        {
            _pinnedWindows = pinnedWindows;
            _windowEnumerator = windowEnumerator;
            _cursor = LoadNailCursor();
        }

        public void Activate()
        {
            if (_overlay != null)
            {
                return;
            }

            try
            {
                var overlay = new SelectionOverlayWindow(
                    _windowEnumerator,
                    _cursor,
                    "钉子已就绪",
                    "  ·  单击窗口置顶  ·  右键 / Esc 取消");
                _overlay = overlay;
                overlay.TargetSelected += OnTargetSelected;
                overlay.Cancelled += OnCancelled;
                overlay.Closed += OnOverlayClosed;
                overlay.Show();
            }
            catch (Exception ex)
            {
                _overlay = null;
                MessageBox.Show(
                    "无法进入钉子选择模式：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        public void Deactivate()
        {
            _overlay?.Close();
        }

        private void OnTargetSelected(WindowTarget target)
        {
            _pinFailed = !_pinnedWindows.TryPinWindow(target.Handle);
        }

        private void OnCancelled()
        {
            _pinFailed = false;
        }

        private void OnOverlayClosed(object? sender, EventArgs e)
        {
            if (_overlay == null)
            {
                return;
            }

            _overlay.TargetSelected -= OnTargetSelected;
            _overlay.Cancelled -= OnCancelled;
            _overlay.Closed -= OnOverlayClosed;
            _overlay = null;

            if (_pinFailed)
            {
                _pinFailed = false;
                Application.Current?.Dispatcher.BeginInvoke(
                    DispatcherPriority.Normal,
                    new Action(() =>
                    {
                        MessageBox.Show(
                            "无法置顶这个窗口。\n它可能需要更高的权限，或者已经不可用。",
                            "钉子",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }));
            }
        }

        private static Cursor LoadNailCursor()
        {
            try
            {
                return AssetLoader.LoadCursor("Assets/nail.cur");
            }
            catch
            {
                return Cursors.Cross;
            }
        }
    }
}
