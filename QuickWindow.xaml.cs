using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace WritingToolkit;

public partial class QuickWindow : Window
{
    private readonly App app;
    private readonly TextSelection? selection;
    private readonly bool atCursor;
    private CancellationTokenSource? currentRun;
    private WritingAction? activeAction;
    private bool syncingActions;
    private bool replacing;

    internal QuickWindow(App app, TextSelection? selection, bool atCursor)
    {
        this.app = app;
        this.selection = selection;
        this.atCursor = atCursor;
        InitializeComponent();
        SourceText.Text = selection?.Text.Length <= WindowsIntegration.TextLimit ? selection.Text : "";
        SetStatus(selection?.Text.Length > WindowsIntegration.TextLimit
            ? $"Select up to {WindowsIntegration.TextLimit:N0} characters, or paste a shorter section here."
            : SourceText.Text.Length == 0 ? "Paste or type text to get started." : "");
        RefreshActions();
        Loaded += (_, _) =>
        {
            Place();
            if (SourceText.Text.Length > 0)
                FocusWritingAction();
            else
                SourceText.Focus();
        };
        Closed += (_, _) => currentRun?.Cancel();
        WindowStartupLocation = atCursor ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen;
    }

    internal void RefreshActions()
    {
        string? actionId = activeAction?.Id;
        var actions = app.Settings.Actions.OrderByDescending(action => action.Pinned).ToList();
        var pins = actions.TakeWhile(action => action.Pinned).Take(3).ToArray();
        var more = actions.Skip(pins.Length).ToArray();
        syncingActions = true;
        try
        {
            PinnedActions.Children.Clear();
            PinnedActions.Columns = Math.Max(1, pins.Length);
            for (int index = 0; index < pins.Length; index++)
            {
                WritingAction action = pins[index];
                var choice = new RadioButton
                {
                    Style = (Style)FindResource("PinnedActionButton"),
                    GroupName = "SpofixPinnedActions",
                    Tag = action,
                    Content = new TextBlock { Text = action.Name, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    Margin = new Thickness(0, 0, index + 1 == pins.Length ? 0 : 8, 0),
                    ToolTip = action.Name
                };
                AutomationProperties.SetName(choice, action.Name);
                choice.Checked += PinnedActionChanged;
                PinnedActions.Children.Add(choice);
            }
            Actions.ItemsSource = more;
            PinnedActions.Visibility = pins.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            MoreActions.Visibility = more.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { syncingActions = false; }

        SetActiveAction(actions.FirstOrDefault(action => action.Id == actionId) ?? actions.FirstOrDefault());
    }

    private void FocusWritingAction()
    {
        var selectedPin = PinnedActions.Children.OfType<RadioButton>().FirstOrDefault(button => button.IsChecked == true);
        if (selectedPin is not null)
            selectedPin.Focus();
        else if (MoreActions.IsVisible)
            Actions.Focus();
        else
            SourceText.Focus();
    }

    private void SetActiveAction(WritingAction? action)
    {
        syncingActions = true;
        try
        {
            activeAction = action;
            var choices = PinnedActions.Children.OfType<RadioButton>();
            var pin = choices.FirstOrDefault(button => ReferenceEquals(button.Tag, action));
            foreach (RadioButton button in choices)
                button.IsChecked = button == pin;
            Actions.SelectedItem = pin is null ? action : null;
        }
        finally { syncingActions = false; }

        UpdateProviderLabel();
        InvalidateResult();
        RefreshPrimaryAction();
    }

    private void UpdateProviderLabel()
    {
        if (ProviderLabel is null || Actions is null || RunButton is null)
            return;
        if (activeAction is { } action)
        {
            var provider = action.Provider ?? app.Settings.DefaultProvider;
            string model = string.IsNullOrWhiteSpace(action.Model) ? app.Settings.Providers[provider].Model : action.Model;
            if (provider == ProviderKind.ChatGPT && string.IsNullOrWhiteSpace(model))
                model = "Automatic";
            ProviderLabel.Text = ToolkitSettings.ProviderName(provider) + (string.IsNullOrWhiteSpace(model) ? "" : $"  ·  {model}");
        }
        else
            ProviderLabel.Text = "Add a writing action in Settings.";
        RunButton.IsEnabled = activeAction is not null;
    }

    private void Place()
    {
        if (atCursor)
            WindowsIntegration.PlaceAtCursor(this);
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        e.Handled = true;
        DragMove();
    }

    private void FitResult() => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
    {
        if (IsVisible && atCursor)
            WindowsIntegration.FitToWorkArea(this);
    });

    private void SetStatus(string text)
    {
        Status.Text = text;
        UIElementAutomationPeer.FromElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void SourceChanged(object sender, TextChangedEventArgs e) => InvalidateResult();

    private void PinnedActionChanged(object sender, RoutedEventArgs e)
    {
        if (!syncingActions && ((RadioButton)sender).Tag is WritingAction action && !ReferenceEquals(activeAction, action))
            SetActiveAction(action);
    }

    private void MoreActionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncingActions && Actions.SelectedItem is WritingAction action && !ReferenceEquals(activeAction, action))
            SetActiveAction(action);
    }

