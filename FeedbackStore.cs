using System.Text.Json;
using System.Text.Json.Serialization;

namespace WritingToolkit;

internal sealed record FeedbackEntry(string Category, string Title, string Details, DateTimeOffset CreatedAt,
    Guid? DeliveryId = null, DateTimeOffset? SentAt = null)
{
    [JsonIgnore]
    public string DeliveryStatus => SentAt.HasValue ? "Sent to Google Sheets" :
        DeliveryId.HasValue ? "Waiting to send" : "Stored on this PC";
}

internal sealed class FeedbackStore(string folder)
{
    private readonly string path = Path.Combine(folder, "feedback.json");
    private readonly object gate = new();

    internal List<FeedbackEntry> Read()
    {
        lock (gate)
            return ReadCore();
    }

    private List<FeedbackEntry> ReadCore()
    {
        try
        {
            return JsonSerializer.Deserialize<List<FeedbackEntry>>(File.ReadAllBytes(path))
                ?? throw new JsonException("Feedback history must be a list.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    internal IReadOnlyList<FeedbackEntry> Add(FeedbackEntry feedback)
    {
        lock (gate)
        {
            List<FeedbackEntry> entries = ReadCore();
            entries.Insert(0, feedback);
            SettingsStore.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(entries));
            return entries;
        }
    }

    internal void MarkSent(Guid deliveryId)
    {
        lock (gate)
        {
            List<FeedbackEntry> entries = ReadCore();
            int index = entries.FindIndex(entry => entry.DeliveryId == deliveryId && entry.SentAt is null);
            if (index < 0)
                return;
            entries[index] = entries[index] with { SentAt = DateTimeOffset.UtcNow };
            SettingsStore.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(entries));
        }
    }
}
