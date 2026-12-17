using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nail.Models
{
    public sealed class PanelItem : INotifyPropertyChanged
    {
        private string _title;
        private string _detailText;

        public string ToolId { get; }
        public string IconSource { get; }
        public Action CloseAction { get; }
        public object? Tag { get; }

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

        public string DetailText
        {
            get => _detailText;
            private set
            {
                if (!string.Equals(_detailText, value, StringComparison.Ordinal))
                {
                    _detailText = value;
                    OnPropertyChanged();
                }
            }
        }

        public PanelItem(
            string toolId,
            string iconSource,
            string title,
            string detailText,
            Action closeAction,
            object? tag = null)
        {
            ToolId = toolId;
            IconSource = iconSource;
            _title = title;
            _detailText = detailText;
            CloseAction = closeAction;
            Tag = tag;
        }

        public void Update(string title, string detailText)
        {
            Title = title;
            DetailText = detailText;
        }

        public void Close()
        {
            CloseAction();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