    private void RefreshPrimaryAction()
    {
        bool hasResult = ResultPanel.Visibility == Visibility.Visible;
        if (currentRun is null && !hasResult)
            RunButton.SetResourceReference(StyleProperty, "PrimaryButton");
        else
            RunButton.ClearValue(StyleProperty);
        if (hasResult && !ReplaceButton.IsEnabled)
            CopyButton.SetResourceReference(StyleProperty, "PrimaryButton");
        else
            CopyButton.ClearValue(StyleProperty);
        ReplaceButton.Visibility = ReplaceButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InvalidateResult()
    {
        if (ResultPanel is null || ResultPanel.Visibility != Visibility.Visible)
            return;
        ResultPanel.Visibility = Visibility.Collapsed;
        ResultText.Clear();
        ReplaceButton.IsEnabled = false;
        SetStatus("");
        RefreshPrimaryAction();
    }

    private async void RunClick(object sender, RoutedEventArgs e) => await RunAsync();

    private async Task RunAsync()
    {
        if (currentRun is not null)
        {
            currentRun.Cancel();
            return;
        }
        if (activeAction is not { } action || replacing)
            return;
        string source = SourceText.Text;
        if (string.IsNullOrWhiteSpace(source) || source.Length > WindowsIntegration.TextLimit)
        {
            SetStatus($"Enter 1–{WindowsIntegration.TextLimit:N0} characters to continue.");
            return;
        }

        var provider = action.Provider ?? app.Settings.DefaultProvider;
        using var cancel = new CancellationTokenSource();
        currentRun = cancel;
        Actions.IsEnabled = false;
        PinnedActions.IsEnabled = false;
        SourceText.IsReadOnly = true;
        RunButton.Content = "_Cancel";
        InvalidateResult();
        RefreshPrimaryAction();
        SetStatus($"Running {action.Name}…");
        try
        {
            string result = await WritingProviders.RewriteAsync(provider, app.Settings.Providers[provider],
                provider is ProviderKind.ChatGPT or ProviderKind.Codex ? "" : SettingsStore.ReadKey(provider), action, source, cancel.Token);
            ResultText.Text = result;
            ResultPanel.Visibility = Visibility.Visible;
            ReplaceButton.IsEnabled = selection?.Editable == true && selection.Text == source;
            RefreshPrimaryAction();
            SetStatus("Result ready.");
            FitResult();
        }
        catch (OperationCanceledException) { SetStatus("Cancelled."); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            SetStatus(ex is System.ComponentModel.Win32Exception
                ? "Codex CLI could not start. Check the executable path in Settings." : ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or KeyNotFoundException or FormatException or
                                         System.Security.Cryptography.CryptographicException)
        {
            SetStatus("Could not get a result. Check the provider connection in Settings and try again.");
        }
        finally
        {
            currentRun = null;
            Actions.IsEnabled = true;
            PinnedActions.IsEnabled = true;
            SourceText.IsReadOnly = false;
            RunButton.Content = "_Run";
            RefreshPrimaryAction();
        }
    }

    private void CopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ResultText.Text);
            SetStatus("Result copied.");
        }
        catch (System.Runtime.InteropServices.ExternalException) { SetStatus("Clipboard is busy. Try again."); }
    }

    private async void ReplaceClick(object sender, RoutedEventArgs e)
    {
        if (replacing || selection is null || !ReplaceButton.IsEnabled)
            return;
        replacing = true;
        try
        {
            Topmost = false;
            if (await WindowsIntegration.ReplaceAsync(selection, ResultText.Text))
                Close();
            else if (IsVisible)
            {
                Topmost = true;
                Activate();
                ReplaceButton.IsEnabled = false;
                RefreshPrimaryAction();
                CopyButton.Focus();
                SetStatus("Could not confirm the original selection. Copy the result, then paste it in the source app.");
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Topmost = true;
            SetStatus("Clipboard is busy. Try again.");
        }
        finally { replacing = false; }
    }

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        if (currentRun is not null || replacing)
            return;
        Topmost = false;
        app.OpenSettings(this);
        Topmost = true;
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        if (!replacing)
            Close();
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !replacing && !Actions.IsDropDownOpen)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            await RunAsync();
        }
    }
}
