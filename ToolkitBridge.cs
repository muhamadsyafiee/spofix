using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;

namespace WritingToolkit;

internal sealed record BridgeMessage(string Command, string? Text = null);

internal static class ToolkitBridge
{
    private const int MaxMessageSize = 128 * 1024;
    internal static readonly string Name = $"WritingToolkit-{WindowsIdentity.GetCurrent().User?.Value}";

    public static async Task ListenAsync(Func<BridgeMessage, Task> handle, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                BridgeMessage? message = await ReadAsync<BridgeMessage>(pipe, timeout.Token).ConfigureAwait(false);
                if (message is { Command: "exit" or "settings" or "panel" or "updates" } ||
                    message is { Command: "browser", Text.Length: <= WindowsIntegration.TextLimit })
                    _ = handle(message);
            }
            catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException) { }
        }
    }

    public static async Task<bool> TrySendAsync(BridgeMessage message, int timeoutMs)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", Name, PipeDirection.Out,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var timeout = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            await WriteAsync(client, message, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    public static async Task<int> HandleBrowserAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var message = await ReadAsync<BridgeMessage>(Console.OpenStandardInput(), timeout.Token);
            if (message is not { Command: "browser", Text.Length: <= WindowsIntegration.TextLimit })
            {
                await WriteAsync(Console.OpenStandardOutput(), new { ok = false, error = "Open Spofix with up to 16,000 characters." }, timeout.Token);
                return 1;
            }
            bool opened = await TrySendAsync(message, 250);
            if (!opened)
            {
                using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--background") { UseShellExecute = false });
                opened = await TrySendAsync(message, 3500);
            }
            await WriteAsync(Console.OpenStandardOutput(), new { ok = opened, error = opened ? null : "Open Spofix and retry." }, timeout.Token);
            return opened ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException)
        {
            return 1;
        }
    }

    private static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken cancellation)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
        int size = BitConverter.ToInt32(header);
        if (size is < 1 or > MaxMessageSize)
            return default;
        byte[] json = new byte[size];
        await stream.ReadExactlyAsync(json, cancellation).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellation)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        await stream.WriteAsync(BitConverter.GetBytes(json.Length), cancellation).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }
}
