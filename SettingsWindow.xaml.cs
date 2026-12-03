using System.Net.Http;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WritingToolkit;

public partial class SettingsWindow : Window
{
    private sealed record Choice(ProviderKind? Value, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly App app;
    private readonly ToolkitSettings draft;
    private readonly Dictionary<ProviderKind, string> newKeys = [];
    private readonly CancellationTokenSource closeCancellation = new();
    private static readonly ChatGptModel AutomaticModel = new("", "Automatic (first available model)");
    private ProviderKind? provider;
    private WritingAction? action;
    private bool loadingKey;
    private bool changingAction;
    private bool chatGptPlanReady;
    private bool closed;
    private int chatGptCatalogRequest;

    internal SettingsWindow(App app, bool showAppearance)
    {
        this.app = app;
        draft = SettingsStore.Copy(app.Settings);
        InitializeComponent();
        ThemeSelector.ItemsSource = Appearance.Palettes;
        ThemeSelector.SelectedItem = Appearance.GetPalette(draft.Theme);
        if (showAppearance)
            SettingsTabs.SelectedItem = AppearanceTab;
        var providers = Enum.GetValues<ProviderKind>().Select(kind => new Choice(kind, ToolkitSettings.ProviderName(kind))).ToList();
        DefaultProvider.ItemsSource = providers;
        DefaultProvider.SelectedItem = providers.First(choice => choice.Value == draft.DefaultProvider);
        DefaultProvider.SelectionChanged += (_, _) => RefreshDefaultButton();
        ProviderPicker.ItemsSource = providers;
        ProviderPicker.SelectedItem = DefaultProvider.SelectedItem;
        ActionProvider.ItemsSource = new[] { new Choice(null, "Use default provider") }.Concat(providers).ToList();
        HotkeyText.Text = draft.Hotkey;
        AutoStart.IsChecked = draft.StartWithWindows;
        RightClickPanel.IsChecked = draft.ShowRightClickPanel;
        RefreshActions(draft.Actions.FirstOrDefault());
        SettingsTabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, SettingsTabs))
                RefreshSaveButtonVisibility();
        };
        app.Updates.Changed += RefreshUpdates;
        RefreshUpdates();
        Closed += (_, _) =>
        {
            closed = true;
            app.Updates.Changed -= RefreshUpdates;
            closeCancellation.Cancel();
            closeCancellation.Dispose();
        };
    }

    internal void ShowUpdates() => SettingsTabs.SelectedItem = UpdatesTab;

    private void OpenFeedback(object sender, RoutedEventArgs e) =>
        new FeedbackWindow(app.Feedback, app.FeedbackSender) { Owner = this }.ShowDialog();

    private async void CheckUpdateClick(object sender, RoutedEventArgs e) => await app.CheckForUpdatesAsync();

    private async void InstallUpdateClick(object sender, RoutedEventArgs e)
    {
        string action = app.Updates.RequiresInstallation ? "Spofix will install for your Windows account and reopen."
            : "Spofix will restart after downloading the update.";
        if (MessageBox.Show(this, $"{action} Save any writing you want to keep before continuing.",
                "Update Spofix", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK)
            await app.ApplyUpdateAsync();
    }

    private void PostponeUpdateClick(object sender, RoutedEventArgs e) => app.Updates.Postpone();

    private void ReleaseNotesClick(object sender, RoutedEventArgs e)
    {
        if (app.Updates.Pending is not { } release)
            return;
        try { Process.Start(new ProcessStartInfo(release.Page) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { SetStatus("Could not open the release notes."); }
    }

    private void RefreshUpdates()
    {
        SpofixUpdates updates = app.Updates;
        InstalledVersion.Text = $"Installed version {updates.Installed}";
        UpdateMessage.Text = updates.Message;
        UpdateCheckedAt.Text = updates.CheckedAt is { } checkedAt
            ? $"Last checked {checkedAt.ToLocalTime():g}" : "No completed checks yet.";
        bool pending = updates.Pending is not null;
        bool ready = !updates.Checking && !updates.Installing;
        if (pending)
            CheckUpdate.ClearValue(StyleProperty);
        else
            CheckUpdate.SetResourceReference(StyleProperty, "PrimaryButton");
        CheckUpdate.IsEnabled = ready;
        InstallUpdate.Content = updates.RequiresInstallation ? "_Install & update" : "Update _now";
        InstallUpdate.IsEnabled = ready;
        PostponeUpdate.IsEnabled = ready;
        InstallUpdate.Visibility = PostponeUpdate.Visibility = UpdateReleaseNotes.Visibility =
            pending ? Visibility.Visible : Visibility.Collapsed;
        UpdateNeedsInstall.Visibility = pending && updates.RequiresInstallation ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeSelector.SelectedItem is not ThemePalette palette)
            return;
        bool restoreFocus = ThemeSelector.IsKeyboardFocusWithin;
        draft.Theme = palette.Id;
        app.PreviewTheme(palette.Id);
        if (restoreFocus)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (IsActive && ReferenceEquals(ThemeSelector.SelectedItem, palette) &&
                    ThemeSelector.ItemContainerGenerator.ContainerFromItem(palette) is ListBoxItem tile)
                    tile.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        SaveProviderEditor();
        chatGptCatalogRequest++;
        if (ProviderPicker.SelectedItem is not Choice { Value: ProviderKind kind })
            return;
        provider = kind;
        var settings = draft.Providers[kind];
        ProviderModel.Text = settings.Model;
        ManualModelPanel.Visibility = kind == ProviderKind.ChatGPT ? Visibility.Collapsed : Visibility.Visible;
        Endpoint.Text = settings.Endpoint;
        EndpointPanel.Visibility = kind is ProviderKind.Compatible or ProviderKind.Codex ? Visibility.Visible : Visibility.Collapsed;
        EndpointLabel.Content = kind == ProviderKind.Codex ? "Codex .exe path (optional)" : "Base _URL";
        KeyPanel.Visibility = kind is ProviderKind.Codex or ProviderKind.ChatGPT ? Visibility.Collapsed : Visibility.Visible;
        ChatGptPanel.Visibility = kind == ProviderKind.ChatGPT ? Visibility.Visible : Visibility.Collapsed;
        ResetKeyEditor();
        TestButton.IsEnabled = true;
        ProviderHelp.Text = kind switch
        {
            ProviderKind.Codex => "Uses your local Codex CLI login. Run codex login first. Leave the model blank to use the CLI default.",
            ProviderKind.ChatGPT => "Model choices come from your connected ChatGPT plan.",
            ProviderKind.Compatible => "Use a Chat Completions base URL such as https://example.com/v1. Local loopback HTTP and blank keys are supported.",
            _ => "Enter a key from your provider. Testing sends a short sample and may use API quota."
        };
        SetStatus("");
        if (kind == ProviderKind.ChatGPT)
        {
            ChatGptModelPicker.ItemsSource = null;
            ChatGptModelPicker.IsEnabled = false;
            UpdateChatGptStatus();
            if (chatGptPlanReady)
                _ = LoadChatGptModelsAsync();
        }
        RefreshDefaultButton();
    }

    private void SaveProviderEditor()
    {
        if (provider is not ProviderKind kind)
            return;
        if (kind == ProviderKind.ChatGPT)
        {
            if (ChatGptModelPicker.SelectedItem is ChatGptModel selected)
                draft.Providers[kind].Model = selected.Id;
        }
        else
            draft.Providers[kind].Model = ProviderModel.Text.Trim();
        draft.Providers[kind].Endpoint = Endpoint.Text.Trim();
    }

    private void UseAsDefaultClick(object sender, RoutedEventArgs e) => MakeCurrentProviderDefault();

    private void MakeCurrentProviderDefault()
    {
        if (ProviderPicker.SelectedItem is not Choice choice)
            return;
        DefaultProvider.SelectedItem = choice;
        SetStatus($"{choice.Name} will be your default after you save.");
        RefreshSaveButtonVisibility();
    }

    private void RefreshDefaultButton()
    {
        bool isDefault = provider is not null && (DefaultProvider.SelectedItem as Choice)?.Value == provider;
        UseAsDefault.Content = isDefault ? "Default provider" : "Use as default";
        UseAsDefault.IsEnabled = provider is not null && !isDefault && (provider != ProviderKind.ChatGPT || chatGptPlanReady);
    }

    private void ApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (loadingKey || provider is not ProviderKind kind)
            return;
        newKeys[kind] = ApiKey.Password.Trim();
        UpdateKeyStatus();
    }

    private void ResetKeyEditor()
    {
        loadingKey = true;
        ApiKey.Clear();
        loadingKey = false;
        UpdateKeyStatus();
    }

    private void ClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (provider is not ProviderKind kind)
            return;
        ApiKey.Clear();
        newKeys[kind] = "";
        UpdateKeyStatus();
    }

    private void UpdateKeyStatus()
    {
        if (provider is null or ProviderKind.Codex or ProviderKind.ChatGPT)
            return;
        try
        {
            ProviderKind kind = provider.Value;
            KeyStatus.Text = newKeys.TryGetValue(kind, out string? updated)
                ? updated.Length == 0 ? "Key will be removed on save." : "New key will be stored on save."
                : SettingsStore.ReadKey(kind).Length > 0 ? "A key is saved for this Windows user." : "No key saved.";
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or FormatException)
        {
            KeyStatus.Text = "Saved key could not be read. Enter a new key to replace it.";
        }
    }

    private void UpdateChatGptStatus()
    {
        try { SetChatGptState(ChatGptConnection.ReadAccountState()); }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException)
        {
            SetChatGptState(new("The saved ChatGPT session could not be read.", false, false));
        }
    }

    private void SetChatGptState(ChatGptAccountState state)
    {
        chatGptPlanReady = state.CanUsePlan;
        ChatGptStatus.Text = state.Message;
        ConnectChatGpt.Visibility = state.CanUsePlan ? Visibility.Collapsed : Visibility.Visible;
        SignOutChatGpt.Visibility = state.CanSignOut ? Visibility.Visible : Visibility.Collapsed;
        SignOutChatGpt.Margin = new Thickness(!state.CanUsePlan && state.CanSignOut ? 7 : 0, 0, 0, 0);
        TestButton.IsEnabled = state.CanUsePlan;
        ChatGptModelStatus.Text = "";
        RefreshDefaultButton();
    }

    private async Task LoadChatGptModelsAsync()
    {
        int request = ++chatGptCatalogRequest;
        ChatGptModelStatus.Text = "Loading models…";
        ChatGptModelPicker.IsEnabled = false;
        TestButton.IsEnabled = false;
        try
        {
            ChatGptModel[] models = await ChatGptConnection.GetModelsAsync(closeCancellation.Token);
            if (!IsCurrentChatGptCatalog(request))
                return;
            string preferred = draft.Providers[ProviderKind.ChatGPT].Model;
            var choice = models.FirstOrDefault(item => item.Id == preferred);
            ChatGptModelPicker.ItemsSource = models.Prepend(AutomaticModel).ToArray();
            ChatGptModelPicker.SelectedItem = choice ?? AutomaticModel;
            ChatGptModelStatus.Text = preferred.Length > 0 && choice is null
                ? "The saved model is unavailable. Automatic is selected."
                : $"{models.Length} model(s) available.";
        }
        catch (ChatGptReconnectRequiredException)
        {
            if (IsCurrentChatGptCatalog(request))
            {
                SetChatGptState(new("ChatGPT sign-in expired. Connect again.", false, true));
                ChatGptModelPicker.ItemsSource = null;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or HttpRequestException or
                                         IOException or CryptographicException or JsonException or KeyNotFoundException)
        {
            if (IsCurrentChatGptCatalog(request))
                ChatGptModelStatus.Text = ex is InvalidOperationException ? ex.Message : "Could not load models. Select Test connection to retry.";
        }
        finally
        {
            if (IsCurrentChatGptCatalog(request))
            {
                TestButton.IsEnabled = chatGptPlanReady;
                ChatGptModelPicker.IsEnabled = chatGptPlanReady && ChatGptModelPicker.Items.Count > 0;
            }
        }
    }

    private bool IsCurrentChatGptCatalog(int request) =>
        !closed && provider == ProviderKind.ChatGPT && chatGptCatalogRequest == request;

    private async void ConnectChatGptClick(object sender, RoutedEventArgs e) => await ChangeChatGptAsync(true);
    private async void SignOutChatGptClick(object sender, RoutedEventArgs e) => await ChangeChatGptAsync(false);

    private async Task ChangeChatGptAsync(bool connect)
    {
        SaveProviderEditor();
        chatGptCatalogRequest++;
        ProviderPicker.IsEnabled = TestButton.IsEnabled = ChatGptPanel.IsEnabled = SaveButton.IsEnabled = false;
        UseAsDefault.IsEnabled = false;
        SetStatus(connect ? "Complete sign-in in your browser." : "Signing out…");
        try
        {
            if (connect)
            {
                await ChatGptConnection.ConnectAsync(closeCancellation.Token);
                if (closed)
                    return;
                UpdateChatGptStatus();
                SetStatus("");
                if (chatGptPlanReady)
                {
                    MakeCurrentProviderDefault();
                    await LoadChatGptModelsAsync();
                }
            }
            else
            {
                bool revoked = await ChatGptConnection.SignOutAsync(closeCancellation.Token);
                if (closed)
                    return;
                ChatGptModelPicker.ItemsSource = null;
                ChatGptModelPicker.IsEnabled = false;
                UpdateChatGptStatus();
                SetStatus(revoked ? "" : "Signed out locally. Check ChatGPT Settings to disconnect remote access.");
            }
        }
        catch (OperationCanceledException) { SetStatus("ChatGPT sign-in cancelled or timed out."); }
        catch (InvalidOperationException ex) { SetStatus(ex.Message); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or HttpRequestException or
                                        CryptographicException or JsonException or FormatException or KeyNotFoundException or
                                        System.ComponentModel.Win32Exception)
        {
            SetStatus("Could not verify the ChatGPT connection. Try again.");
        }
        finally
        {
            if (!closed)
            {
                ProviderPicker.IsEnabled = ChatGptPanel.IsEnabled = SaveButton.IsEnabled = true;
                TestButton.IsEnabled = chatGptPlanReady;
                RefreshDefaultButton();
            }
        }
    }

    private async void TestClick(object sender, RoutedEventArgs e)
    {
        if (provider is not ProviderKind kind)
            return;
        SaveProviderEditor();
        if (kind == ProviderKind.ChatGPT)
        {
            await LoadChatGptModelsAsync();
            return;
        }
        var saved = draft.Providers[kind];
        var settings = new ProviderSettings { Model = saved.Model, Endpoint = saved.Endpoint };
        ProviderPicker.IsEnabled = TestButton.IsEnabled = false;
        SetStatus("Testing connection…");
        try
        {
            string key = kind is ProviderKind.ChatGPT or ProviderKind.Codex ? "" :
                newKeys.TryGetValue(kind, out string? edited) ? edited : SettingsStore.ReadKey(kind);
            SetStatus(await WritingProviders.TestAsync(kind, settings, key, closeCancellation.Token));
        }
        catch (OperationCanceledException)
        {
            if (IsVisible)
                SetStatus("Connection test timed out.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            SetStatus(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or CryptographicException or
                                         System.ComponentModel.Win32Exception or JsonException or KeyNotFoundException)
        {
            SetStatus(kind == ProviderKind.Codex
                ? "Could not run Codex CLI. Check the executable path."
                : "Could not verify this provider. Check the connection and try again.");
        }
        finally { ProviderPicker.IsEnabled = TestButton.IsEnabled = true; }
    }

    private void SelectedActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingAction)
            return;
        SaveActionEditor();
        LoadActionEditor(ActionList.SelectedItem as WritingAction);
    }

    private void LoadActionEditor(WritingAction? selected)
    {
        action = selected;
        ActionEditor.IsEnabled = RemoveButton.IsEnabled = action is not null;
        int index = action is null ? -1 : draft.Actions.IndexOf(action);
        UpButton.IsEnabled = index > 0;
        DownButton.IsEnabled = index >= 0 && index < draft.Actions.Count - 1;
        ActionName.Text = action?.Name ?? "";
        ActionInstruction.Text = action?.Instruction ?? "";
        ActionLanguage.Text = action?.Language ?? "";
        ActionModel.Text = action?.Model ?? "";
        ActionProvider.SelectedItem = ActionProvider.Items.Cast<Choice>().First(choice => choice.Value == action?.Provider);
        AdvancedOverrides.IsExpanded = action?.Provider is not null || !string.IsNullOrWhiteSpace(action?.Model);
    }

    private void SaveActionEditor()
    {
        if (action is null)
            return;
        action.Name = ActionName.Text.Trim();
        action.Instruction = ActionInstruction.Text.Trim();
        action.Language = ActionLanguage.Text.Trim();
        action.Model = ActionModel.Text.Trim();
        action.Provider = (ActionProvider.SelectedItem as Choice)?.Value;
    }

    private void RefreshActions(WritingAction? selected)
    {
        changingAction = true;
        ActionList.ItemsSource = draft.Actions.ToList();
        ActionList.SelectedItem = selected;
        changingAction = false;
        LoadActionEditor(selected);
    }

    private void AddActionClick(object sender, RoutedEventArgs e)
    {
        SaveActionEditor();
        var next = new WritingAction { Name = "New action" };
        draft.Actions.Add(next);
        RefreshActions(next);
        ActionName.Focus();
        ActionName.SelectAll();
    }

    private void RemoveActionClick(object sender, RoutedEventArgs e)
    {
        if (action is null)
            return;
        int oldIndex = draft.Actions.IndexOf(action);
        draft.Actions.Remove(action);
        RefreshActions(draft.Actions.ElementAtOrDefault(Math.Min(oldIndex, draft.Actions.Count - 1)));
    }

    private void MoveUpClick(object sender, RoutedEventArgs e) => MoveAction(-1);
    private void MoveDownClick(object sender, RoutedEventArgs e) => MoveAction(1);

    private void MoveAction(int offset)
    {
        if (action is null)
            return;
        SaveActionEditor();
        int index = draft.Actions.IndexOf(action);
        int destination = index + offset;
        if (destination < 0 || destination >= draft.Actions.Count)
            return;
        (draft.Actions[index], draft.Actions[destination]) = (draft.Actions[destination], draft.Actions[index]);
        RefreshActions(action);
    }

    private void CaptureHotkey(object sender, KeyEventArgs e)
    {
        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };
        ModifierKeys modifiers = e.KeyboardDevice.Modifiers;
        if ((key == Key.Tab && modifiers is ModifierKeys.None or ModifierKeys.Shift) ||
            (key == Key.Escape && modifiers == ModifierKeys.None))
            return;

        e.Handled = true;
        if (e.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                                 or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return;

        if (Hotkey.Format(key, modifiers) is { } shortcut)
            ShowCapturedHotkey(shortcut);
        else
            SetStatus("Use Ctrl, Alt, Shift, or Win with a letter, number, or function key. F12 is reserved.");
    }

    internal void CaptureRegisteredHotkey()
    {
        if (HotkeyText.IsKeyboardFocused)
            ShowCapturedHotkey(app.Settings.Hotkey);
    }

    private void ShowCapturedHotkey(string shortcut)
    {
        HotkeyText.Text = shortcut;
        SetStatus("Select Save to use this shortcut.");
    }

    private void ReadSettingsEditors()
    {
        SaveProviderEditor();
        SaveActionEditor();
        draft.Hotkey = HotkeyText.Text.Trim();
        draft.StartWithWindows = AutoStart.IsChecked == true;
        draft.ShowRightClickPanel = RightClickPanel.IsChecked == true;
        draft.DefaultProvider = ((Choice)DefaultProvider.SelectedItem).Value!.Value;
    }

    private void RefreshSaveButtonVisibility()
    {
        if (SettingsTabs.SelectedItem != UpdatesTab)
        {
            SaveButton.Visibility = Visibility.Visible;
            DismissSettings.Content = "Cancel";
            return;
        }

        ReadSettingsEditors();
        bool hasEdits = newKeys.Count > 0 || !SettingsStore.HaveSameValues(draft, app.Settings);
        SaveButton.Visibility = hasEdits ? Visibility.Visible : Visibility.Collapsed;
        DismissSettings.Content = hasEdits ? "Cancel" : "Close";
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        ReadSettingsEditors();
        if (draft.Actions.Any(item => string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Instruction)))
        {
            SetStatus("Every action needs a name and instructions.");
            return;
        }
        try
        {
            app.SaveSettings(draft, newKeys);
            newKeys.Clear();
            ResetKeyEditor();
            RefreshSaveButtonVisibility();
            SetStatus("Settings saved.");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or
                                         UnauthorizedAccessException or CryptographicException)
        {
            SetStatus(ex.Message);
        }
    }

    private void SetStatus(string text)
    {
        Status.Text = text;
        UIElementAutomationPeer.FromElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
