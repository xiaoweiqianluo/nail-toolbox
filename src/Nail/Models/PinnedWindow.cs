using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nail.Models
{
    public sealed class PinnedWindow : INotifyPropertyChanged
    {
        private string _title;

        public IntPtr Handle { get; }
        public int ProcessId { get; }
        public string ProcessName { get; }
        public DateTime PinnedAt { get; }
        public bool WasOriginallyTopmost { get; }

        public string Title
        {
            get => _title;
            private set
            {
                if (!string.Equals(_title, value, StringComparison.Ordinal))
                {
                    _title = value;
                    OnPropertyChanged();
                }
            }
        }

        public string DetailText => $"{ProcessName} · {(WasOriginallyTopmost ? "原本已在顶层" : "真实置顶 · 守护运行中")}";
        public string PinnedTimeText => $"钉住时间：{PinnedAt:HH:mm:ss}";

        public PinnedWindow(
            IntPtr handle,
            int processId,
            string title,
            string processName,
            bool wasOriginallyTopmost)
        {
            Handle = handle;
            ProcessId = processId;
            _title = title;
            ProcessName = processName;
            WasOriginallyTopmost = wasOriginallyTopmost;
            PinnedAt = DateTime.Now;
        }

        public void UpdateTitle(string title)
        {
            Title = title;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
