using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace WritingToolkit;

internal sealed class FeedbackDelivery(FeedbackStore store, CancellationToken stopping, HttpClient? transport = null)
{
    private static readonly Uri Configuration = new("https://raw.githubusercontent.com/muhamadsyafiee/spofix/main/feedback-endpoint.json");
    private static readonly HttpClient DefaultTransport = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(12),
        MaxResponseContentBufferSize = 64 * 1024
    };
    private readonly HttpClient http = transport ?? DefaultTransport;
    private int sending;

    internal event Action? Sent;

    internal void SendPending() => _ = Task.Run(FlushAsync, stopping);

    internal async Task RunAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        try
        {
            SendPending();
            while (await timer.WaitForNextTickAsync(stopping))
                SendPending();
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    internal async Task FlushAsync()
    {
        if (Interlocked.Exchange(ref sending, 1) != 0)
            return;

        try
        {
            FeedbackEntry[] pending = store.Read().Where(entry => entry.DeliveryId.HasValue && entry.SentAt is null)
                .Reverse().Take(20).ToArray();
            if (pending.Length == 0)
                return;

            using var config = await http.GetAsync(Configuration, stopping);
            if (!config.IsSuccessStatusCode)
                return;
            using var document = JsonDocument.Parse(await config.Content.ReadAsStringAsync(stopping));
            if (!document.RootElement.TryGetProperty("endpoint", out var value) || value.ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(value.GetString(), UriKind.Absolute, out var endpoint) || !IsAppsScriptEndpoint(endpoint))
                return;

            foreach (var entry in pending)
            {
                Guid id = entry.DeliveryId!.Value;
                using var payload = JsonContent.Create(new { id, entry.Category, entry.Title, entry.Details });
                using var response = await http.PostAsync(endpoint, payload, stopping);
                if (!await WasAcceptedAsync(response, id))
                    break;
                store.MarkSent(id);
                Sent?.Invoke();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or
                                        UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        finally { Volatile.Write(ref sending, 0); }
    }

    private async Task<bool> WasAcceptedAsync(HttpResponseMessage response, Guid id)
    {
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
        {
            if (response.Headers.Location is not { IsAbsoluteUri: true } location ||
                !IsGoogleHttps(location, "script.googleusercontent.com"))
                return false;
            // Google Content Service serves the acknowledgement from a one-time URL.
            using var acknowledgement = await http.GetAsync(location, stopping);
            return await ReadAcknowledgementAsync(acknowledgement, id);
        }
        return await ReadAcknowledgementAsync(response, id);
    }

    private async Task<bool> ReadAcknowledgementAsync(HttpResponseMessage response, Guid id)
    {
        if (!response.IsSuccessStatusCode)
            return false;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stopping));
        return document.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True &&
            document.RootElement.TryGetProperty("id", out var record) && record.TryGetGuid(out Guid received) && received == id;
    }

    internal static bool IsAppsScriptEndpoint(Uri endpoint)
    {
        if (!endpoint.IsAbsoluteUri || !IsGoogleHttps(endpoint, "script.google.com") || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return false;
        string[] parts = endpoint.AbsolutePath.Split('/');
        return parts is ["", "macros", "s", { Length: > 0 } id, "exec"] &&
            id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    private static bool IsGoogleHttps(Uri uri, string host) => uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host == host;
}
