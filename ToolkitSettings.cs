using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WritingToolkit;

[JsonConverter(typeof(JsonStringEnumConverter<ProviderKind>))]
public enum ProviderKind { OpenAI, Anthropic, DeepSeek, Compatible, Codex, ChatGPT }

public sealed class ProviderSettings
{
    public string Model { get; set; } = "";
    public string Endpoint { get; set; } = "";
}

public sealed class WritingAction : INotifyPropertyChanged
{
    private string name = "";
    private bool pinned;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name
    {
        get => name;
        set
        {
            if (name == value)
                return;
            name = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
            PropertyChanged?.Invoke(this, new(nameof(MenuLabel)));
        }
    }
    public string Instruction { get; set; } = "";
    public string Language { get; set; } = "";
    public ProviderKind? Provider { get; set; }
    public string Model { get; set; } = "";
    public bool Pinned
    {
        get => pinned;
        set
        {
            if (pinned == value)
                return;
            pinned = value;
            PropertyChanged?.Invoke(this, new(nameof(Pinned)));
            PropertyChanged?.Invoke(this, new(nameof(MenuLabel)));
        }
    }

    [JsonIgnore]
    public string MenuLabel => Pinned ? $"★  {Name}" : Name;

    public event PropertyChangedEventHandler? PropertyChanged;

    public override string ToString() => MenuLabel;
}

public sealed class ToolkitSettings
{
    public ProviderKind DefaultProvider { get; set; } = ProviderKind.OpenAI;
    public AppearanceTheme Theme { get; set; } = AppearanceTheme.FluentTeal;
    public string Hotkey { get; set; } = "Ctrl+Alt+W";
    public bool StartWithWindows { get; set; }
    public bool ShowRightClickPanel { get; set; }
    public Dictionary<ProviderKind, ProviderSettings> Providers { get; set; } = new()
    {
        [ProviderKind.OpenAI] = new() { Model = "gpt-5-mini" },
        [ProviderKind.Anthropic] = new() { Model = "claude-sonnet-4-6" },
        [ProviderKind.DeepSeek] = new() { Model = "deepseek-flash" },
        [ProviderKind.Compatible] = new(),
        [ProviderKind.Codex] = new(),
        [ProviderKind.ChatGPT] = new()
    };

    public List<WritingAction> Actions { get; set; } =
    [
        new() { Name = "Check grammar", Instruction = "Correct grammar, spelling and punctuation. Preserve the original language, meaning and tone.", Pinned = true },
        new() { Name = "Translate to Bahasa Melayu", Instruction = "Detect the source language and translate naturally for a Malaysian audience.", Language = "Bahasa Melayu (Malaysia)", Pinned = true },
        new() { Name = "Translate to English", Instruction = "Detect the source language and produce clear, idiomatic English.", Language = "English", Pinned = true },
        new() { Name = "Make it friendly", Instruction = "Rewrite in a warm, conversational tone. Preserve the original language and meaning.", Pinned = true },
        new() { Name = "Make it professional", Instruction = "Rewrite in a clear, professional tone. Preserve the original language and meaning." },
        new() { Name = "Make it formal", Instruction = "Rewrite in a formal, respectful tone. Preserve the original language and meaning." },
        new() { Name = "Make it casual", Instruction = "Rewrite in a casual, natural tone. Preserve the original language and meaning." }
    ];

    public static string ProviderName(ProviderKind provider) => provider switch
    {
        ProviderKind.OpenAI => "OpenAI API",
        ProviderKind.Anthropic => "Anthropic API",
        ProviderKind.DeepSeek => "DeepSeek API",
        ProviderKind.Compatible => "Custom OpenAI-compatible",
        ProviderKind.Codex => "Codex CLI (ChatGPT login or API key)",
        ProviderKind.ChatGPT => "ChatGPT subscription",
        _ => provider.ToString()
    };
}

internal static class SettingsStore
{
    internal static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WritingToolkit", "Data");
    private static readonly string SettingsPath = Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private sealed record SavedSettings(ToolkitSettings Settings, Dictionary<ProviderKind, string> Keys);

    public static bool HasSavedSettings => File.Exists(SettingsPath);

    public static ToolkitSettings Load() => ReadSaved().Settings;

    private static SavedSettings ReadSaved()
    {
        if (!File.Exists(SettingsPath))
            return new(new ToolkitSettings(), []);
        using var json = JsonDocument.Parse(File.ReadAllBytes(SettingsPath));
        var root = json.RootElement;
        var document = root.TryGetProperty("Settings", out _)
            ? root.Deserialize<SavedSettings>(JsonOptions)
            : new(root.Deserialize<ToolkitSettings>(JsonOptions) ?? new(), []);
        var loaded = document?.Settings ?? throw new InvalidDataException("Settings file is empty.");
        foreach (var entry in new ToolkitSettings().Providers)
            loaded.Providers.TryAdd(entry.Key, entry.Value);
        return document;
    }

    public static ToolkitSettings Copy(ToolkitSettings settings) =>
        JsonSerializer.Deserialize<ToolkitSettings>(JsonSerializer.Serialize(settings, JsonOptions), JsonOptions)!;

    internal static bool HaveSameValues(ToolkitSettings first, ToolkitSettings second) =>
        JsonSerializer.Serialize(first, JsonOptions) == JsonSerializer.Serialize(second, JsonOptions);

    public static void Save(ToolkitSettings settings, Dictionary<ProviderKind, string> pendingKeys)
    {
        Dictionary<ProviderKind, string> keys;
        try { keys = ReadSaved().Keys; }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { keys = []; }
        foreach (var entry in pendingKeys)
        {
            keys[entry.Key] = entry.Value.Length == 0
                ? ""
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(entry.Value), null, DataProtectionScope.CurrentUser));
        }
        WriteAtomic(SettingsPath, JsonSerializer.SerializeToUtf8Bytes(new SavedSettings(settings, keys), JsonOptions));
    }

    public static string ReadKey(ProviderKind provider)
    {
        if (!ReadSaved().Keys.TryGetValue(provider, out string? encrypted))
            return ReadProtected($"{provider}.key");
        return encrypted.Length == 0 ? "" : Encoding.UTF8.GetString(
            ProtectedData.Unprotect(Convert.FromBase64String(encrypted), null, DataProtectionScope.CurrentUser));
    }

    internal static string ReadProtected(string file)
    {
        string path = Path.Combine(Folder, file);
        return File.Exists(path)
            ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser))
            : "";
    }

    internal static void WriteProtected(string file, string value)
    {
        string path = Path.Combine(Folder, file);
        if (value.Length == 0)
            File.Delete(path);
        else
            WriteAtomic(path, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    internal static void WriteAtomic(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string staging = path + ".new";
        try
        {
            File.WriteAllBytes(staging, bytes);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
