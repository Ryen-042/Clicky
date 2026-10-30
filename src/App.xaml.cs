using System.Windows;
using System.Windows.Threading;
using Clicky.Infrastructure;
using Clicky.Models;
using Clicky.Services;
using Clicky.ViewModels;

namespace Clicky;

public partial class App : Application
{
    internal LogService Log { get; private set; } = null!;
    internal VirtualDesktopMetrics Desktop { get; private set; } = null!;
    internal RunStateService RunState { get; private set; } = null!;
    internal InputInjector Injector { get; private set; } = null!;
    internal PlaybackEngine Engine { get; private set; } = null!;
    internal InputCapture Capture { get; private set; } = null!;
    internal HotkeyService Hotkeys { get; private set; } = null!;
    internal ProfileStore Profiles { get; private set; } = null!;
    internal ElevationMonitor Elevation { get; private set; } = null!;
    internal MainViewModel ViewModel { get; private set; } = null!;
    internal Views.OverlayCoordinator Overlays { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppSettings.Load();
        ThemeService.Initialize();

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        Log = new LogService();
        Log.Info("Clicky starting.");

        Desktop = new VirtualDesktopMetrics();
        var bounds = Desktop.PhysicalBounds;
        Log.Info($"Virtual desktop bounds: {bounds.Width}x{bounds.Height} at ({bounds.Left}, {bounds.Top}).");

        RunState = new RunStateService();
        Injector = new InputInjector(Desktop, Log);
        Engine = new PlaybackEngine(Injector, RunState, Desktop, Log);
        Capture = new InputCapture();
        Hotkeys = new HotkeyService();
        Profiles = new ProfileStore(Log, Desktop);
        Elevation = new ElevationMonitor(Log);

        ViewModel = new MainViewModel(RunState, Log, Desktop, Engine, Capture, Profiles, Elevation);
        ViewModel.ProfileNamePrompt = title => Views.PromptWindow.Show(title, "Profile name:");
        ViewModel.TextPrompt = (title, label, initial) => Views.PromptWindow.Show(title, label, initial);
        ErrorReporter.Initialize(ViewModel.SetStatus);
        // Constitution II: injection failures must be surfaced, not logged-only. If a run
        // started with the native syscall method degrades to SendInput, say so in the UI.
        Injector.MethodFallback += message => ViewModel.SetStatus(
            message + " Choose the SendInput input method if you need this on the current OS.");
        Overlays = new Views.OverlayCoordinator(ViewModel, Desktop);
        // NOTE: ClickObserved/MoveSampled fire on the capture hook thread. The view
        // model subscribes internally WITH dispatcher marshaling — never subscribe
        // these directly here or Rows mutations will run off the UI thread.
        Capture.PhysicallyMovedDuringWatch += Engine.NotifyPhysicalMove;

        var window = new Views.MainWindow { DataContext = ViewModel };
        MainWindow = window;
        window.Show();

        ViewModel.KeyCapturePrompt = () =>
        {
            // Global shortcuts would swallow keys like F6-F12 before the dialog sees them.
            SetHotkeysSuspended(true);
            try { return Views.KeyCaptureWindow.Prompt(MainWindow); }
            finally { SetHotkeysSuspended(false); }
        };
        ViewModel.ProfileBindingsChanged += RegisterProfileBindings;
        ViewModel.AppShortcutsChanged += ReapplyAppShortcuts;

        var results = Hotkeys.RegisterAll(AppSettings.BuildBindings());
        ViewModel.ReportHotkeyResults(results);

        Hotkeys.Pressed += OnHotkeyPressed;
        Hotkeys.ProfilePressed += id => Dispatcher.BeginInvoke(() => ViewModel.OnProfileShortcutPressed(id));

        ViewModel.Initialize();
    }

    private int _hotkeySuspendCount;

