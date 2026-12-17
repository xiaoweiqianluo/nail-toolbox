using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using Nail.Services;
using Nail.UI;

namespace Nail.Tools
{
    public sealed class ScissorsTool : ITool
    {
        private readonly WindowEnumerator _windowEnumerator;
        private readonly ScissorsManager _scissorsManager;
        private readonly EraserManager _eraserManager;
        private readonly Cursor _cursor;
        private SelectionOverlayWindow? _overlay;
        private CutEditorWindow? _editor;
        private WindowTarget? _target;
        private IReadOnlyList<CutLine>? _pendingLines;
        private WindowTarget? _cutTarget;

        public string Id => "scissors";
        public string DisplayName => "剪刀";
        public string? MenuIconResource => "Assets/scissors_tool.png";
        public bool IsActive => _overlay != null || _editor != null;

        public ScissorsTool(
            WindowEnumerator windowEnumerator,
            ScissorsManager scissorsManager,
            EraserManager eraserManager)
        {
            _windowEnumerator = windowEnumerator;
            _scissorsManager = scissorsManager;
            _eraserManager = eraserManager;
            _cursor = LoadScissorsCursor();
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
                    "剪刀已就绪",
                    "  ·  单击要裁切的窗口  ·  右键 / Esc 取消");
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
                    "无法进入剪刀选择模式：\n" + ex.Message,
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
                    "这个窗口已经有剪刀状态。\n请先在后台面板关闭原状态。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (_eraserManager.HasEffects(target.Handle))
            {
                MessageBox.Show(
                    "这个窗口有橡皮状态，暂时不能再用剪刀。\n请先关闭它的橡皮状态。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            OpenCutEditor(target);
        }

        private void OpenCutEditor(WindowTarget target)
        {
            try
            {
                _cutTarget = target;
                _pendingLines = null;
                var editor = new CutEditorWindow(target, _cursor);
                _editor = editor;
                editor.Confirmed += OnCutConfirmed;
                editor.Cancelled += OnCutCancelled;
                editor.Closed += OnCutEditorClosed;
                editor.Show();
            }
            catch (Exception ex)
            {
                _editor = null;
                _cutTarget = null;
                MessageBox.Show(
                    "无法打开裁切编辑器：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OnCutConfirmed(IReadOnlyList<CutLine> lines)
        {
            _pendingLines = lines;
        }

        private void OnCutCancelled()
        {
            _pendingLines = null;
        }

        private void OnCutEditorClosed(object? sender, EventArgs e)
        {
            if (_editor == null)
            {
                return;
            }

            _editor.Confirmed -= OnCutConfirmed;
            _editor.Cancelled -= OnCutCancelled;
            _editor.Closed -= OnCutEditorClosed;
            _editor = null;

            WindowTarget? target = _cutTarget;
            IReadOnlyList<CutLine>? lines = _pendingLines;
            _cutTarget = null;
            _pendingLines = null;
            if (target == null || lines == null || lines.Count == 0)
            {
                return;
            }

            if (!_scissorsManager.CreateEffect(target, lines, out string? error))
            {
                MessageBox.Show(
                    "无法裁切这个窗口：\n" + (error ?? "未知错误") + "\n源窗口保持不变。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private static Cursor LoadScissorsCursor()
        {
            try
            {
                return AssetLoader.LoadCursor("Assets/scissors.cur");
            }
            catch
            {
                return Cursors.Cross;
            }
        }
    }
}
