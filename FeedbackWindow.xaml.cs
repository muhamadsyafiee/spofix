using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace WritingToolkit;

public partial class FeedbackWindow : Window
{
    private readonly FeedbackStore store;
    private readonly FeedbackDelivery delivery;
    private bool closed;

    internal FeedbackWindow(FeedbackStore store, FeedbackDelivery delivery)
    {
        this.store = store;
        this.delivery = delivery;
        InitializeComponent();
        RefreshHistory();
        delivery.Sent += FeedbackSent;
        Closed += (_, _) =>
        {
            closed = true;
            delivery.Sent -= FeedbackSent;
        };
        Loaded += (_, _) => Category.Focus();
    }

    private void FeedbackSent() => Dispatcher.InvokeAsync(() =>
    {
        if (!closed)
            RefreshHistory();
    });

    private void RefreshHistory()
    {
        try { DisplayHistory(store.Read()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            HistoryStatus.Visibility = Visibility.Visible;
            HistoryStatus.Text = "Could not read saved feedback.";
        }
    }

    private void SaveFeedback(object sender, RoutedEventArgs e)
    {
        if (Category.SelectedItem is not ComboBoxItem { Content: string category })
        {
            SetStatus("Choose a category.");
            Category.Focus();
            return;
        }
        string title = FeedbackTitle.Text.Trim();
        if (title.Length == 0)
        {
            SetStatus("Enter a title.");
            FeedbackTitle.Focus();
            return;
        }

        try
        {
            DisplayHistory(store.Add(new(category, title, Details.Text.Trim(), DateTimeOffset.Now, Guid.NewGuid())));
            FeedbackTitle.Clear();
            Details.Clear();
            SetStatus("Feedback saved and queued for delivery.");
            delivery.SendPending();
            FeedbackTitle.Focus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SetStatus("Could not save feedback. Your draft is still here.");
        }
    }

    private void DisplayHistory(IReadOnlyList<FeedbackEntry> entries)
    {
        Entries.ItemsSource = entries;
        HistoryStatus.Text = entries.Count == 0 ? "No feedback saved yet." : "";
        HistoryStatus.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetStatus(string text)
    {
        FormStatus.Text = text;
        UIElementAutomationPeer.FromElement(FormStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
