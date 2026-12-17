using System;
using System.Collections.Generic;
using System.Linq;
using Nail.Models;

namespace Nail.Services
{
    public sealed class DeformManager : IDisposable
    {
        private readonly PanelItemStore _panelItems;
        private readonly List<DeformSession> _sessions = new List<DeformSession>();
        private bool _disposed;

        public DeformManager(PanelItemStore panelItems)
        {
            _panelItems = panelItems;
        }

        public DeformSession? Begin(WindowTarget target, out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "程序正在退出。";
                return null;
            }

            if (_sessions.Any(session => session.TargetHandle == target.Handle))
            {
                error = "这个窗口已经有变形状态。\n请先在后台面板关闭原状态。";
                return null;
            }

            var session = new DeformSession(target);
            if (!session.Start(out error))
            {
                session.Dispose();
                return null;
            }

            _sessions.Add(session);
            session.Terminated += () => OnSessionTerminated(session);
            return session;
        }

        public bool Commit(DeformSession session, out string? error)
        {
            error = null;
            if (_disposed)
            {
                error = "程序正在退出。";
                return false;
            }

            if (session.Committed || !_sessions.Contains(session) || session.IsDisposed)
            {
                error = "变形会话已经结束。";
                return false;
            }

            session.Committed = true;
            string title = string.IsNullOrWhiteSpace(session.Target.Title)
                ? "窗口"
                : session.Target.Title;
            session.PanelItem = _panelItems.Add(
                "deform",
                "deform_tool.png",
                title,
                "变形 · 实时网格",
                () => CloseSession(session),
                session);
            return true;
        }

        public void CancelPreview(DeformSession session)
        {
            if (!session.Committed)
            {
                CloseSession(session);
            }
        }

        public void CloseAll()
        {
            foreach (DeformSession session in _sessions.ToList())
            {
                CloseSession(session);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseAll();
        }

        private void OnSessionTerminated(DeformSession session)
        {
            if (_sessions.Contains(session))
            {
                CloseSession(session);
            }
        }

        private void CloseSession(DeformSession session)
        {
            if (!_sessions.Remove(session))
            {
                return;
            }

            if (session.PanelItem != null)
            {
                _panelItems.Remove(session.PanelItem);
                session.PanelItem = null;
            }

            session.Dispose();
        }
    }
}
