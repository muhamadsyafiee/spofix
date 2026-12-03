using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;

namespace WritingToolkit;

internal sealed class SpofixUpdates
{
    private sealed record SavedState(UpdateRelease? Pending = null, string? NotifiedTag = null, DateTimeOffset? CheckedAt = null);

    private readonly GitHubUpdateFeed feed;
    private readonly string statePath;
    private readonly string installFolder;
    private SavedState state;

    internal Version Installed { get; }
    internal UpdateRelease? Pending => state.Pending;
    internal DateTimeOffset? CheckedAt => state.CheckedAt;
    internal bool Checking { get; private set; }
    internal bool Installing { get; private set; }
    internal bool RequiresInstallation => !string.Equals(Environment.ProcessPath, Path.Combine(installFolder, "Spofix.exe"),
        StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.Combine(installFolder, "Install.ps1"));
    internal string Message { get; private set; }
    internal event Action? Changed;
    internal event Action<UpdateRelease>? UpdateAvailable;

    internal SpofixUpdates() : this(new GitHubUpdateFeed(), InstalledAssemblyVersion(), SettingsStore.Folder) { }

    internal SpofixUpdates(GitHubUpdateFeed feed, Version installed, string folder)
    {
        this.feed = feed;
        Installed = installed;
        statePath = Path.Combine(folder, "updates.json");
        installFolder = Path.GetDirectoryName(folder)!;
        state = ReadState();
        if (state.Pending?.Version <= installed)
            state = state with { Pending = null };
        Message = File.Exists(Path.Combine(folder, "last-update-error.txt"))
            ? "The last installation could not finish. Check again or retry the saved update."
            : AvailableMessage();
    }

    internal async Task CheckAsync(bool notify, CancellationToken cancellation)
    {
        if (Checking || Installing)
            return;
        Checking = true;
        Report("Checking GitHub for updates…");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            UpdateRelease? release = await feed.FindNewerAsync(Installed, deadline.Token);
            bool shouldNotify = notify && release is not null && state.NotifiedTag != release.Tag;
            state = state with
            {
                Pending = release,
                CheckedAt = DateTimeOffset.UtcNow,
                NotifiedTag = shouldNotify ? release!.Tag : state.NotifiedTag
            };
            SaveState();
            Message = AvailableMessage();
            if (shouldNotify)
                UpdateAvailable?.Invoke(release!);
        }
        catch (OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested)
                Message = "Update check timed out. Try again.";
        }
        catch (Exception ex) when (IsUpdateFailure(ex))
        {
            Message = ex is InvalidOperationException ? ex.Message : "Could not check for updates. Try again.";
        }
        finally
        {
            Checking = false;
            Changed?.Invoke();
        }
    }

    internal void Postpone()
    {
        if (Pending is not { } release || Checking || Installing)
            return;
        state = state with { NotifiedTag = release.Tag };
        try
        {
            SaveState();
            Report($"Spofix {release.Version} is saved for later.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not save the reminder. The update is still available.");
        }
    }

    internal async Task<bool> StartInstallAsync(CancellationToken cancellation)
    {
        if (Checking || Installing || Pending is not { } chosen)
            return false;

        Installing = true;
        DirectoryInfo? staging = null;
        bool handedOff = false;
        Report("Confirming the update package…");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromMinutes(12));
            UpdateRelease? live = await feed.FindNewerAsync(Installed, deadline.Token);
            if (live is null || live != chosen)
            {
                state = state with { Pending = live, CheckedAt = DateTimeOffset.UtcNow };
                SaveState();
                Message = live is null ? "This update is no longer offered." : "A different release is now available. Check it before updating.";
                return false;
            }

            staging = Directory.CreateTempSubdirectory("Spofix-update-");
            var progress = new Progress<int>(percent =>
            {
                if (Installing && !handedOff)
                    Report(percent == 100 ? "Verifying and preparing the update…" : $"Downloading update… {percent}%");
            });
            await Task.Run(() => feed.StageAsync(live, staging.FullName, progress, deadline.Token), deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            string? version = FileVersionInfo.GetVersionInfo(Path.Combine(staging.FullName, "Spofix.exe")).FileVersion;
            if (!Version.TryParse(version, out var binary) || binary.Major != live.Version.Major ||
                binary.Minor != live.Version.Minor || binary.Build != live.Version.Build)
                throw new InvalidDataException("The update package version does not match the release.");

            Report("Restarting Spofix to install the update…");
            using var process = Process.Start(InstallerStartInfo(staging.FullName))
                ?? throw new InvalidOperationException("Could not launch the update installer.");
            handedOff = true;
            return true;
        }
        catch (OperationCanceledException)
        {
            if (!cancellation.IsCancellationRequested)
                Message = "The update download timed out. Try again.";
            return false;
        }
        catch (Exception ex) when (IsUpdateFailure(ex))
        {
            Message = ex is InvalidDataException or InvalidOperationException
                ? ex.Message : "Could not prepare the update. Try again.";
            return false;
        }
        finally
        {
            if (!handedOff)
            {
                if (staging is not null)
                {
                    try { staging.Delete(recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                Installing = false;
                Changed?.Invoke();
            }
        }
    }

    private ProcessStartInfo InstallerStartInfo(string folder)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };
        foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                     Path.Combine(folder, "Install.ps1"), "-Update", "-PackageRoot", folder,
                     "-WaitForProcessId", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            start.ArgumentList.Add(arg);
        return start;
    }

    private string AvailableMessage() => Pending is { } release
        ? $"Spofix {release.Version} is available."
        : CheckedAt is null ? "Check GitHub Releases for a newer version." : "Spofix is up to date.";

    private void Report(string message)
    {
        Message = message;
        Changed?.Invoke();
    }

    private SavedState ReadState()
    {
        try
        {
            if (File.Exists(statePath))
                return JsonSerializer.Deserialize<SavedState>(File.ReadAllBytes(statePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    private void SaveState() =>
        SettingsStore.WriteAtomic(statePath, JsonSerializer.SerializeToUtf8Bytes(state));

    private static Version InstalledAssemblyVersion()
    {
        Version version = typeof(SpofixUpdates).Assembly.GetName().Version!;
        return new(version.Major, version.Minor, version.Build);
    }

    private static bool IsUpdateFailure(Exception exception) =>
        exception is IOException or InvalidDataException or HttpRequestException or JsonException or InvalidOperationException or
                     UnauthorizedAccessException or Win32Exception or KeyNotFoundException or FormatException;
}
