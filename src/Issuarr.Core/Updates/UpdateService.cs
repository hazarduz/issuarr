using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Issuarr.Core.Configuration;
using Issuarr.Core.Providers;
using Microsoft.Extensions.Logging;

namespace Issuarr.Core.Updates;

public record ReleaseChange(string Version, string Tag, string Name, string Notes, string? PublishedAt, string Url);

public record UpdateCheckResult(string Current, ReleaseChange? Latest, List<ReleaseChange> Changes, string Mode);

public record LastUpdateResult(bool? Ok, string Message, string? Target, string? Version, string? StartedAt, string? FinishedAt, List<string>? Steps);

public record UpdateStatusResult(
    string Mode,
    string Version,
    bool Running,
    LastUpdateResult? Last,
    string Repo,
    bool AutoCheck,
    bool AutoInstall,
    bool HasToken);

public record ApplyUpdateResult(string Message);

public interface IUpdateService
{
    string CurrentVersion { get; }
    string Mode { get; }
    Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default);
    Task<UpdateStatusResult> GetStatusAsync(CancellationToken ct = default);
    Task<ApplyUpdateResult> ApplyUpdateAsync(string targetVersion, CancellationToken ct = default);
    Task<string> RunScheduledCheckAsync(CancellationToken ct = default);
}

