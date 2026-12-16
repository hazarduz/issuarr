using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Issuarr.Core.Updates;

public sealed class DockerApiException(string message, HttpStatusCode? statusCode = null, Exception? inner = null)
    : Exception(message, inner)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public interface IDockerSocketClient
{
    string SocketPath { get; }
    bool IsAvailable();
    Task<JsonNode?> SendJsonAsync(HttpMethod method, string path, object? body = null, Dictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken ct = default);
    Task<byte[]> SendBytesAsync(HttpMethod method, string path, object? body = null, Dictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken ct = default);
}

/// <summary>
/// Minimal Docker Engine HTTP API client over a Unix domain socket (/var/run/docker.sock).
/// Used by the main app only to inspect its own container, spawn the detached --self-update
/// helper container, and collect that helper's logs after restart.
/// </summary>
public sealed class DockerSocketClient : IDockerSocketClient
{
    private readonly string _socketPath;

    public DockerSocketClient(string? socketPath = null)
    {
        _socketPath = string.IsNullOrWhiteSpace(socketPath)
            ? (Environment.GetEnvironmentVariable("DOCKER_SOCKET") is { Length: > 0 } env ? env : "/var/run/docker.sock")
            : socketPath;
    }

    public string SocketPath => _socketPath;

    public bool IsAvailable()
    {
        if (OperatingSystem.IsWindows())
        {
            return false;
        }

        return Path.Exists(_socketPath);
    }

    public async Task<JsonNode?> SendJsonAsync(
        HttpMethod method,
        string path,
        object? body = null,
        Dictionary<string, string>? headers = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var bytes = await SendBytesAsync(method, path, body, headers, timeout, ct);
        if (bytes.Length == 0)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(bytes);
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return JsonValue.Create(text);
        }
    }

    public async Task<byte[]> SendBytesAsync(
        HttpMethod method,
        string path,
        object? body = null,
        Dictionary<string, string>? headers = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };

        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost"),
            Timeout = timeout ?? TimeSpan.FromSeconds(60),
        };

        using var request = new HttpRequestMessage(method, path);
        if (body != null)
        {
            var json = body is string s ? s : JsonSerializer.Serialize(body);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        if (headers != null)
        {
            foreach (var (k, v) in headers)
            {
                request.Headers.TryAddWithoutValidation(k, v);
            }
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        }
        catch (HttpRequestException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.AccessDenied })
        {
            throw new DockerApiException($"Issuarr isn't allowed to use {_socketPath}. Check the socket mount and permissions.", inner: e);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new DockerApiException("Docker took too long to answer.", inner: e);
        }

        using (response)
        {
            var data = await response.Content.ReadAsByteArrayAsync(ct);
            if ((int)response.StatusCode >= 400)
            {
                var text = Encoding.UTF8.GetString(data).Trim();
                var msg = text;
                try
                {
                    if (JsonNode.Parse(text)?["message"]?.GetValue<string>() is { Length: > 0 } m)
                    {
                        msg = m;
                    }
                }
                catch (JsonException)
                {
                    // Not JSON; keep raw response text.
                }

                var cleanPath = path.Split('?')[0];
                throw new DockerApiException($"Docker: {msg} ({method} {cleanPath} -> {(int)response.StatusCode})", response.StatusCode);
            }

            return data;
        }
    }

    /// <summary>Decodes a non-TTY Docker container log stream (8-byte frame headers) into plain UTF-8 text.</summary>
    public static string DemuxLogs(byte[] raw)
    {
        if (raw.Length == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        var i = 0;
        while (i + 8 <= raw.Length && (raw[i] == 1 || raw[i] == 2) && raw[i + 1] == 0 && raw[i + 2] == 0 && raw[i + 3] == 0)
        {
            var len = (raw[i + 4] << 24) | (raw[i + 5] << 16) | (raw[i + 6] << 8) | raw[i + 7];
            if (len < 0 || i + 8 + len > raw.Length)
            {
                break;
            }

            sb.Append(Encoding.UTF8.GetString(raw, i + 8, len));
            i += 8 + len;
        }

        return i == 0 ? Encoding.UTF8.GetString(raw) : sb.ToString();
    }
}
