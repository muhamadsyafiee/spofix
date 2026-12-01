using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WritingToolkit;

internal sealed record ChatGptModel(string Id, string DisplayName);
internal sealed record ChatGptAccountState(string Message, bool CanUsePlan, bool CanSignOut);
internal sealed class ChatGptReconnectRequiredException() :
    InvalidOperationException("ChatGPT sign-in expired. Connect again in Settings.") { }

internal static class ChatGptConnection
{
    private const string Issuer = "https://auth.openai.com";
    private const string Resource = "https://api.openai.com/v1";
    private const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";
    private const string PlanScope = "chatgpt.tokens.use.direct";
    private const string TokenFile = "chatgpt-session";
    private const string HostFile = "chatgpt-host";
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(25)
    };
    private static readonly SemaphoreSlim SessionLock = new(1);

    private sealed record Session(string ClientId, string Subject, string Email, string IdToken, string AccessToken,
        string RefreshToken, string Scopes, DateTimeOffset ExpiresAt);

    internal static ChatGptAccountState ReadAccountState()
    {
        Session? session = Load();
        if (session is null || session.AccessToken.Length == 0)
            return new("ChatGPT is disconnected.", false, false);
        if (!IsAuthorized(session))
            return new("Signed in. Allow ChatGPT plan access to use this provider.", false, true);
        if (session.RefreshToken.Length == 0 && session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1))
            return new("ChatGPT sign-in expired. Connect again.", false, true);
        return new(session.Email.Length == 0 ? "ChatGPT connected." : $"Connected as {session.Email}.", true, true);
    }

    internal static async Task ConnectAsync(CancellationToken cancellation)
    {
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        time.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken token = time.Token;
        await SessionLock.WaitAsync(token);
        try
        {
            Session? previous = Load();
            string host = SettingsStore.ReadProtected(HostFile);
            if (host.Length == 0)
            {
                host = $"urn:uuid:{Guid.NewGuid()}";
                SettingsStore.WriteProtected(HostFile, host);
            }
            string state = RandomValue(), nonce = RandomValue(), verifier = RandomValue();
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(4);
            string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/auth/callback";
            var query = new Dictionary<string, string>
            {
                ["client_id"] = previous?.ClientId ?? "dynamic_agent_client", ["ext_agent_host_id"] = host,
                ["response_type"] = "code", ["redirect_uri"] = redirect, ["resource"] = Resource,
                ["scope"] = $"openid profile email offline_access resource.invoke {PlanScope}", ["state"] = state,
                ["nonce"] = nonce, ["code_challenge_method"] = "S256",
                ["code_challenge"] = ToBase64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            };
            if (previous is null)
                query["agent_name_hint"] = "Spofix";
            else if (previous.IdToken.Length > 0)
                query["id_token_hint"] = previous.IdToken;
            string url = Issuer + "/api/accounts/authorize?" + string.Join("&", query.Select(item =>
                Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value)));
            using var browser = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            var reply = await ReadCallbackAsync(listener, redirect, state, token);
            string? client = reply["client_id"] ?? previous?.ClientId;
            string? code = reply["code"];
            if (reply["error"] is not null)
                throw new InvalidOperationException("ChatGPT sign-in was declined or cancelled.");
            if (string.IsNullOrEmpty(client) || client == "dynamic_agent_client" || string.IsNullOrEmpty(code) ||
                (previous is not null && client != previous.ClientId))
                throw new InvalidOperationException("ChatGPT returned an invalid registration. Try again.");

            using var grant = await ExchangeAsync(new()
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["resource"] = Resource,
                ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = redirect
            }, token);
            string idToken = Required(grant.RootElement, "id_token");
            var identity = await VerifyIdentityAsync(idToken, client, nonce, token);
            if (previous is not null && previous.Subject != identity.Subject)
                throw new InvalidOperationException("ChatGPT returned a different account. The existing account was kept.");
            Save(ReadGrant(grant.RootElement, new(client, identity.Subject, identity.Email, idToken, "", "", "", default)));
        }
        finally { SessionLock.Release(); }
    }

    internal static async Task<bool> SignOutAsync(CancellationToken cancellation)
    {
        await SessionLock.WaitAsync(cancellation);
        try
        {
            Session? session = Load();
            if (session is null)
                return true;
            bool revoked = session.RefreshToken.Length == 0;
            try
            {
                if (!revoked)
                {
                    using var discovery = await Http.GetAsync(Issuer + "/.well-known/openid-configuration", cancellation);
                    discovery.EnsureSuccessStatusCode();
                    using var metadata = JsonDocument.Parse(await discovery.Content.ReadAsStreamAsync(cancellation));
                    string endpoint = Required(metadata.RootElement, "revocation_endpoint");
                    if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != Issuer)
                        throw new InvalidOperationException("Invalid ChatGPT revocation endpoint.");

                    for (int attempt = 0; attempt < 2 && !revoked; attempt++)
                    {
                        using var request = new FormUrlEncodedContent(new Dictionary<string, string>
                        {
                            ["token"] = session.RefreshToken, ["token_type_hint"] = "refresh_token", ["client_id"] = session.ClientId
                        });
                        try
                        {
                            using var response = await Http.PostAsync(uri, request, cancellation);
                            revoked = response.IsSuccessStatusCode;
                            if ((int)response.StatusCode < 500)
                                break;
                        }
                        catch (HttpRequestException) when (attempt == 0) { }
                        if (attempt == 0)
                            await Task.Delay(450, cancellation);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { }
            finally
            {
                Save(session with { AccessToken = "", RefreshToken = "", IdToken = "", Scopes = "", ExpiresAt = default });
            }
            return revoked;
        }
        finally { SessionLock.Release(); }
    }

    internal static async Task<ChatGptModel[]> GetModelsAsync(CancellationToken cancellation)
    {
        string access = await AccessTokenAsync(cancellation);
        try
        {
            return await FetchModelsAsync(access, cancellation);
        }
        catch (ChatGptReconnectRequiredException)
        {
            access = await AccessTokenAsync(cancellation, access);
            return await FetchModelsAsync(access, cancellation);
        }
    }

    private static async Task<ChatGptModel[]> FetchModelsAsync(string access, CancellationToken cancellation)
    {
        using var request = Authorized(HttpMethod.Get, "/models", access);
        using var response = await Http.SendAsync(request, cancellation);
        CheckStatus(response);
        using var catalog = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellation));
        ChatGptModel[] models = catalog.RootElement.GetProperty("models").EnumerateArray()
            .Where(model => Optional(model, "visibility") == "list")
            .Select(model =>
            {
                string id = Required(model, "slug");
                return new ChatGptModel(id, Optional(model, "display_name") ?? id);
            }).ToArray();
        return models.Length == 0 ? throw new InvalidOperationException("No models are available for this ChatGPT plan.") : models;
    }

    internal static async Task<string> RewriteAsync(string model, string instruction, string source, CancellationToken cancellation)
    {
        if (model.Length == 0)
            model = (await GetModelsAsync(cancellation))[0].Id;
        string access = await AccessTokenAsync(cancellation);
        using var request = Authorized(HttpMethod.Post, "/responses", access);
        request.Content = JsonContent.Create(new
        {
            model, stream = true, store = false,
            input = new[] { new { role = "developer", content = instruction }, new { role = "user", content = source } }
        });
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        CheckStatus(response);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync(cancellation), Encoding.UTF8);
        var text = new StringBuilder();
        while (await stream.ReadLineAsync(cancellation) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                continue;
            string data = line[5..].TrimStart();
            if (data.Length == 0 || data == "[DONE]")
                continue;
            using var item = JsonDocument.Parse(data);
            switch (Optional(item.RootElement, "type"))
            {
                case "response.output_text.delta": text.Append(Required(item.RootElement, "delta")); break;
                case "response.completed": return text.ToString();
                case "response.incomplete":
                case "response.failed":
                case "error":
                    throw new InvalidOperationException("ChatGPT did not complete the request. Check plan limits or try another model.");
            }
        }
        throw new InvalidOperationException("The ChatGPT response ended early. Try again.");
    }

    private static async Task<string> AccessTokenAsync(CancellationToken cancellation, string? rejectedAccess = null)
    {
        await SessionLock.WaitAsync(cancellation);
        try
        {
            Session? session = Load();
            if (session is null || !IsAuthorized(session))
                throw new InvalidOperationException("Connect an eligible ChatGPT plan in Settings.");
            if (session.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(1) || session.AccessToken == rejectedAccess)
            {
                if (session.RefreshToken.Length == 0)
                    throw new ChatGptReconnectRequiredException();
                using var grant = await ExchangeAsync(new()
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = session.ClientId,
                    ["refresh_token"] = session.RefreshToken, ["resource"] = Resource
                }, cancellation);
                session = ReadGrant(grant.RootElement, session);
                Save(session);
                if (!IsAuthorized(session))
                    throw new InvalidOperationException("ChatGPT plan access changed. Connect again in Settings.");
            }
            return session.AccessToken;
        }
        finally { SessionLock.Release(); }
    }

    private static async Task<System.Collections.Specialized.NameValueCollection> ReadCallbackAsync(
        TcpListener listener, string redirect, string state, CancellationToken cancellation)
    {
        Uri expected = new(redirect);
        while (true)
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(cancellation);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            using var stream = client.GetStream();
            try
            {
                byte[] header = new byte[16 * 1024];
                int used = 0;
                string request = "";
                while (used < header.Length)
                {
                    int count = await stream.ReadAsync(header.AsMemory(used), deadline.Token);
                    if (count == 0)
                        break;
                    used += count;
                    request = Encoding.ASCII.GetString(header, 0, used);
                    if (request.Contains("\r\n\r\n", StringComparison.Ordinal))
                        break;
                }
                string[] parts = request.Split("\r\n", 2)[0].Split(' ');
                var query = new System.Collections.Specialized.NameValueCollection();
                if (parts is ["GET", var path, _] && path.StartsWith("/auth/callback?", StringComparison.Ordinal) &&
                    Uri.TryCreate(expected.GetLeftPart(UriPartial.Authority) + path, UriKind.Absolute, out var callback))
                {
                    foreach (string pair in callback.Query.TrimStart('?').Split('&'))
                    {
                        string[] entry = pair.Split('=', 2);
                        if (entry.Length == 2)
                            query.Add(WebUtility.UrlDecode(entry[0]), WebUtility.UrlDecode(entry[1]));
                    }
                }
                bool verified = FixedEquals(query["state"], state);
                string message = verified
                    ? "You can close this tab and return to Spofix."
                    : "This callback does not match an active sign-in.";
                string status = verified ? "200 OK" : "400 Bad Request";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {message.Length}\r\n\r\n{message}"), deadline.Token);
                if (verified)
                    return query;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    private static async Task<(string Subject, string Email)> VerifyIdentityAsync(
        string raw, string client, string nonce, CancellationToken cancellation)
    {
        string[] token = raw.Split('.');
        if (token.Length != 3)
            throw InvalidIdentity();
        using var header = JsonDocument.Parse(FromBase64Url(token[0]));
        string kid = Required(header.RootElement, "kid");
        if (Optional(header.RootElement, "alg") != "RS256")
            throw InvalidIdentity();
        using var response = await Http.GetAsync(Issuer + "/.well-known/jwks.json", cancellation);
        response.EnsureSuccessStatusCode();
        using var jwks = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellation));
        var keys = jwks.RootElement.GetProperty("keys").EnumerateArray()
            .Where(key => Optional(key, "kid") == kid && Optional(key, "kty") == "RSA" &&
                          Optional(key, "alg") is (null or "RS256") && Optional(key, "use") is (null or "sig")).ToArray();
        if (keys.Length != 1)
            throw InvalidIdentity();
        using var rsa = RSA.Create(new RSAParameters
        {
            Modulus = FromBase64Url(Required(keys[0], "n")), Exponent = FromBase64Url(Required(keys[0], "e"))
        });
        if (rsa.KeySize < 2048 || !rsa.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"),
                FromBase64Url(token[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw InvalidIdentity();
        using var payload = JsonDocument.Parse(FromBase64Url(token[1]));
        var claims = payload.RootElement;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var audiences = claims.GetProperty("aud");
        bool audienceMatches = audiences.ValueKind == JsonValueKind.Array
            ? audiences.EnumerateArray().Any(value => value.GetString() == client) &&
              (audiences.GetArrayLength() == 1 || Optional(claims, "azp") == client)
            : audiences.GetString() == client;
        if (Required(claims, "iss") != Issuer || !audienceMatches || !FixedEquals(Optional(claims, "nonce"), nonce) ||
            claims.GetProperty("exp").GetInt64() <= now - 5 || claims.GetProperty("iat").GetInt64() > now + 5 ||
            claims.TryGetProperty("nbf", out var nbf) && nbf.GetInt64() > now + 5)
            throw InvalidIdentity();
        return (Required(claims, "sub"), Optional(claims, "email") ?? "");
    }

    private static async Task<JsonDocument> ExchangeAsync(Dictionary<string, string> request, CancellationToken cancellation)
    {
        using var form = new FormUrlEncodedContent(request);
        using var response = await Http.PostAsync(TokenEndpoint, form, cancellation);
        if (request["grant_type"] == "refresh_token" &&
            response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ChatGptReconnectRequiredException();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("ChatGPT could not authorize this session. Connect again in Settings.");
        return JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellation));
    }

    private static Session ReadGrant(JsonElement root, Session previous)
    {
        if (root.GetProperty("expires_in").GetInt32() is not (> 0 and var duration))
            throw InvalidIdentity();
        return previous with
        {
            AccessToken = Required(root, "access_token"), RefreshToken = Optional(root, "refresh_token") ?? previous.RefreshToken,
            Scopes = Optional(root, "scope") ?? previous.Scopes,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(duration)
        };
    }

    private static Session? Load()
    {
        string document = SettingsStore.ReadProtected(TokenFile);
        return document.Length == 0 ? null : JsonSerializer.Deserialize<Session>(document);
    }

    private static void Save(Session session) => SettingsStore.WriteProtected(TokenFile, JsonSerializer.Serialize(session));
    private static bool IsAuthorized(Session session) =>
        session.AccessToken.Length > 0 && session.Scopes.Split(' ').Contains(PlanScope, StringComparer.Ordinal);
    private static string RandomValue() => ToBase64Url(RandomNumberGenerator.GetBytes(32));
    private static string ToBase64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromBase64Url(string value) =>
        Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '='));
    private static bool FixedEquals(string? incoming, string expected) => incoming is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(incoming), Encoding.UTF8.GetBytes(expected));
    private static string? Optional(JsonElement data, string name) => data.TryGetProperty(name, out var property) ? property.GetString() : null;
    private static string Required(JsonElement data, string name) =>
        Optional(data, name) is { Length: > 0 } value ? value : throw InvalidIdentity();
    private static InvalidOperationException InvalidIdentity() => new("The ChatGPT sign-in response could not be verified.");
    private static HttpRequestMessage Authorized(HttpMethod method, string endpoint, string access)
    {
        var request = new HttpRequestMessage(method, Resource + endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return request;
    }

    private static void CheckStatus(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ChatGptReconnectRequiredException();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"ChatGPT returned HTTP {(int)response.StatusCode}. Check plan access and sign-in.");
    }
}