public sealed partial class UpdateService(
    IConfigService config,
    IDockerSocketClient docker,
    IHttpClientFactory httpFactory,
    IClock clock,
    ILogger<UpdateService> log,
    string? currentVersionOverride = null) : IUpdateService
{
    public const string HelperLabel = "issuarr.update-helper";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public string CurrentVersion { get; } = currentVersionOverride ?? ResolveAssemblyVersion();

    public string Mode => docker.IsAvailable() ? "docker" : "manual";

    public static (int Major, int Minor, int Patch)? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var match = SemverPattern().Match(raw);
        if (!match.Success)
        {
            return null;
        }

        return (
            int.Parse(match.Groups[1].Value),
            int.Parse(match.Groups[2].Value),
            match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0);
    }

    public static int CompareVersion((int Major, int Minor, int Patch) a, (int Major, int Minor, int Patch) b)
    {
        if (a.Major != b.Major) return a.Major.CompareTo(b.Major);
        if (a.Minor != b.Minor) return a.Minor.CompareTo(b.Minor);
        return a.Patch.CompareTo(b.Patch);
    }

    private static string FormatVersion((int Major, int Minor, int Patch) v) => $"{v.Major}.{v.Minor}.{v.Patch}";

    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var repo = string.IsNullOrWhiteSpace(config.UpdateRepo) ? "hazarduz/issuarr" : config.UpdateRepo.Trim();
        if (!RepoPattern().IsMatch(repo))
        {
            throw new ArgumentException("Release repository must be in owner/name format (e.g. hazarduz/issuarr).");
        }

        var token = config.UpdateGithubToken;
        var client = httpFactory.CreateClient(Http.Client);
        var releases = new List<((int Major, int Minor, int Patch) Ver, ReleaseChange Change)>();

        for (var page = 1; page <= 5; page++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases?per_page=100&page={page}");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            if (!string.IsNullOrWhiteSpace(token))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
            }

            using var res = await client.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException($"Release repo \"{repo}\" not found. If it's private, add a GitHub token below.");
            }

            if ((res.StatusCode == HttpStatusCode.Forbidden || res.StatusCode == HttpStatusCode.TooManyRequests)
                && res.Headers.TryGetValues("X-RateLimit-Remaining", out var rem)
                && rem.FirstOrDefault() == "0")
            {
                var when = "within the hour";
                if (res.Headers.TryGetValues("X-RateLimit-Reset", out var resetVals)
                    && long.TryParse(resetVals.FirstOrDefault(), out var unix))
                {
                    var resetTime = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
                    when = $"after {resetTime:HH:mm}";
                }

                throw new InvalidOperationException($"GitHub's limit on update checks from your network was reached. Try again {when}, or add a GitHub token below.");
            }

            if (!res.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"GitHub returned HTTP {(int)res.StatusCode}.");
            }

            var text = await res.Content.ReadAsStringAsync(ct);
            var arr = JsonNode.Parse(text)?.AsArray();
            if (arr == null)
            {
                break;
            }

            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                if (obj["draft"]?.GetValue<bool>() == true || obj["prerelease"]?.GetValue<bool>() == true) continue;

                var tag = obj["tag_name"]?.GetValue<string>() ?? "";
                var parsed = ParseVersion(tag);
                if (parsed == null) continue;

                var name = obj["name"]?.GetValue<string>();
                releases.Add((parsed.Value, new ReleaseChange(
                    Version: FormatVersion(parsed.Value),
                    Tag: tag,
                    Name: string.IsNullOrWhiteSpace(name) ? tag : name,
                    Notes: (obj["body"]?.GetValue<string>() ?? "").Trim(),
                    PublishedAt: obj["published_at"]?.GetValue<string>(),
                    Url: obj["html_url"]?.GetValue<string>() ?? $"https://github.com/{repo}/releases/tag/{tag}")));
            }

            if (arr.Count < 100)
            {
                break;
            }
        }

        var current = ParseVersion(CurrentVersion) ?? (0, 0, 0);
        releases.Sort((a, b) => CompareVersion(b.Ver, a.Ver));
        var newer = releases.Where(r => CompareVersion(r.Ver, current) > 0).Select(r => r.Change).ToList();
        return new UpdateCheckResult(FormatVersion(current), newer.FirstOrDefault(), newer, Mode);
    }

    public async Task<bool> CollectUpdateHelpersAsync(CancellationToken ct = default)
    {
        if (Mode != "docker")
        {
            return false;
        }

        var running = false;
        var filter = Uri.EscapeDataString(JsonSerializer.Serialize(new { label = new[] { HelperLabel } }));
        JsonArray? list;
        try
        {
            list = (await docker.SendJsonAsync(HttpMethod.Get, $"/containers/json?all=true&filters={filter}", ct: ct))?.AsArray();
        }
        catch
        {
            return false;
        }

        if (list == null)
        {
            return false;
        }

        var nowUnix = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero).ToUnixTimeSeconds();
        foreach (var node in list)
        {
            if (node is not JsonObject c) continue;
            var id = c["Id"]?.GetValue<string>();
            if (string.IsNullOrEmpty(id)) continue;

            var state = c["State"]?.GetValue<string>() ?? "";
            var created = c["Created"]?.GetValue<long>() ?? 0;
            var justCreated = state == "created" && nowUnix - created < 60;
            if (state == "running" || justCreated)
            {
                running = true;
                continue;
            }

            string logsText = "";
            try
            {
                var raw = await docker.SendBytesAsync(HttpMethod.Get, $"/containers/{Uri.EscapeDataString(id)}/logs?stdout=true&stderr=true&tail=200", ct: ct);
                logsText = DockerSocketClient.DemuxLogs(raw);
            }
            catch
            {
                // Keep empty logs.
            }

            var lines = logsText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var resultLine = lines.Reverse().FirstOrDefault(l => l.StartsWith("RESULT ", StringComparison.Ordinal));
            var steps = lines.Where(l => l.StartsWith("[update] ", StringComparison.Ordinal)).Select(l => l[9..]).ToList();

            bool ok = false;
            string message = "The update helper stopped without saying why.";
            if (resultLine != null)
            {
                try
                {
                    var parsed = JsonNode.Parse(resultLine[7..]);
                    ok = parsed?["ok"]?.GetValue<bool>() ?? false;
                    message = parsed?["message"]?.GetValue<string>() ?? message;
                }
                catch (JsonException)
                {
                    // Keep default failure message.
                }
            }

            var existing = GetLastUpdateResult();
            SaveLastUpdateResult(new LastUpdateResult(
                Ok: ok,
                Message: message,
                Target: existing?.Target,
                Version: CurrentVersion,
                StartedAt: existing?.StartedAt,
                FinishedAt: clock.UtcNow.ToString("O"),
                Steps: steps));

            try
            {
                await docker.SendJsonAsync(HttpMethod.Delete, $"/containers/{Uri.EscapeDataString(id)}?force=true", ct: ct);
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        return running;
    }

    public async Task<UpdateStatusResult> GetStatusAsync(CancellationToken ct = default)
    {
        var running = await CollectUpdateHelpersAsync(ct);
        return new UpdateStatusResult(
            Mode: Mode,
            Version: CurrentVersion,
            Running: running,
            Last: GetLastUpdateResult(),
            Repo: config.UpdateRepo,
            AutoCheck: config.AutoCheckUpdates,
            AutoInstall: config.AutoInstallUpdates,
            HasToken: config.UpdateGithubToken.Length > 0);
    }

    public async Task<ApplyUpdateResult> ApplyUpdateAsync(string targetVersion, CancellationToken ct = default)
    {
        if (Mode != "docker")
        {
            throw new InvalidOperationException("One-click updates need the Docker socket mounted — see the README, or update by running `docker compose pull && docker compose up -d`.");
        }

        if (await CollectUpdateHelpersAsync(ct))
        {
            throw new InvalidOperationException("An update is already in progress.");
        }

        var self = await FindOwnContainerAsync(ct);
        var selfId = self["Id"]?.GetValue<string>() ?? throw new InvalidOperationException("Could not determine Issuarr's container ID.");
        var selfImageId = self["Image"]?.GetValue<string>() ?? "";
        var selfImageName = self["Config"]?["Image"]?.GetValue<string>() ?? "ghcr.io/hazarduz/issuarr:latest";

        var socketOnHost = docker.SocketPath;
        if (self["Mounts"] is JsonArray mounts)
        {
            foreach (var m in mounts)
            {
                if (m?["Destination"]?.GetValue<string>() == docker.SocketPath && m["Source"]?.GetValue<string>() is { Length: > 0 } src)
                {
                    socketOnHost = src;
                    break;
                }
            }
        }

        var env = new List<string>
        {
            $"TARGET_CONTAINER={selfId}",
            $"DOCKER_SOCKET={docker.SocketPath}",
        };
        foreach (var k in new[] { "REGISTRY_USERNAME", "REGISTRY_TOKEN" })
        {
            if (Environment.GetEnvironmentVariable(k) is { Length: > 0 } val)
            {
                env.Add($"{k}={val}");
            }
        }

        object BuildHelperBody(string image) => new
        {
            Image = image,
            Entrypoint = new[] { "dotnet", "Issuarr.dll" },
            Cmd = new[] { "--self-update" },
            Env = env,
            Labels = new Dictionary<string, string> { [HelperLabel] = "true" },
            Healthcheck = new { Test = new[] { "NONE" } },
            HostConfig = new
            {
                Binds = new[] { $"{socketOnHost}:{docker.SocketPath}" },
                NetworkMode = "none",
                RestartPolicy = new { Name = "no" },
            },
        };

        var helperName = $"issuarr-update-{new DateTimeOffset(clock.UtcNow, TimeSpan.Zero).ToUnixTimeMilliseconds()}";
        JsonNode? helper;
        try
        {
            helper = await docker.SendJsonAsync(HttpMethod.Post, $"/containers/create?name={Uri.EscapeDataString(helperName)}", BuildHelperBody(selfImageId), ct: ct);
        }
        catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            helper = await docker.SendJsonAsync(HttpMethod.Post, $"/containers/create?name={Uri.EscapeDataString(helperName)}", BuildHelperBody(selfImageName), ct: ct);
        }

        var helperId = helper?["Id"]?.GetValue<string>() ?? throw new InvalidOperationException("Docker did not return a helper container ID.");

        SaveLastUpdateResult(new LastUpdateResult(
            Ok: null,
            Message: "Updating…",
            Target: targetVersion,
            Version: CurrentVersion,
            StartedAt: clock.UtcNow.ToString("O"),
            FinishedAt: null,
            Steps: null));

        log.LogInformation("Starting OTA update helper {Helper} to update Issuarr to v{Version}", helperName, targetVersion);
        await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(helperId)}/start", ct: ct);
        return new ApplyUpdateResult($"Downloading v{targetVersion}. Issuarr will restart in a moment.");
    }

    public async Task<string> RunScheduledCheckAsync(CancellationToken ct = default)
    {
        var check = await CheckForUpdateAsync(ct);
        if (check.Latest == null)
        {
            return $"Up to date (v{check.Current})";
        }

        log.LogInformation("Issuarr v{Latest} is available (currently running v{Current})", check.Latest.Version, check.Current);

        if (config.AutoInstallUpdates && Mode == "docker")
        {
            var applied = await ApplyUpdateAsync(check.Latest.Version, ct);
            return applied.Message;
        }

        return $"Update available: v{check.Latest.Version}";
    }

    private async Task<JsonObject> FindOwnContainerAsync(CancellationToken ct)
    {
        var candidates = new[]
        {
            Environment.MachineName,
            Environment.GetEnvironmentVariable("ISSUARR_CONTAINER"),
            "issuarr",
        }.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();

        foreach (var candidate in candidates)
        {
            try
            {
                if (await docker.SendJsonAsync(HttpMethod.Get, $"/containers/{Uri.EscapeDataString(candidate!)}/json", ct: ct) is JsonObject obj)
                {
                    return obj;
                }
            }
            catch
            {
                // Try next candidate name/ID.
            }
        }

        throw new InvalidOperationException("Issuarr couldn't find its own container in Docker. If you gave it a custom hostname, set ISSUARR_CONTAINER to the container's name.");
    }

    private LastUpdateResult? GetLastUpdateResult()
    {
        var raw = config.LastUpdateResult;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<LastUpdateResult>(raw, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveLastUpdateResult(LastUpdateResult result)
    {
        config.SaveMany(new Dictionary<string, string>
        {
            ["lastUpdateResult"] = JsonSerializer.Serialize(result, JsonOpts),
        });
    }

    private static string ResolveAssemblyVersion()
    {
        var entry = Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;
        return entry.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
    }

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex SemverPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")]
    private static partial Regex RepoPattern();
}
