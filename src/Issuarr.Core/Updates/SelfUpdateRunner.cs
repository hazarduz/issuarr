using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Issuarr.Core.Updates;

/// <summary>
/// One-shot self-update runner executed inside a temporary helper container
/// (`dotnet Issuarr.dll --self-update`). Because a running container cannot safely
/// stop and replace itself, this detached helper pulls the newest image, recreates
/// the real Issuarr container preserving all user settings/volumes/networks, waits
/// for startup/health, and automatically rolls back if the new container fails.
/// </summary>
public static class SelfUpdateRunner
{
    public static async Task<int> RunAsync(CancellationToken ct = default)
    {
        var target = Environment.GetEnvironmentVariable("TARGET_CONTAINER");
        var socketPath = Environment.GetEnvironmentVariable("DOCKER_SOCKET");
        var registryUser = Environment.GetEnvironmentVariable("REGISTRY_USERNAME");
        var registryToken = Environment.GetEnvironmentVariable("REGISTRY_TOKEN");

        void EmitResult(bool ok, string message)
        {
            var payload = JsonSerializer.Serialize(new { ok, message, at = DateTime.UtcNow.ToString("O") });
            Console.WriteLine($"RESULT {payload}");
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            EmitResult(false, "No container to update was given.");
            return 1;
        }

        var docker = new DockerSocketClient(socketPath);
        try
        {
            var (_, message) = await RecreateAsync(
                docker,
                target,
                msg => Console.WriteLine($"[update] {msg}"),
                registryUser,
                registryToken,
                ct);
            EmitResult(true, message);
            return 0;
        }
        catch (Exception ex)
        {
            EmitResult(false, ex.Message);
            return 1;
        }
    }

    public static (string Repo, string Tag) SplitImageRef(string imageRef)
    {
        var noDigest = imageRef.Split('@')[0];
        var lastSlash = noDigest.LastIndexOf('/');
        var colon = noDigest.LastIndexOf(':');
        return colon > lastSlash
            ? (noDigest[..colon], noDigest[(colon + 1)..])
            : (noDigest, "latest");
    }

    /// <summary>
    /// Extracts the container config fields that were set by the user/compose (rather than
    /// inherited from the old image) so the new image's defaults take effect cleanly.
    /// </summary>
    public static JsonObject ExtractUserConfig(JsonObject containerConfig, JsonObject? oldImageConfig)
    {
        var cfg = (JsonObject)containerConfig.DeepClone();
        cfg.Remove("Hostname"); // let the new container get its own ID as hostname

        if (oldImageConfig == null)
        {
            return cfg;
        }

        string[] inheritedKeys =
        [
            "Cmd", "Entrypoint", "WorkingDir", "User", "Healthcheck",
            "StopSignal", "ExposedPorts", "Volumes", "Shell", "OnBuild",
        ];
        foreach (var k in inheritedKeys)
        {
            if (JsonNode.DeepEquals(cfg[k], oldImageConfig[k]))
            {
                cfg.Remove(k);
            }
        }

        if (cfg["Env"] is JsonArray envArr && oldImageConfig["Env"] is JsonArray imgEnvArr)
        {
            var imgEnv = new HashSet<string>(imgEnvArr.Select(e => e?.GetValue<string>()).OfType<string>(), StringComparer.Ordinal);
            var kept = new JsonArray();
            foreach (var item in envArr)
            {
                var s = item?.GetValue<string>();
                if (s != null && !imgEnv.Contains(s))
                {
                    kept.Add(s);
                }
            }

            cfg["Env"] = kept;
        }

        if (cfg["Labels"] is JsonObject labelsObj && oldImageConfig["Labels"] is JsonObject imgLabelsObj)
        {
            var keptLabels = new JsonObject();
            foreach (var kv in labelsObj)
            {
                if (!JsonNode.DeepEquals(kv.Value, imgLabelsObj[kv.Key]))
                {
                    keptLabels[kv.Key] = kv.Value?.DeepClone();
                }
            }

            cfg["Labels"] = keptLabels;
        }

        return cfg;
    }

    public static async Task<(bool Updated, string Message)> RecreateAsync(
        IDockerSocketClient docker,
        string target,
        Action<string> log,
        string? registryUsername = null,
        string? registryToken = null,
        CancellationToken ct = default)
    {
        var old = (await docker.SendJsonAsync(HttpMethod.Get, $"/containers/{Uri.EscapeDataString(target)}/json", ct: ct))?.AsObject()
                  ?? throw new InvalidOperationException("Docker returned an empty container inspect response.");
        var oldId = old["Id"]?.GetValue<string>() ?? throw new InvalidOperationException("Container ID missing.");
        var oldImageId = old["Image"]?.GetValue<string>() ?? "";
        var oldConfig = old["Config"]?.AsObject() ?? throw new InvalidOperationException("Container Config missing.");
        var imageRef = oldConfig["Image"]?.GetValue<string>() ?? throw new InvalidOperationException("Container image reference missing.");

        log($"Downloading {imageRef}...");
        var newImageId = await PullImageAsync(docker, imageRef, registryUsername, registryToken, ct);
        if (string.Equals(newImageId, oldImageId, StringComparison.Ordinal))
        {
            return (false, "Already running the newest image.");
        }

        var name = (old["Name"]?.GetValue<string>() ?? target).TrimStart('/');
        var backupName = $"{name}-old-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

        var endpoints = new JsonObject();
        if (old["NetworkSettings"]?["Networks"] is JsonObject nets)
        {
            foreach (var (netName, netNode) in nets)
            {
                if (netNode is not JsonObject netCfg)
                {
                    continue;
                }

                endpoints[netName] = new JsonObject
                {
                    ["Aliases"] = netCfg["Aliases"]?.DeepClone(),
                    ["Links"] = netCfg["Links"]?.DeepClone(),
                    ["DriverOpts"] = netCfg["DriverOpts"]?.DeepClone(),
                    ["IPAMConfig"] = netCfg["IPAMConfig"]?.DeepClone(),
                };
            }
        }

        JsonObject? oldImageConfig = null;
        try
        {
            var oldImg = await docker.SendJsonAsync(HttpMethod.Get, $"/images/{Uri.EscapeDataString(oldImageId)}/json", ct: ct);
            oldImageConfig = oldImg?["Config"]?.AsObject();
        }
        catch
        {
            // Old image metadata may no longer exist; fall back to copying container config.
        }

        var createBody = ExtractUserConfig(oldConfig, oldImageConfig);
        createBody["Image"] = imageRef;
        if (old["HostConfig"] is { } hostCfg)
        {
            createBody["HostConfig"] = hostCfg.DeepClone();
        }

        createBody["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = endpoints };

        log($"Stopping {name}...");
        try
        {
            await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(oldId)}/stop?t=20", ct: ct);
        }
        catch
        {
            // Container might already be stopped.
        }

        await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(oldId)}/rename?name={Uri.EscapeDataString(backupName)}", ct: ct);

