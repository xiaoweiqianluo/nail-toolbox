using System;
using System.Collections.ObjectModel;
using Nail.Models;

namespace Nail.Services
{
    public sealed class PanelItemStore
    {
        public static string IconUri(string fileName) => "pack://application:,,,/Assets/" + fileName;

        public ObservableCollection<PanelItem> Items { get; } = new ObservableCollection<PanelItem>();

        public PanelItem Add(
            string toolId,
            string iconFileName,
            string title,
            string detailText,
            Action closeAction,
            object? tag = null)
        {
            var item = new PanelItem(
                toolId,
                IconUri(iconFileName),
                title,
                detailText,
                closeAction,
                tag);
            Items.Add(item);
            return item;
        }

        public void Remove(PanelItem item)
        {
            Items.Remove(item);
        }
    }
}
