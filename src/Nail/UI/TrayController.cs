using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Nail.Services;
using Nail.Tools;

namespace Nail.UI
{
    public sealed class TrayController : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _menu;
        private readonly Icon _trayIcon;
        private readonly Font _menuFont;
        private bool _disposed;

        public TrayController(
            IReadOnlyList<ITool> tools,
            Action<ITool> activateTool,
            Action showPanel,
            Action exit)
        {
            _trayIcon = AssetLoader.LoadIcon("Assets/tray.ico", SystemInformation.SmallIconSize);
            _menuFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point);

            _menu = new ContextMenuStrip
            {
                Renderer = new DarkMenuRenderer(new DarkColorTable()),
                BackColor = Color.FromArgb(29, 34, 40),
                ForeColor = Color.FromArgb(243, 239, 229),
                ShowImageMargin = true,
                ShowCheckMargin = false,
                ImageScalingSize = new Size(20, 20),
                Font = _menuFont,
            };

            foreach (ITool tool in tools)
            {
                var item = new ToolStripMenuItem(tool.DisplayName)
                {
                    ForeColor = Color.FromArgb(243, 239, 229),
                    Padding = new Padding(2, 4, 2, 4),
                };

                if (!string.IsNullOrWhiteSpace(tool.MenuIconResource))
                {
                    try
                    {
                        using (Bitmap source = AssetLoader.LoadDrawingBitmap(tool.MenuIconResource))
                        {
                            item.Image = new Bitmap(source, new Size(20, 20));
                        }
                    }
                    catch
                    {
                        // The menu item still works without an icon.
                    }
                }

                item.Click += (_, _) => activateTool(tool);
                _menu.Items.Add(item);
            }

            _menu.Items.Add(new ToolStripSeparator());

            var panelItem = new ToolStripMenuItem("后台面板")
            {
                ForeColor = Color.FromArgb(243, 239, 229),
                ShortcutKeyDisplayString = "Ctrl+Alt+N",
                Padding = new Padding(2, 4, 2, 4),
            };
            panelItem.Click += (_, _) => showPanel();
            _menu.Items.Add(panelItem);

            var exitItem = new ToolStripMenuItem("退出")
            {
                ForeColor = Color.FromArgb(216, 164, 164),
                Padding = new Padding(2, 4, 2, 4),
            };
            exitItem.Click += (_, _) => exit();
            _menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = _trayIcon,
                Text = "钉子",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _notifyIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    showPanel();
                }
            };
        }

        public void ShowBalloon(string message)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _notifyIcon.ShowBalloonTip(4500, "钉子", message, ToolTipIcon.Warning);
            }
            catch
            {
                // Balloon notifications are best-effort.
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _trayIcon.Dispose();
            _menuFont.Dispose();
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Color.FromArgb(29, 34, 40);
            public override Color ImageMarginGradientBegin => Color.FromArgb(34, 40, 47);
            public override Color ImageMarginGradientMiddle => Color.FromArgb(34, 40, 47);
            public override Color ImageMarginGradientEnd => Color.FromArgb(34, 40, 47);
            public override Color MenuBorder => Color.FromArgb(61, 71, 82);
            public override Color MenuItemBorder => Color.FromArgb(66, 78, 91);
            public override Color MenuItemSelected => Color.FromArgb(46, 53, 61);
            public override Color SeparatorDark => Color.FromArgb(56, 66, 77);
            public override Color SeparatorLight => Color.FromArgb(56, 66, 77);
            public override Color ToolStripBorder => Color.FromArgb(61, 71, 82);
        }

        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            public DarkMenuRenderer(DarkColorTable table)
                : base(table)
            {
            }
        }
    }
}