    /// <summary>
    /// Temporarily unregisters every global shortcut (nestable) so UI that records key
    /// presses receives them instead of triggering actions.
    /// </summary>
    internal void SetHotkeysSuspended(bool suspended)
    {
        if (suspended)
        {
            if (_hotkeySuspendCount++ == 0)
                Hotkeys.UnregisterAll();
        }
        else if (_hotkeySuspendCount > 0 && --_hotkeySuspendCount == 0)
        {
            ViewModel.ReportHotkeyResults(Hotkeys.RegisterAll(AppSettings.BuildBindings()));
            RegisterProfileBindings();
        }
    }

    /// <summary>Re-registers every global shortcut after one was reassigned in the Shortcuts tab.</summary>
    private void ReapplyAppShortcuts()
    {
        // While suspended (the shortcut box has focus) the resume path registers the new keys.
        if (_hotkeySuspendCount > 0)
            return;
        Hotkeys.UnregisterAll();
        ViewModel.ReportHotkeyResults(Hotkeys.RegisterAll(AppSettings.BuildBindings()));
        RegisterProfileBindings();
    }

    private void RegisterProfileBindings()
    {
        if (_hotkeySuspendCount > 0)
            return;
        var bindings = ViewModel.BuildProfileBindings();
        ViewModel.ReportProfileShortcutResults(Hotkeys.ReplaceProfileBindings(bindings));
    }

    private void OnHotkeyPressed(HotkeyId id)
    {
        switch (id)
        {
            case HotkeyId.Kill:
                Engine.Kill();
                Dispatcher.BeginInvoke(() => ViewModel.CancelPendingStart());
                break;
            case HotkeyId.StopRun:
                Engine.RequestGracefulStop();
                Dispatcher.BeginInvoke(() => ViewModel.NotifyGracefulStopRequested());
                break;
            case HotkeyId.StartRun:
            case HotkeyId.PickPosition:
            case HotkeyId.RecordToggle:
            case HotkeyId.MovementToggle:
            case HotkeyId.ShowPositions:
                Dispatcher.BeginInvoke(() => ViewModel.HandleHotkey(id));
                break;
        }
    }

    private const int MaxRepeatExceptions = 3;
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(30);

    private readonly Queue<DateTime> _recentExceptionTimestamps = new();
    private string? _lastExceptionKey;

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception.", e.Exception);

        try { Hotkeys.UnregisterAll(); } catch { }

        string key = e.Exception.GetType().Name + "::" + e.Exception.Message;
        DateTime now = DateTime.UtcNow;
        if (key != _lastExceptionKey)
        {
            _lastExceptionKey = key;
            _recentExceptionTimestamps.Clear();
        }
        _recentExceptionTimestamps.Enqueue(now);
        while (_recentExceptionTimestamps.Count > 0
               && now - _recentExceptionTimestamps.Peek() > RepeatWindow)
        {
            _recentExceptionTimestamps.Dequeue();
        }

        if (_recentExceptionTimestamps.Count >= MaxRepeatExceptions)
        {
            MessageBox.Show(
                "The same error keeps repeating. Clicky will now close to protect "
                + "your system.\n\n" + e.Exception.Message,
                "Clicky — fatal repeat error", MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.ExitCode = 1;
            Shutdown();
            e.Handled = true;
            return;
        }

        MessageBox.Show(
            $"An unexpected error occurred:\n{e.Exception.Message}",
            "Clicky", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Engine.Kill(); } catch { }
        try { Overlays?.Dispose(); } catch { }
        ViewModel?.Shutdown();
        try { Capture.Stop(); } catch { }
        try { Hotkeys.UnregisterAll(); } catch { }
        try { Elevation?.Dispose(); } catch { }
        try { Hotkeys?.Dispose(); } catch { }
        try { Capture?.Dispose(); } catch { }
        try { Engine?.Dispose(); } catch { }
        Log?.Info("Clicky exiting.");
        Log?.Dispose();
        base.OnExit(e);
    }
}
