using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Nail.Services;
using Nail.Tools;
using Nail.UI;

namespace Nail
{
    public partial class App : Application
    {
        private Mutex? _instanceMutex;
        private bool _ownsMutex;
        private bool _isExiting;
        private PinnedWindowManager? _pinnedWindows;
        private ScissorsManager? _scissorsManager;
        private EraserManager? _eraserManager;
        private MarkerManager? _markerManager;
        private DeformManager? _deformManager;
        private ToolRegistry? _toolRegistry;
        private PanelWindow? _panel;
        private TrayController? _tray;
        private GlobalHotkey? _hotkeys;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

            try
            {
                _instanceMutex = new Mutex(true, "Local\\Nail.Toolbox.SingleInstance", out _ownsMutex);
            }
            catch (UnauthorizedAccessException)
            {
                _ownsMutex = false;
            }

            if (!_ownsMutex)
            {
                MessageBox.Show(
                    "钉子已经在运行。\n请从系统托盘打开后台面板。",
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown();
                return;
            }

            try
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

                var panelItems = new PanelItemStore();
                _pinnedWindows = new PinnedWindowManager(panelItems);
                _panel = new PanelWindow(panelItems, CloseAllEffects);
                _pinnedWindows.TopmostAnchorProvider = _panel.GetTopmostAnchor;
                _scissorsManager = new ScissorsManager(panelItems);
                _scissorsManager.TopmostAnchorProvider = _panel.GetTopmostAnchor;
                _eraserManager = new EraserManager(panelItems);
                _markerManager = new MarkerManager(panelItems);
                _deformManager = new DeformManager(panelItems);
                var windowEnumerator = new WindowEnumerator();
                var nailTool = new NailTool(_pinnedWindows, windowEnumerator);
                var scissorsTool = new ScissorsTool(windowEnumerator, _scissorsManager, _eraserManager);
                var eraserTool = new EraserTool(windowEnumerator, _eraserManager, _scissorsManager);
                var markerTool = new MarkerTool(windowEnumerator, _markerManager);
                var deformTool = new DeformTool(windowEnumerator, _deformManager);
                _toolRegistry = new ToolRegistry();
                _toolRegistry.Register(nailTool);
                _toolRegistry.Register(scissorsTool);
                _toolRegistry.Register(eraserTool);
                _toolRegistry.Register(markerTool);
                _toolRegistry.Register(deformTool);

                _hotkeys = new GlobalHotkey();
                _hotkeys.Pressed += OnHotkeyPressed;

                _tray = new TrayController(
                    _toolRegistry.Tools,
                    ActivateTool,
                    ShowPanel,
                    ExitApplication);

                if (!_hotkeys.IsRegistered)
                {
                    _tray.ShowBalloon("快捷键 Ctrl+Alt+N 已被其他程序占用，暂时只能从托盘打开面板。");
                }

                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch (Exception ex)
            {
                WriteErrorLog(ex);
                MessageBox.Show(
                    "钉子启动失败：\n" + ex.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                ExitApplication();
            }
        }

        private void OnHotkeyPressed()
        {
            if (_toolRegistry?.Tools.Any(tool => tool.IsActive) == true)
            {
                return;
            }

            _panel?.ToggleFromHotkey();
        }

        private void ActivateTool(ITool tool)
        {
            if (_toolRegistry != null)
            {
                foreach (ITool registered in _toolRegistry.Tools)
                {
                    if (!ReferenceEquals(registered, tool) && registered.IsActive)
                    {
                        registered.Deactivate();
                    }
                }
            }

            _panel?.HidePanel();
            tool.Activate();
        }

        private void ShowPanel()
        {
            _panel?.ShowPanel();
        }

        private void ExitApplication()
        {
            if (_isExiting)
            {
                return;
            }

            _isExiting = true;
            DeactivateActiveTools();
            _panel?.PrepareForShutdown();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            _hotkeys?.Dispose();
            _tray?.Dispose();
            _panel?.PrepareForShutdown();
            DeactivateActiveTools();

            try
            {
                _eraserManager?.Dispose();
                _scissorsManager?.Dispose();
                _markerManager?.Dispose();
                _deformManager?.Dispose();
                _pinnedWindows?.UnpinAll();
            }
            catch (Exception ex)
            {
                WriteErrorLog(ex);
            }

            _pinnedWindows?.Dispose();

            if (_ownsMutex)
            {
                try
                {
                    _instanceMutex?.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // The mutex was not owned if startup failed early.
                }
            }

            _instanceMutex?.Dispose();
            base.OnExit(e);
        }

        private void OnProcessExit(object? sender, EventArgs e)
        {
            try
            {
                _eraserManager?.CloseAll();
                _scissorsManager?.CloseAll();
                _markerManager?.CloseAll();
                _deformManager?.CloseAll();
                _pinnedWindows?.UnpinAll();
            }
            catch
            {
                // Best-effort cleanup for abnormal process termination paths.
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            WriteErrorLog(e.Exception);
            try
            {
                DeactivateActiveTools();
            }
            catch
            {
                // Ignore cleanup failures while handling another exception.
            }

            e.Handled = true;
            try
            {
                MessageBox.Show(
                    "钉子遇到一个错误，当前操作已取消。\n\n" + e.Exception.Message,
                    "钉子",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch
            {
                // Nothing else we can do here.
            }
        }

        private void CloseAllEffects()
        {
            _eraserManager?.CloseAll();
            _scissorsManager?.CloseAll();
            _markerManager?.CloseAll();
            _deformManager?.CloseAll();
            _pinnedWindows?.UnpinAll();
        }

        private void DeactivateActiveTools()
        {
            if (_toolRegistry == null)
            {
                return;
            }

            foreach (ITool tool in _toolRegistry.Tools)
            {
                if (tool.IsActive)
                {
                    tool.Deactivate();
                }
            }
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception exception)
            {
                WriteErrorLog(exception);
            }
        }

        private static void WriteErrorLog(Exception exception)
        {
            try
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Nail");
                Directory.CreateDirectory(directory);
                File.AppendAllText(
                    Path.Combine(directory, "error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exception}\n");
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }
}
