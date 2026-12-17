using System;
using System.Windows;
using System.Windows.Input;
using Nail.Interop;
using Nail.Services;
using Nail.UI;

namespace Nail.Tools
{
    public sealed class DeformTool : ITool
    {
        private readonly WindowEnumerator _windowEnumerator;
        private readonly DeformManager _deformManager;
        private readonly Cursor _cursor;
        private SelectionOverlayWindow? _overlay;
        private DeformEditorWindow? _editor;
        private WindowTarget? _selectedTarget;
        private DeformSession? _session;
        private bool _confirmed;

        public string Id => "deform";
        public string DisplayName => "变形";
        public string? MenuIconResource => "Assets/deform_tool.png";
        public bool IsActive => _overlay != null || _editor != null;

        public DeformTool(WindowEnumerator windowEnumerator, DeformManager deformManager)
        {
            _windowEnumerator = windowEnumerator;
            _deformManager = deformManager;
            _cursor = LoadDeformCursor();
        }

        public void Activate()
        {
            if (IsActive)
            {
                return;
            }

            try
            {
                var overlay = new SelectionOverlayWindow(
                    _windowEnumerator,
                    _cursor,
                    "变形已就绪",
                    "  ·  单击要变形的窗口  ·  右键 / Esc 取消");
                _overlay = overlay;
                _selectedTarget = null;
                overlay.TargetSelected += OnTargetSelected;
                overlay.Cancelled += OnSelectionCancelled;
                overlay.Closed += OnSelectionClosed;
                overlay.Show();
            }
            catch (Exception ex)
            {
                _overlay = null;
                _selectedTarget = null;
                MessageBox.Show(
                    "无法进入变形选择模式：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        public void Deactivate()
        {
            _overlay?.Close();
            _editor?.Close();
        }

        private void OnTargetSelected(WindowTarget target)
        {
            _selectedTarget = target;
        }

        private void OnSelectionCancelled()
        {
            _selectedTarget = null;
        }

        private void OnSelectionClosed(object? sender, EventArgs e)
        {
            if (_overlay == null)
            {
                return;
            }

            _overlay.TargetSelected -= OnTargetSelected;
            _overlay.Cancelled -= OnSelectionCancelled;
            _overlay.Closed -= OnSelectionClosed;
            _overlay = null;

            WindowTarget? target = _selectedTarget;
            _selectedTarget = null;
            if (target == null)
            {
                return;
            }

            RaiseTarget(target.Handle);
            OpenEditor(target);
        }

        private void OpenEditor(WindowTarget target)
        {
            DeformSession? session = _deformManager.Begin(target, out string? error);
            if (session == null)
            {
                MessageBox.Show(
                    "无法开始变形：\n" + (error ?? "未知错误"),
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                _session = session;
                _confirmed = false;
                var editor = new DeformEditorWindow(session, _cursor);
                _editor = editor;
                editor.Confirmed += OnEditorConfirmed;
                editor.Cancelled += OnEditorCancelled;
                editor.Closed += OnEditorClosed;
                editor.Show();
            }
            catch (Exception ex)
            {
                _editor = null;
                _session = null;
                _confirmed = false;
                _deformManager.CancelPreview(session);
                MessageBox.Show(
                    "无法打开变形编辑器：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OnEditorConfirmed()
        {
            _confirmed = true;
        }

        private void OnEditorCancelled()
        {
            _confirmed = false;
        }

        private void OnEditorClosed(object? sender, EventArgs e)
        {
            if (_editor == null)
            {
                return;
            }

            _editor.Confirmed -= OnEditorConfirmed;
            _editor.Cancelled -= OnEditorCancelled;
            _editor.Closed -= OnEditorClosed;
            _editor = null;

            DeformSession? session = _session;
            bool confirmed = _confirmed;
            _session = null;
            _confirmed = false;
            if (session == null)
            {
                return;
            }

            if (!confirmed)
            {
                _deformManager.CancelPreview(session);
                return;
            }

            if (!_deformManager.Commit(session, out string? error))
            {
                _deformManager.CancelPreview(session);
                MessageBox.Show(
                    "无法应用变形：\n" + (error ?? "未知错误"),
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private static void RaiseTarget(IntPtr hwnd)
        {
            if (!NativeMethods.IsWindow(hwnd))
            {
                return;
            }

            uint targetThread = NativeMethods.GetWindowThreadProcessId(hwnd, out _);
            uint currentThread = NativeMethods.GetCurrentThreadId();
            NativeMethods.AttachThreadInput(currentThread, targetThread, true);
            try
            {
                NativeMethods.SetForegroundWindow(hwnd);
            }
            finally
            {
                NativeMethods.AttachThreadInput(currentThread, targetThread, false);
            }

            NativeMethods.SetWindowPos(
                hwnd,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        private static Cursor LoadDeformCursor()
        {
            try
            {
                return AssetLoader.LoadCursor("Assets/deform.cur");
            }
            catch
            {
                return Cursors.Cross;
            }
        }
    }
}
