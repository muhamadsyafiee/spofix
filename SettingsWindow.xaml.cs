using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;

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
    private ProviderKind? provider;
    private WritingAction? action;
    private bool loadingKey;
    private bool changingAction;

    internal SettingsWindow(App app)
    {
        this.app = app;
        draft = SettingsStore.Copy(app.Settings);
        InitializeComponent();
        Accent.Background = SystemParameters.HighContrast ? SystemColors.HighlightBrush : new SolidColorBrush(Color.FromRgb(13, 118, 103));
        var providers = Enum.GetValues<ProviderKind>().Select(kind => new Choice(kind, ToolkitSettings.ProviderName(kind))).ToList();
        DefaultProvider.ItemsSource = providers;
        DefaultProvider.SelectedItem = providers.First(choice => choice.Value == draft.DefaultProvider);
        ProviderPicker.ItemsSource = providers;
        ProviderPicker.SelectedItem = DefaultProvider.SelectedItem;
        ActionProvider.ItemsSource = new[] { new Choice(null, "Use default provider") }.Concat(providers).ToList();
        HotkeyText.Text = draft.Hotkey;
        AutoStart.IsChecked = draft.StartWithWindows;
        RefreshActions(draft.Actions.FirstOrDefault());
        Closed += (_, _) => { closeCancellation.Cancel(); closeCancellation.Dispose(); };
    }

    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        SaveProviderEditor();
        if (ProviderPicker.SelectedItem is not Choice { Value: ProviderKind kind })
            return;
        provider = kind;
        var settings = draft.Providers[kind];
        ProviderModel.Text = settings.Model;
        Endpoint.Text = settings.Endpoint;
        EndpointPanel.Visibility = kind is ProviderKind.Compatible or ProviderKind.Codex ? Visibility.Visible : Visibility.Collapsed;
        EndpointLabel.Content = kind == ProviderKind.Codex ? "Codex .exe path (optional)" : "Base _URL";
        KeyPanel.Visibility = kind is ProviderKind.Codex or ProviderKind.ChatGPT ? Visibility.Collapsed : Visibility.Visible;
        ChatGptPanel.Visibility = kind == ProviderKind.ChatGPT ? Visibility.Visible : Visibility.Collapsed;
        loadingKey = true;
        ApiKey.Clear();
        loadingKey = false;
        UpdateKeyStatus();
        if (kind == ProviderKind.ChatGPT)
            UpdateChatGptStatus();
        ProviderHelp.Text = kind switch
        {
            ProviderKind.Codex => "Uses your local Codex CLI login. Run codex login first. Leave the model blank to use the CLI default.",
            ProviderKind.ChatGPT => "Approve plan access in your browser. Leave the model blank to use the first available model, or use Test connection to check a model.",
            ProviderKind.Compatible => "Use a Chat Completions base URL such as https://example.com/v1. Local loopback HTTP and blank keys are supported.",
            _ => "Enter a key from your provider. Testing sends a short sample and may use API quota."
        };
        SetStatus("");
    }

    private void SaveProviderEditor()
    {
        if (provider is not ProviderKind kind)
            return;
        draft.Providers[kind].Model = ProviderModel.Text.Trim();
        draft.Providers[kind].Endpoint = Endpoint.Text.Trim();
    }

    private void ApiKeyChanged(object sender, RoutedEventArgs e)
    {
        if (loadingKey || provider is not ProviderKind kind)
            return;
        newKeys[kind] = ApiKey.Password.Trim();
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
        try { ChatGptStatus.Text = ChatGptConnection.Status; }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException)
        {
            ChatGptStatus.Text = "The saved ChatGPT session could not be read.";
        }
    }

    private async void ConnectChatGptClick(object sender, RoutedEventArgs e) => await ChangeChatGptAsync(true);
    private async void SignOutChatGptClick(object sender, RoutedEventArgs e) => await ChangeChatGptAsync(false);

    private async Task ChangeChatGptAsync(bool connect)
    {
        ProviderPicker.IsEnabled = TestButton.IsEnabled = ChatGptPanel.IsEnabled = false;
        SetStatus(connect ? "Complete sign-in in your browser." : "Signing out…");
        try
        {
            if (connect)
            {
                await ChatGptConnection.ConnectAsync(closeCancellation.Token);
                SetStatus("");
            }
            else
            {
                bool revoked = await ChatGptConnection.SignOutAsync(closeCancellation.Token);
                SetStatus(revoked ? "" : "Signed out locally. Check ChatGPT Settings to disconnect remote access.");
            }
            UpdateChatGptStatus();
        }
        catch (OperationCanceledException) { SetStatus("ChatGPT sign-in cancelled or timed out."); }
        catch (InvalidOperationException ex) { SetStatus(ex.Message); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or HttpRequestException or
                                        CryptographicException or JsonException or FormatException or KeyNotFoundException or
                                        System.ComponentModel.Win32Exception)
        {
            SetStatus("Could not verify the ChatGPT connection. Try again.");
        }
        finally { ProviderPicker.IsEnabled = TestButton.IsEnabled = ChatGptPanel.IsEnabled = true; }
    }

    private async void TestClick(object sender, RoutedEventArgs e)
    {
        if (provider is not ProviderKind kind)
            return;
        SaveProviderEditor();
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
        RefreshActions(ActionList.SelectedItem as WritingAction);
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
        ActionPinned.IsChecked = action?.Pinned ?? false;
        ActionModel.Text = action?.Model ?? "";
        ActionProvider.SelectedItem = ActionProvider.Items.Cast<Choice>().First(choice => choice.Value == action?.Provider);
    }

    private void SaveActionEditor()
    {
        if (action is null)
            return;
        action.Name = ActionName.Text.Trim();
        action.Instruction = ActionInstruction.Text.Trim();
        action.Language = ActionLanguage.Text.Trim();
        action.Model = ActionModel.Text.Trim();
        action.Pinned = ActionPinned.IsChecked == true;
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

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        SaveProviderEditor();
        SaveActionEditor();
        draft.Hotkey = HotkeyText.Text.Trim();
        draft.StartWithWindows = AutoStart.IsChecked == true;
        draft.DefaultProvider = ((Choice)DefaultProvider.SelectedItem).Value!.Value;
        if (draft.Actions.Any(item => string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Instruction)))
        {
            SetStatus("Every action needs a name and instructions.");
            return;
        }
        try
        {
            app.SaveSettings(draft, newKeys);
            DialogResult = true;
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
