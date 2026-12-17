using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Nail.Interop;
using Nail.Models;
using Nail.Services;

namespace Nail.UI
{
    public partial class PanelWindow : Window
    {
        private readonly PanelItemStore _panelItems;
        private readonly Action _closeAll;
        private readonly DispatcherTimer _topmostTimer;
        private bool _allowClose;
        private IntPtr _foregroundHook;
        private IntPtr _moveSizeEndHook;
        private NativeMethods.WinEventProc? _winEventProc;

        public PanelWindow(PanelItemStore panelItems, Action closeAll)
        {
            _panelItems = panelItems;
            _closeAll = closeAll;
            InitializeComponent();

            WindowList.ItemsSource = _panelItems.Items;
            _panelItems.Items.CollectionChanged += OnPanelItemsChanged;

            Icon = AssetLoader.LoadIconBitmap("Assets/app.ico");
            HeaderIcon.Source = Icon;
            EmptyStateIcon.Source = AssetLoader.LoadBitmapImage("Assets/nail_tool.png");

            _topmostTimer = new DispatcherTimer(DispatcherPriority.Send)
            {
                Interval = TimeSpan.FromMilliseconds(100),
            };
            _topmostTimer.Tick += (_, _) => EnsureTopmost();

            RefreshState();
        }

        public void ShowPanel()
        {
            if (!IsVisible)
            {
                Show();
            }

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Topmost = true;
            Activate();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetForegroundWindow(hwnd);
                EnsureTopmost();
            }

            _topmostTimer.Start();
            InstallTopmostHooks();
        }

        public void HidePanel()
        {
            UninstallTopmostHooks();
            Hide();
            _topmostTimer.Stop();
        }

        public void ToggleFromHotkey()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (!IsVisible)
            {
                ShowPanel();
                return;
            }

            if (hwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() == hwnd)
            {
                HidePanel();
            }
            else
            {
                ShowPanel();
            }
        }

        public void PrepareForShutdown()
        {
            _allowClose = true;
            UninstallTopmostHooks();
            _topmostTimer.Stop();
        }

        public IntPtr GetTopmostAnchor()
        {
            if (!IsVisible)
            {
                return IntPtr.Zero;
            }

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            return WindowInfo.IsTopmost(hwnd) ? hwnd : IntPtr.Zero;
        }

        private void EnsureTopmost()
        {
            if (!IsVisible)
            {
                return;
            }

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        private void OnPanelItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            RefreshState();
        }

        private void InstallTopmostHooks()
        {
            // A newly active topmost window is allowed to get above us by the
            // shell. Re-raise the panel immediately when that happens, and also
            // after a window drag ends, so pinned windows cannot flash over it.
            _winEventProc ??= OnTopmostWinEvent;
            const uint flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
            if (_foregroundHook == IntPtr.Zero)
            {
                _foregroundHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventProc,
                    0,
                    0,
                    flags);
            }

            if (_moveSizeEndHook == IntPtr.Zero)
            {
                _moveSizeEndHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
                    NativeMethods.EVENT_SYSTEM_MOVESIZEEND,
                    IntPtr.Zero,
                    _winEventProc,
                    0,
                    0,
                    flags);
            }
        }

        private void UninstallTopmostHooks()
        {
            if (_foregroundHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }

            if (_moveSizeEndHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_moveSizeEndHook);
                _moveSizeEndHook = IntPtr.Zero;
            }

            _winEventProc = null;
        }

        private void OnTopmostWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hwnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND
                && eventType != NativeMethods.EVENT_SYSTEM_MOVESIZEEND)
            {
                return;
            }

            if (!IsVisible)
            {
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                EnsureTopmost();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(EnsureTopmost));
            }
        }

        private void RefreshState()
        {
            int count = _panelItems.Items.Count;
            SubtitleText.Text = $"工具后台 · {count} 个状态生效中";
            CountChipText.Text = $"全部 {count}";
            bool hasWindows = count > 0;
            WindowScroll.Visibility = hasWindows ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Visibility = hasWindows ? Visibility.Collapsed : Visibility.Visible;
            CancelAllButton.IsEnabled = hasWindows;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshState();
        }

        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                _topmostTimer.Start();
                EnsureTopmost();
                InstallTopmostHooks();
            }
            else
            {
                _topmostTimer.Stop();
                UninstallTopmostHooks();
            }
        }

        private void Window_Closing(object? sender, CancelEventArgs e)
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HidePanel();
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                HidePanel();
            }
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // DragMove requires the left button to still be pressed.
            }
        }

        private void HidePanel_Click(object sender, RoutedEventArgs e)
        {
            HidePanel();
        }

        private void CloseState_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is PanelItem item)
            {
                item.Close();
            }
        }

        private void CancelAll_Click(object sender, RoutedEventArgs e)
        {
            _closeAll();
        }
    }
}
