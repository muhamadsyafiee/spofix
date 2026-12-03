using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace WritingToolkit;

public partial class FeedbackWindow : Window
{
    private readonly FeedbackStore store;

    internal FeedbackWindow(FeedbackStore store)
    {
        this.store = store;
        InitializeComponent();
        try { DisplayHistory(store.Read()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            HistoryStatus.Text = "Could not read saved feedback.";
        }
        Loaded += (_, _) => Category.Focus();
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
            DisplayHistory(store.Add(new(category, title, Details.Text.Trim(), DateTimeOffset.Now)));
            FeedbackTitle.Clear();
            Details.Clear();
            SetStatus("Feedback saved.");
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
