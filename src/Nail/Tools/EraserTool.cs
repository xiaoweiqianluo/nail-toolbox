using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Nail.Services;
using Nail.UI;

namespace Nail.Tools
{
    public sealed class EraserTool : ITool
    {
        private readonly WindowEnumerator _windowEnumerator;
        private readonly EraserManager _eraserManager;
        private readonly ScissorsManager _scissorsManager;
        private readonly Cursor _cursor;
        private SelectionOverlayWindow? _overlay;
        private EraserEditorWindow? _editor;
        private WindowTarget? _target;
        private IReadOnlyList<EraserStroke>? _pendingStrokes;
        private WindowTarget? _editTarget;

        public string Id => "eraser";
        public string DisplayName => "橡皮";
        public string? MenuIconResource => "Assets/eraser_tool.png";
        public bool IsActive => _overlay != null || _editor != null;

        public EraserTool(
            WindowEnumerator windowEnumerator,
            EraserManager eraserManager,
            ScissorsManager scissorsManager)
        {
            _windowEnumerator = windowEnumerator;
            _eraserManager = eraserManager;
            _scissorsManager = scissorsManager;
            _cursor = LoadEraserCursor();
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
                    "橡皮已就绪",
                    "  ·  单击要擦除的窗口  ·  右键 / Esc 取消");
                _overlay = overlay;
                _target = null;
                overlay.TargetSelected += OnTargetSelected;
                overlay.Cancelled += OnSelectionCancelled;
                overlay.Closed += OnSelectionClosed;
                overlay.Show();
            }
            catch (Exception ex)
            {
                _overlay = null;
                MessageBox.Show(
                    "无法进入橡皮选择模式：\n" + ex.Message,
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
            _target = target;
        }

        private void OnSelectionCancelled()
        {
            _target = null;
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

            WindowTarget? target = _target;
            _target = null;
            if (target == null)
            {
                return;
            }

            if (_scissorsManager.HasEffect(target.Handle))
            {
                MessageBox.Show(
                    "这个窗口有剪刀状态，暂时不能再用橡皮。\n请先在后台面板关闭它的剪刀状态。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            OpenEditor(target);
        }

        private void OpenEditor(WindowTarget target)
        {
            try
            {
                _editTarget = target;
                _pendingStrokes = null;
                var editor = new EraserEditorWindow(target, _cursor);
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
                MessageBox.Show(
                    "无法打开橡皮编辑器：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OnEditorConfirmed(IReadOnlyList<EraserStroke> strokes)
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
            IReadOnlyList<EraserStroke>? strokes = _pendingStrokes;
            _editTarget = null;
            _pendingStrokes = null;
            if (target == null || strokes == null || strokes.Count == 0)
            {
                return;
            }

            if (!_eraserManager.CreateEffect(target, strokes, out string? error))
            {
                MessageBox.Show(
                    "无法应用橡皮状态：\n" + (error ?? "未知错误") + "\n源窗口保持不变。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private static Cursor LoadEraserCursor()
        {
            try
            {
                return AssetLoader.LoadCursor("Assets/eraser.cur");
            }
            catch
            {
                return Cursors.Cross;
            }
        }
    }
}
