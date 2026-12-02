using System.Text.Json;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace WritingToolkit;

public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;
    private Hotkey? hotkey;
    private Forms.NotifyIcon? tray;
    private Drawing.Icon? trayIcon;
    private QuickWindow? panel;
    private SettingsWindow? settingsWindow;
    private readonly CancellationTokenSource stop = new();
    private bool readingSelection;
    private bool shortcutRegistered;
    private string? settingsError;
    private AppearanceTheme displayedTheme;
    private Forms.ToolStripItem? updateMenuItem;

    internal ToolkitSettings Settings { get; private set; } = new();
    internal SpofixUpdates Updates { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Any(arg => arg.StartsWith("chrome-extension://", StringComparison.Ordinal)))
        {
            Shutdown(await ToolkitBridge.HandleBrowserAsync());
            return;
        }
        if (e.Args.Contains("--exit"))
        {
            await ToolkitBridge.TrySendAsync(new("exit"), 300);
            Shutdown();
            return;
        }
        string command = e.Args.Contains("--desktop") ? "panel" : e.Args.Contains("--background") ? "background"
            : e.Args.Contains("--updates") ? "updates" : "settings";
        instance = new Mutex(false, @"Local\" + ToolkitBridge.Name);
        try { ownsInstance = instance.WaitOne(0); }
        catch (AbandonedMutexException) { ownsInstance = true; }
        if (!ownsInstance)
        {
            if (command != "background" && !await ToolkitBridge.TrySendAsync(new(command), 2500))
                MessageBox.Show("Spofix is already starting. Try the tray icon in a moment.", "Spofix");
            Shutdown();
            return;
        }

        try { Settings = SettingsStore.Load(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            settingsError = "Could not load settings. Saving new settings will replace the settings file.";
        }
        PreviewTheme(Settings.Theme);
        SystemParameters.StaticPropertyChanged += OnSystemAppearanceChanged;
        hotkey = new Hotkey();
        try { shortcutRegistered = hotkey.Set(Settings.Hotkey); } catch (ArgumentException) { }
        hotkey.Invoked += () =>
        {
            if (settingsWindow is { } settings)
                settings.CaptureRegisteredHotkey();
            else
                _ = OpenSelectionAsync();
        };
        Updates = new();
        CreateTray();
        _ = RunUpdateChecksAsync();
        _ = ToolkitBridge.ListenAsync(message => Dispatcher.InvokeAsync(() => HandleMessage(message)).Task, stop.Token);
        if (command != "background")
            HandleMessage(new(command));
        if (!shortcutRegistered)
            tray?.ShowBalloonTip(4000, "Spofix", "The hotkey is unavailable. Open Settings to choose another.", Forms.ToolTipIcon.Info);
    }

    private void CreateTray()
    {
        string executable = Environment.ProcessPath!;
        trayIcon = Drawing.Icon.ExtractAssociatedIcon(executable) ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Spofix", null, (_, _) => OpenPanel(null, null, false));
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        updateMenuItem = menu.Items.Add("Updates", null, (_, _) => OpenSettings(showUpdates: true));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Spofix", ContextMenuStrip = menu, Visible = true };
        tray.MouseDoubleClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenSettings(); };
        tray.BalloonTipClicked += (_, _) =>
        {
            if (Updates.Pending is not null)
                OpenSettings(showUpdates: true);
        };
        Updates.Changed += RefreshUpdateMenu;
        Updates.UpdateAvailable += release => tray?.ShowBalloonTip(8000, "Spofix update available",
            $"Version {release.Version} is ready. Open Spofix Updates to install or save it for later.", Forms.ToolTipIcon.Info);
        RefreshUpdateMenu();
    }

    private void RefreshUpdateMenu()
    {
        if (updateMenuItem is not null)
            updateMenuItem.Text = Updates.Pending is { } release ? $"Update to {release.Version}…" : "Updates";
    }

    private async Task RunUpdateChecksAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), stop.Token);
            while (!stop.IsCancellationRequested)
            {
                await Updates.CheckAsync(notify: true, stop.Token);
                await Task.Delay(TimeSpan.FromHours(6), stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal Task CheckForUpdatesAsync() => Updates.CheckAsync(notify: false, stop.Token);

    internal async Task ApplyUpdateAsync()
    {
        if (await Updates.StartInstallAsync(stop.Token))
            Shutdown();
    }

    private void HandleMessage(BridgeMessage message)
    {
        switch (message.Command)
        {
            case "exit": Shutdown(); break;
            case "settings": OpenSettings(); break;
            case "updates": OpenSettings(showUpdates: true); break;
            case "panel": OpenPanel(null, null, false); break;
            case "browser":
                _ = OpenBrowserSelectionAsync(message.Text!);
                break;
        }
    }

    private async Task OpenBrowserSelectionAsync(string text)
    {
        if (text.Length == 0)
        {
            OpenPanel(null, null, true);
            return;
        }

        var selection = await WindowsIntegration.ReadSelectionAsync(WindowsIntegration.GetForegroundWindow());
        OpenPanel(selection?.Text == text ? selection : null, text, true);
    }

    private async Task OpenSelectionAsync()
    {
        if (readingSelection || settingsWindow is not null)
            return;
        if (panel is not null)
        {
            panel.Activate();
            return;
        }
        readingSelection = true;
        try
        {
            var selection = await WindowsIntegration.ReadSelectionAsync(WindowsIntegration.GetForegroundWindow(), allowClipboard: true);
            OpenPanel(selection, null, true);
        }
        finally { readingSelection = false; }
    }

    private void OpenPanel(TextSelection? selection, string? text, bool atCursor)
    {
        if (settingsWindow is not null)
        {
            settingsWindow.Activate();
            return;
        }
        if (panel is not null)
        {
            if (text is null)
            {
                panel.Activate();
                return;
            }
            panel.Close();
        }
        panel = new QuickWindow(this, selection, text, atCursor);
        panel.Closed += (_, _) => panel = null;
        panel.Show();
        panel.Activate();
    }

    internal void OpenSettings(Window? owner = null, bool showUpdates = false)
    {
        if (settingsWindow is not null)
        {
            if (showUpdates)
                settingsWindow.ShowUpdates();
            settingsWindow.Activate();
            return;
        }
        bool liftPanel = owner is null && panel is { IsVisible: true, Topmost: true };
        if (liftPanel)
            panel!.Topmost = false;
        try
        {
            settingsWindow = new SettingsWindow(this, showAppearance: !SettingsStore.HasSavedSettings);
            if (showUpdates)
                settingsWindow.ShowUpdates();
            if (owner is not null)
                settingsWindow.Owner = owner;
            if (settingsError is not null)
                MessageBox.Show(settingsError, "Spofix", MessageBoxButton.OK, MessageBoxImage.Warning);
            settingsWindow.ShowDialog();
        }
        finally
        {
            settingsWindow = null;
            PreviewTheme(Settings.Theme);
            if (liftPanel && panel is not null)
                panel.Topmost = true;
        }
    }

    internal void PreviewTheme(AppearanceTheme theme)
    {
        displayedTheme = theme;
        Appearance.Apply(this, theme);
    }

    private void OnSystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Dispatcher.InvokeAsync(() => PreviewTheme(displayedTheme));
    }

    internal void SaveSettings(ToolkitSettings edits, Dictionary<ProviderKind, string> keys)
    {
        ToolkitSettings draft = SettingsStore.Copy(edits);
        string previous = Settings.Hotkey;
        bool changeShortcut = !shortcutRegistered || !draft.Hotkey.Equals(previous, StringComparison.OrdinalIgnoreCase);
        if (changeShortcut)
        {
            shortcutRegistered = hotkey!.Set(draft.Hotkey);
            if (!shortcutRegistered)
            {
                RestoreHotkey(previous);
                throw new InvalidOperationException("That hotkey is already in use. Pick a different one.");
            }
        }

        try
        {
            if (draft.StartWithWindows != Settings.StartWithWindows)
                WindowsIntegration.SetAutoStart(draft.StartWithWindows);
            try { SettingsStore.Save(draft, keys); }
            catch
            {
                if (draft.StartWithWindows != Settings.StartWithWindows)
                    WindowsIntegration.SetAutoStart(Settings.StartWithWindows);
                throw;
            }
            Settings = draft;
            settingsError = null;
        }
        catch
        {
            if (changeShortcut)
                RestoreHotkey(previous);
            throw;
        }
        panel?.RefreshActions();
    }

    private void RestoreHotkey(string previous)
    {
        try { shortcutRegistered = hotkey!.Set(previous); }
        catch (ArgumentException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemAppearanceChanged;
        stop.Cancel();
        hotkey?.Dispose();
        tray?.ContextMenuStrip?.Dispose();
        tray?.Dispose();
        trayIcon?.Dispose();
        if (ownsInstance)
            instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}
