using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CIPHER.App.ViewModels;
using CIPHER.Core;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;

namespace CIPHER.App;

public partial class MainWindow : Window
{
    private const int GlobalHotkeyId = 0xC1FE;

    private readonly MainWindowViewModel _viewModel;
    private NotifyIcon? _trayIcon;
    private HwndSource? _hwndSource;
    private bool _hotkeyRegistered;
    private bool _isExitRequested;
    private bool _isShuttingDown;
    private bool _hasUserMovedWindow;
    private bool _displayEventsSubscribed;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainWindowViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _viewModel.Conversation.CollectionChanged += Conversation_CollectionChanged;
        Closing += MainWindow_Closing;
        CreateTrayIcon();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        var handle = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);

        _hotkeyRegistered = NativeMethods.RegisterHotKey(
            handle,
            GlobalHotkeyId,
            NativeMethods.ModAlt | NativeMethods.ModControl,
            NativeMethods.VkC);

        if (!_hotkeyRegistered)
        {
            _viewModel.AddStatusMessage(
                "The Ctrl+Alt+C global hotkey could not be registered because another application is using it. CIPHER remains available from the taskbar and system tray.");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotkey && wParam.ToInt32() == GlobalHotkeyId)
        {
            ToggleVisibility();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void CreateTrayIcon()
    {
        var showItem = new ToolStripMenuItem("Show CIPHER", null, (_, _) => ShowCipher());
        var hideItem = new ToolStripMenuItem("Hide CIPHER", null, (_, _) => Hide());
        var exitItem = new ToolStripMenuItem("Exit CIPHER", null, (_, _) =>
        {
            _isExitRequested = true;
            Close();
        });

        _trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "CIPHER — offline desktop assistant",
            Visible = true,
            ContextMenuStrip = new ContextMenuStrip()
        };
        _trayIcon.ContextMenuStrip.Items.Add(showItem);
        _trayIcon.ContextMenuStrip.Items.Add(hideItem);
        _trayIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());
        _trayIcon.ContextMenuStrip.Items.Add(exitItem);
        _trayIcon.DoubleClick += (_, _) => ShowCipher();
    }

    private void ShowCipher()
    {
        _viewModel.SampleExternalWindow();
        var wasHidden = !IsVisible;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        if (wasHidden && !_hasUserMovedWindow)
        {
            UpdateWindowLayout(preserveHorizontalPosition: false, preferCursorMonitor: true);
        }

        Activate();
        CommandInput.Focus();
    }

    private void ToggleVisibility()
    {
        if (IsVisible && IsActive)
        {
            Hide();
        }
        else
        {
            ShowCipher();
        }
    }

    private async void SaveApiKey_Click(object sender, RoutedEventArgs e)
    {
        // The password box content goes straight to the DPAPI store and is cleared
        // immediately; it is never bound, journaled, or logged.
        await _viewModel.SaveApiKeyAsync(AiApiKeyBox.Password);
        AiApiKeyBox.Clear();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;
            _displayEventsSubscribed = true;
        }

        UpdateWindowLayout(preserveHorizontalPosition: false, preferCursorMonitor: true);
        await _viewModel.InitializeAsync();
        Topmost = _viewModel.AlwaysOnTop;
        CommandInput.Focus();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _ = Dispatcher.BeginInvoke(
            new Action(() => UpdateWindowLayout(preserveHorizontalPosition: _hasUserMovedWindow)));
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        _ = Dispatcher.BeginInvoke(
            new Action(() => UpdateWindowLayout(preserveHorizontalPosition: _hasUserMovedWindow)));
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.IsExpanded) or nameof(MainWindowViewModel.IsSettingsOpen))
        {
            UpdateWindowLayout(preserveHorizontalPosition: _hasUserMovedWindow);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.AlwaysOnTop))
        {
            Topmost = _viewModel.AlwaysOnTop;
        }
    }

    private void UpdateWindowLayout(bool preserveHorizontalPosition, bool preferCursorMonitor = false)
    {
        var workArea = GetActiveMonitorWorkAreaDip(preferCursorMonitor);
        var centered = IslandWindowPlacement.CalculateTopCenter(
            workArea,
            _viewModel.IsExpanded,
            _viewModel.IsSettingsOpen);

        var applied = preserveHorizontalPosition
            ? IslandWindowPlacement.ClampToWorkArea(
                new WindowRect(Left, Top, centered.Width, centered.Height),
                workArea)
            : centered;

        Width = applied.Width;
        Height = applied.Height;
        Left = applied.Left;
        Top = applied.Top;
    }

    private WorkAreaBounds GetActiveMonitorWorkAreaDip(bool preferCursorMonitor)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var screen = preferCursorMonitor || handle == IntPtr.Zero
                ? Screen.FromPoint(System.Windows.Forms.Cursor.Position)
                : Screen.FromHandle(handle);

            var dpi = VisualTreeHelper.GetDpi(this);
            var scale = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            var area = screen.WorkingArea;
            return IslandWindowPlacement.FromPhysicalPixels(
                area.Left,
                area.Top,
                area.Width,
                area.Height,
                scale);
        }
        catch
        {
            var fallback = SystemParameters.WorkArea;
            return new WorkAreaBounds(fallback.Left, fallback.Top, fallback.Width, fallback.Height);
        }
    }

    private void Conversation_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && _viewModel.Conversation.Count > 0)
        {
            ConversationList.ScrollIntoView(_viewModel.Conversation[^1]);
        }
    }

    private void CommandInput_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Up)
        {
            if (_viewModel.TryNavigateHistory(-1))
            {
                CommandInput.CaretIndex = CommandInput.Text.Length;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            if (_viewModel.TryNavigateHistory(1))
            {
                CommandInput.CaretIndex = CommandInput.Text.Length;
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsBusy)
            {
                _viewModel.RequestCancellation();
            }
            else if (_viewModel.IsSettingsOpen)
            {
                _viewModel.IsSettingsOpen = false;
            }
            else if (!string.IsNullOrEmpty(_viewModel.Input))
            {
                _viewModel.Input = string.Empty;
            }

            e.Handled = true;
        }
    }

    private void CommandInput_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (_viewModel.ExecuteCommand.CanExecute(null))
        {
            _viewModel.ExecuteCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void HeaderBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is Button)
        {
            return;
        }

        try
        {
            DragMove();
            _hasUserMovedWindow = true;
            UpdateWindowLayout(preserveHorizontalPosition: true);
        }
        catch (InvalidOperationException)
        {
            // DragMove can race with window state changes.
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        // Alt+F4 and the close button hide CIPHER to the tray; only the tray's
        // "Exit CIPHER" item performs a real shutdown.
        if (!_isExitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        if (_isShuttingDown)
        {
            e.Cancel = true;
            return;
        }

        // Cancel this close event, clean up asynchronously (browser session,
        // memory store), and only then really exit — a fire-and-forget shutdown
        // could kill the process mid-dispose.
        e.Cancel = true;
        _isShuttingDown = true;

        _viewModel.RequestCancellation();
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel.Conversation.CollectionChanged -= Conversation_CollectionChanged;
        if (_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
            _displayEventsSubscribed = false;
        }

        if (_hotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(new WindowInteropHelper(this).Handle, GlobalHotkeyId);
            _hotkeyRegistered = false;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        try
        {
            await _viewModel.ShutdownAsync();
        }
        catch (Exception ex)
        {
            App.LogError("MainWindow.ShutdownAsync", ex);
        }

        System.Windows.Application.Current.Shutdown();
    }
}
