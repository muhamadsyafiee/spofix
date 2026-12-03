using System.Text.Json;

namespace WritingToolkit;

internal sealed record FeedbackEntry(string Category, string Title, string Details, DateTimeOffset CreatedAt);

internal sealed class FeedbackStore(string folder)
{
    private readonly string path = Path.Combine(folder, "feedback.json");

    internal List<FeedbackEntry> Read()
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
        List<FeedbackEntry> entries = Read();
        entries.Insert(0, feedback);
        SettingsStore.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(entries));
        return entries;
    }
}