        string? createdId = null;
        try
        {
            log($"Starting {name} on the new image...");
            var created = await docker.SendJsonAsync(HttpMethod.Post, $"/containers/create?name={Uri.EscapeDataString(name)}", createBody.ToJsonString(), ct: ct);
            createdId = created?["Id"]?.GetValue<string>() ?? throw new InvalidOperationException("Docker did not return a new container ID.");
            await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(createdId)}/start", ct: ct);
            await WaitHealthyAsync(docker, createdId, log, ct);
        }
        catch (Exception err)
        {
            log($"Rolling back: {err.Message}");
            if (!string.IsNullOrEmpty(createdId))
            {
                try { await docker.SendJsonAsync(HttpMethod.Delete, $"/containers/{Uri.EscapeDataString(createdId)}?force=true", ct: ct); } catch { }
            }

            try { await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(oldId)}/rename?name={Uri.EscapeDataString(name)}", ct: ct); } catch { }
            try { await docker.SendJsonAsync(HttpMethod.Post, $"/containers/{Uri.EscapeDataString(oldId)}/start", ct: ct); } catch { }
            throw new InvalidOperationException($"Update failed, so the previous version was restored. {err.Message}", err);
        }

        try { await docker.SendJsonAsync(HttpMethod.Delete, $"/containers/{Uri.EscapeDataString(oldId)}?force=true", ct: ct); } catch { }
        try
        {
            var pruneFilter = Uri.EscapeDataString("{\"dangling\":[\"true\"]}");
            await docker.SendJsonAsync(HttpMethod.Post, $"/images/prune?filters={pruneFilter}", ct: ct);
        }
        catch
        {
            // Best-effort cleanup.
        }

        return (true, "Updated and restarted.");
    }

    private static async Task<string> PullImageAsync(
        IDockerSocketClient docker,
        string imageRef,
        string? username,
        string? password,
        CancellationToken ct)
    {
        var (repo, tag) = SplitImageRef(imageRef);
        Dictionary<string, string>? headers = null;
        if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
        {
            var server = repo.Contains('.') ? repo.Split('/')[0] : "docker.io";
            var authJson = JsonSerializer.Serialize(new { username, password, serveraddress = server });
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(authJson)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            headers = new Dictionary<string, string> { ["X-Registry-Auth"] = encoded };
        }

        var raw = await docker.SendBytesAsync(
            HttpMethod.Post,
            $"/images/create?fromImage={Uri.EscapeDataString(repo)}&tag={Uri.EscapeDataString(tag)}",
            headers: headers,
            timeout: TimeSpan.FromMinutes(15),
            ct: ct);

        var text = Encoding.UTF8.GetString(raw);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (JsonNode.Parse(line)?["error"]?.GetValue<string>() is { Length: > 0 } error)
                {
                    throw new InvalidOperationException($"Couldn't download {imageRef}: {error}");
                }
            }
            catch (JsonException)
            {
                // Ignore non-JSON progress lines.
            }
        }

        var img = await docker.SendJsonAsync(HttpMethod.Get, $"/images/{Uri.EscapeDataString($"{repo}:{tag}")}/json", ct: ct);
        return img?["Id"]?.GetValue<string>() ?? throw new InvalidOperationException($"Pulled {imageRef}, but Docker couldn't inspect it.");
    }

    private static async Task WaitHealthyAsync(IDockerSocketClient docker, string id, Action<string> log, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
        // Brief initial pause so crash-on-boot is detected cleanly.
        await Task.Delay(TimeSpan.FromSeconds(2), ct);

        while (true)
        {
            var c = await docker.SendJsonAsync(HttpMethod.Get, $"/containers/{Uri.EscapeDataString(id)}/json", ct: ct);
            var running = c?["State"]?["Running"]?.GetValue<bool>() ?? false;
            if (!running)
            {
                var exitCode = c?["State"]?["ExitCode"]?.GetValue<int>() ?? -1;
                throw new InvalidOperationException($"The new version stopped straight away (exit code {exitCode}).");
            }

            var health = c?["State"]?["Health"]?["Status"]?.GetValue<string>();
            if (string.IsNullOrEmpty(health) || health == "healthy")
            {
                return;
            }

            if (health == "unhealthy")
            {
                throw new InvalidOperationException("The new version failed its health check.");
            }

            if (DateTime.UtcNow > deadline)
            {
                log("Health check still starting; keeping the new version as it is running.");
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }
}
