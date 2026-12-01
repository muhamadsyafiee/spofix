using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WritingToolkit;

public partial class QuickWindow : Window
{
    private readonly App app;
    private readonly TextSelection? selection;
    private readonly bool atCursor;
    private CancellationTokenSource? currentRun;
    private bool replacing;

    internal QuickWindow(App app, TextSelection? selection, string? suppliedText, bool atCursor)
    {
        this.app = app;
        this.selection = selection;
        this.atCursor = atCursor;
        InitializeComponent();
        bool highContrast = SystemParameters.HighContrast;
        Color color = SystemColors.WindowColor;
        Surface.Background = highContrast ? SystemColors.WindowBrush : new SolidColorBrush(Color.FromArgb(248, color.R, color.G, color.B));
        Foreground = SystemColors.WindowTextBrush;
        Accent.Background = highContrast ? SystemColors.HighlightBrush : new SolidColorBrush(Color.FromRgb(13, 118, 103));
        SourceText.Text = suppliedText ?? (selection?.Text.Length <= WindowsIntegration.TextLimit ? selection.Text : "");
        SetStatus(selection?.Text.Length > WindowsIntegration.TextLimit
            ? $"Select up to {WindowsIntegration.TextLimit:N0} characters, or paste a shorter section here."
            : SourceText.Text.Length == 0 ? "Paste or type text to get started." : "");
        RefreshActions();
        Loaded += (_, _) =>
        {
            Place();
            if (SourceText.Text.Length > 0)
                Actions.Focus();
            else
                SourceText.Focus();
        };
        Closed += (_, _) => currentRun?.Cancel();
        WindowStartupLocation = atCursor ? WindowStartupLocation.Manual : WindowStartupLocation.CenterScreen;
    }

    internal void RefreshActions()
    {
        string? actionId = (Actions.SelectedItem as WritingAction)?.Id;
        var actions = app.Settings.Actions.OrderByDescending(action => action.Pinned).ToList();
        Actions.ItemsSource = actions;
        Actions.SelectedItem = actions.FirstOrDefault(action => action.Id == actionId) ?? actions.FirstOrDefault();
        UpdateProviderLabel();
    }

    private void UpdateProviderLabel()
    {
        if (ProviderLabel is null || Actions is null || RunButton is null)
            return;
        if (Actions.SelectedItem is WritingAction action)
        {
            var provider = action.Provider ?? app.Settings.DefaultProvider;
            string model = string.IsNullOrWhiteSpace(action.Model) ? app.Settings.Providers[provider].Model : action.Model;
            if (provider == ProviderKind.ChatGPT && string.IsNullOrWhiteSpace(model))
                model = "Automatic";
            ProviderLabel.Text = ToolkitSettings.ProviderName(provider) + (string.IsNullOrWhiteSpace(model) ? "" : $"  ·  {model}");
        }
        else
            ProviderLabel.Text = "Add a writing action in Settings.";
        RunButton.IsEnabled = Actions.SelectedItem != null;
    }

    private void Place()
    {
        if (atCursor)
            WindowsIntegration.PlaceAtCursor(this);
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

    private void ActionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateProviderLabel();
        InvalidateResult();
    }

    private void InvalidateResult()
    {
        if (ResultPanel is null || ResultPanel.Visibility != Visibility.Visible)
            return;
        ResultPanel.Visibility = Visibility.Collapsed;
        ResultText.Clear();
        SetStatus("");
    }

    private async void RunClick(object sender, RoutedEventArgs e) => await RunAsync();

    private async Task RunAsync()
    {
        if (currentRun is not null)
        {
            currentRun.Cancel();
            return;
        }
        if (Actions.SelectedItem is not WritingAction action)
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
        SourceText.IsReadOnly = true;
        RunButton.Content = "_Cancel";
        InvalidateResult();
        SetStatus($"Running {action.Name}…");
        try
        {
            string result = await WritingProviders.RewriteAsync(provider, app.Settings.Providers[provider],
                provider is ProviderKind.ChatGPT or ProviderKind.Codex ? "" : SettingsStore.ReadKey(provider), action, source, cancel.Token);
            ResultText.Text = result;
            ResultPanel.Visibility = Visibility.Visible;
            ReplaceButton.IsEnabled = selection?.Editable == true && selection.Text == source;
            ReplaceButton.ToolTip = ReplaceButton.IsEnabled ? null : "Copy the result to use it in another app.";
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
            SourceText.IsReadOnly = false;
            RunButton.Content = "_Run";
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
