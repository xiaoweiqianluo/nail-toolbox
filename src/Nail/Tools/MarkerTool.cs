using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Nail.Interop;
using Nail.Services;
using Nail.UI;

namespace Nail.Tools
{
    public sealed class MarkerTool : ITool
    {
        private readonly WindowEnumerator _windowEnumerator;
        private readonly MarkerManager _markerManager;
        private readonly Cursor _cursor;
        private SelectionOverlayWindow? _overlay;
        private MarkerEditorWindow? _editor;
        private WindowTarget? _selectedTarget;
        private WindowTarget? _editTarget;
        private IReadOnlyList<MarkerStroke>? _pendingStrokes;

        public string Id => "marker";
        public string DisplayName => "记号笔";
        public string? MenuIconResource => "Assets/marker_tool.png";
        public bool IsActive => _overlay != null || _editor != null;

        public MarkerTool(WindowEnumerator windowEnumerator, MarkerManager markerManager)
        {
            _windowEnumerator = windowEnumerator;
            _markerManager = markerManager;
            _cursor = LoadMarkerCursor();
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
                    "记号笔已就绪",
                    "  ·  单击要标注的窗口  ·  右键 / Esc 取消");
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
                    "无法进入记号笔选择模式：\n" + ex.Message,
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

            // The marker editor is full-screen and topmost. Bring the chosen window
            // to the front of its band first so the editor shows the actual target,
            // and so the final owned annotation is immediately visible above it.
            RaiseTarget(target.Handle);
            OpenEditor(target);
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

        private void OpenEditor(WindowTarget target)
        {
            try
            {
                _editTarget = target;
                _pendingStrokes = null;
                var editor = new MarkerEditorWindow(target, _cursor);
                _editor = editor;
                editor.Confirmed += OnEditorConfirmed;
                editor.Cancelled += OnEditorCancelled;
                editor.Closed += OnEditorClosed;
                editor.Show();
            }
            catch (Exception ex)
            {
                _editor = null;
                _editTarget = null;
                _pendingStrokes = null;
                MessageBox.Show(
                    "无法打开记号笔编辑器：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OnEditorConfirmed(IReadOnlyList<MarkerStroke> strokes)
        {
            _pendingStrokes = strokes;
        }

        private void OnEditorCancelled()
        {
            _pendingStrokes = null;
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

            WindowTarget? target = _editTarget;
            IReadOnlyList<MarkerStroke>? strokes = _pendingStrokes;
            _editTarget = null;
            _pendingStrokes = null;
            if (target == null || strokes == null || strokes.Count == 0)
            {
                return;
            }

            if (!_markerManager.CreateEffect(target, strokes, out string? error))
            {
                MessageBox.Show(
                    "无法添加记号笔标注：\n" + (error ?? "未知错误"),
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private static Cursor LoadMarkerCursor()
        {
            try
            {
                return AssetLoader.LoadCursor("Assets/marker.cur");
            }
            catch
            {
                return Cursors.Cross;
            }
        }
    }
}
