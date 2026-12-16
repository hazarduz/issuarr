using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Issuarr.Core.Configuration;
using Issuarr.Core.Test.TitleTests;
using Issuarr.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace Issuarr.Core.Test.PipelineTests;

[TestFixture]
public class UpdatesFixture
{
    private TempDb _db = null!;
    private ConfigService _config = null!;
    private FixedClock _clock = null!;

    [SetUp]
    public void SetUp()
    {
        _db = new TempDb();
        _config = new ConfigService(_db.Db);
        _clock = new FixedClock(new DateOnly(2026, 12, 16));
    }

    [TearDown]
    public void TearDown() => _db.Dispose();

    private sealed class FakeDocker(bool available = true) : IDockerSocketClient
    {
        public string SocketPath => "/var/run/docker.sock";
        public bool IsAvailable() => available;
        public List<(HttpMethod Method, string Path, string? Body)> Calls { get; } = [];
        public Func<HttpMethod, string, string?, byte[]>? HandleBytes { get; set; }
        public Func<HttpMethod, string, string?, JsonNode?>? HandleJson { get; set; }

        public Task<byte[]> SendBytesAsync(HttpMethod method, string path, object? body = null, Dictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            var bodyStr = body == null ? null : body is string s ? s : JsonSerializer.Serialize(body);
            Calls.Add((method, path, bodyStr));
            if (HandleBytes != null)
            {
                return Task.FromResult(HandleBytes(method, path, bodyStr));
            }

            var json = HandleJson?.Invoke(method, path, bodyStr);
            return Task.FromResult(json == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json.ToJsonString()));
        }

        public Task<JsonNode?> SendJsonAsync(HttpMethod method, string path, object? body = null, Dictionary<string, string>? headers = null, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            var bodyStr = body == null ? null : body is string s ? s : JsonSerializer.Serialize(body);
            Calls.Add((method, path, bodyStr));
            if (HandleJson != null)
            {
                return Task.FromResult(HandleJson(method, path, bodyStr));
            }

            return Task.FromResult<JsonNode?>(null);
        }
    }

    [Test]
    public async Task check_for_update_filters_drafts_prereleases_and_sorts_newer_first()
    {
        var http = new FakeHttp
        {
            Respond = (req, _) =>
            {
                Assert.That(req.Headers.Authorization?.Parameter, Is.EqualTo("ghp_secret"));
                var json = """
                [
                  {"tag_name":"v0.1.0","name":"Old","body":"old","draft":false,"prerelease":false,"published_at":"2026-11-27T00:00:00Z","html_url":"https://github.com/hazarduz/issuarr/releases/tag/v0.1.0"},
                  {"tag_name":"v0.2.0","name":"Current","body":"cur","draft":false,"prerelease":false,"published_at":"2026-12-16T00:00:00Z","html_url":"https://github.com/hazarduz/issuarr/releases/tag/v0.2.0"},
                  {"tag_name":"v0.3.0","name":"Release 0.3","body":"OTA updates","draft":false,"prerelease":false,"published_at":"2026-12-17T00:00:00Z","html_url":"https://github.com/hazarduz/issuarr/releases/tag/v0.3.0"},
                  {"tag_name":"v0.4.0","name":"Release 0.4","body":"More features","draft":false,"prerelease":false,"published_at":"2026-12-18T00:00:00Z","html_url":"https://github.com/hazarduz/issuarr/releases/tag/v0.4.0"},
                  {"tag_name":"v0.5.0-beta.1","name":"Beta","body":"beta","draft":false,"prerelease":true,"published_at":"2026-12-19T00:00:00Z","html_url":"https://example.com"},
                  {"tag_name":"v0.6.0","name":"Draft","body":"draft","draft":true,"prerelease":false,"published_at":null,"html_url":"https://example.com"}
                ]
                """;
                return FakeHttp.Text(json);
            },
        };

        _config.SaveMany(new Dictionary<string, string> { ["updateGithubToken"] = "ghp_secret" });
        var svc = new UpdateService(_config, new FakeDocker(available: false), new FakeHttpFactory(http), _clock, NullLogger<UpdateService>.Instance, "0.2.0");

        var result = await svc.CheckForUpdateAsync();
        Assert.That(result.Current, Is.EqualTo("0.2.0"));
        Assert.That(result.Mode, Is.EqualTo("manual"));
        Assert.That(result.Latest?.Version, Is.EqualTo("0.4.0"));
        Assert.That(result.Changes.Select(c => c.Version), Is.EqualTo(new[] { "0.4.0", "0.3.0" }));
    }

    [Test]
    public void check_for_update_surfaces_friendly_rate_limit_error()
    {
        var http = new FakeHttp
        {
            Respond = (_, _) =>
            {
                var res = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
                res.Headers.Add("X-RateLimit-Remaining", "0");
                res.Headers.Add("X-RateLimit-Reset", "1800000000");
                return res;
            },
        };
        var svc = new UpdateService(_config, new FakeDocker(available: false), new FakeHttpFactory(http), _clock, NullLogger<UpdateService>.Instance, "0.2.0");
        var ex = Assert.ThrowsAsync<InvalidOperationException>(() => svc.CheckForUpdateAsync());
        Assert.That(ex!.Message, Does.Contain("GitHub's limit"));
    }

    [Test]
    public void demux_logs_decodes_docker_multiplexed_frames()
    {
        byte[] Frame(byte streamType, string text)
        {
            var payload = Encoding.UTF8.GetBytes(text);
            var header = new byte[8];
            header[0] = streamType;
            header[4] = (byte)(payload.Length >> 24);
            header[5] = (byte)(payload.Length >> 16);
            header[6] = (byte)(payload.Length >> 8);
            header[7] = (byte)payload.Length;
            return [.. header, .. payload];
        }

        var combined = Frame(1, "[update] Downloading...\n").Concat(Frame(1, "RESULT {\"ok\":true,\"message\":\"Updated\"}\n")).ToArray();
        var text = DockerSocketClient.DemuxLogs(combined);
        Assert.That(text, Does.Contain("[update] Downloading..."));
        Assert.That(text, Does.Contain("RESULT {\"ok\":true"));
    }

    [Test]
    public void extract_user_config_strips_image_defaults_and_keeps_overrides()
    {
        var containerCfg = JsonNode.Parse("""
        {
          "Hostname": "abc123",
          "Entrypoint": ["dotnet", "Issuarr.dll"],
          "WorkingDir": "/app/issuarr/bin",
          "Env": ["ISSUARR_DATA=/config", "TZ=Europe/London"],
          "Labels": {"org.opencontainers.image.title": "Issuarr", "com.docker.compose.service": "issuarr"}
        }
        """)!.AsObject();

        var oldImageCfg = JsonNode.Parse("""
        {
          "Entrypoint": ["dotnet", "Issuarr.dll"],
          "WorkingDir": "/app/issuarr/bin",
          "Env": ["ISSUARR_DATA=/config"],
          "Labels": {"org.opencontainers.image.title": "Issuarr"}
        }
        """)!.AsObject();

        var user = SelfUpdateRunner.ExtractUserConfig(containerCfg, oldImageCfg);
        Assert.That(user.ContainsKey("Hostname"), Is.False);
        Assert.That(user.ContainsKey("Entrypoint"), Is.False);
        Assert.That(user.ContainsKey("WorkingDir"), Is.False);
        Assert.That(user["Env"]!.AsArray().Select(n => n!.GetValue<string>()), Is.EqualTo(new[] { "TZ=Europe/London" }));
        Assert.That(user["Labels"]!.AsObject().ContainsKey("com.docker.compose.service"), Is.True);
        Assert.That(user["Labels"]!.AsObject().ContainsKey("org.opencontainers.image.title"), Is.False);
    }

    [Test]
    public async Task self_update_runner_recreates_and_rolls_back_on_failed_start()
    {
        var docker = new FakeDocker(available: true);
        docker.HandleBytes = (method, path, _) =>
        {
            if (method == HttpMethod.Post && path.StartsWith("/images/create"))
            {
                return Encoding.UTF8.GetBytes("{\"status\":\"Pull complete\"}\n");
            }

            return Array.Empty<byte>();
        };
        docker.HandleJson = (method, path, _) =>
        {
            if (method == HttpMethod.Get && path == "/containers/old-id/json")
            {
                return JsonNode.Parse("""
                {
                  "Id": "old-id",
                  "Name": "/issuarr",
                  "Image": "sha256:old",
                  "Config": {"Image": "ghcr.io/hazarduz/issuarr:latest", "Env": ["TZ=UTC"]},
                  "HostConfig": {"Binds": ["/data:/data"]},
                  "NetworkSettings": {"Networks": {"default": {"Aliases": ["issuarr"]}}}
                }
                """);
            }

            if (method == HttpMethod.Get && path.StartsWith("/images/ghcr.io"))
            {
                return JsonNode.Parse("""{"Id": "sha256:new"}""");
            }

            if (method == HttpMethod.Post && path.StartsWith("/containers/create"))
            {
                return JsonNode.Parse("""{"Id": "new-id"}""");
            }

            if (method == HttpMethod.Get && path == "/containers/new-id/json")
            {
                // Simulate new container crashing immediately on startup.
                return JsonNode.Parse("""{"State": {"Running": false, "ExitCode": 139}}""");
            }

            return null;
        };

        var logs = new List<string>();
        var ex = Assert.ThrowsAsync<InvalidOperationException>(() => SelfUpdateRunner.RecreateAsync(docker, "old-id", logs.Add));
        Assert.That(ex!.Message, Does.Contain("previous version was restored"));
        Assert.That(docker.Calls.Any(c => c.Method == HttpMethod.Delete && c.Path == "/containers/new-id?force=true"), Is.True);
        Assert.That(docker.Calls.Any(c => c.Method == HttpMethod.Post && c.Path == "/containers/old-id/rename?name=issuarr"), Is.True);
        Assert.That(docker.Calls.Any(c => c.Method == HttpMethod.Post && c.Path == "/containers/old-id/start"), Is.True);
    }

    [Test]
    public async Task apply_update_spawns_helper_and_collects_result_after_exit()
    {
        var helperExited = false;
        var docker = new FakeDocker(available: true);
        docker.HandleBytes = (method, path, _) =>
        {
            if (method == HttpMethod.Get && path.Contains("/logs"))
            {
                return Encoding.UTF8.GetBytes("[update] Downloading ghcr.io/hazarduz/issuarr:latest...\nRESULT {\"ok\":true,\"message\":\"Updated and restarted.\"}\n");
            }

            return Array.Empty<byte>();
        };
        docker.HandleJson = (method, path, _) =>
        {
            if (method == HttpMethod.Get && path.StartsWith("/containers/json"))
            {
                return helperExited
                    ? JsonNode.Parse("""[{"Id":"helper-1","State":"exited","Created":1000}]""")
                    : JsonNode.Parse("[]");
            }

            if (method == HttpMethod.Get && path.EndsWith("/json") && path.StartsWith("/containers/"))
            {
                return JsonNode.Parse("""
                {
                  "Id": "self-123",
                  "Image": "sha256:cur",
                  "Config": {"Image": "ghcr.io/hazarduz/issuarr:latest"},
                  "Mounts": [{"Destination": "/var/run/docker.sock", "Source": "/run/podman/podman.sock"}]
                }
                """);
            }

            if (method == HttpMethod.Post && path.StartsWith("/containers/create"))
            {
                return JsonNode.Parse("""{"Id": "helper-1"}""");
            }

            return null;
        };

        var svc = new UpdateService(_config, docker, new FakeHttpFactory(new FakeHttp()), _clock, NullLogger<UpdateService>.Instance, "0.2.0");
        var applied = await svc.ApplyUpdateAsync("0.3.0");
        Assert.That(applied.Message, Does.Contain("v0.3.0"));

        var createCall = docker.Calls.Single(c => c.Method == HttpMethod.Post && c.Path.StartsWith("/containers/create"));
        Assert.That(createCall.Body, Does.Contain("--self-update"));
        Assert.That(createCall.Body, Does.Contain("/run/podman/podman.sock:/var/run/docker.sock"));
        Assert.That(createCall.Body, Does.Contain("issuarr.update-helper"));
        Assert.That(docker.Calls.Any(c => c.Method == HttpMethod.Post && c.Path == "/containers/helper-1/start"), Is.True);

        // Simulate helper finishing and verify status collection persists the result and cleans up the helper.
        helperExited = true;
        var status = await svc.GetStatusAsync();
        Assert.That(status.Running, Is.False);
        Assert.That(status.Last?.Ok, Is.True);
        Assert.That(status.Last?.Message, Is.EqualTo("Updated and restarted."));
        Assert.That(status.Last?.Steps, Does.Contain("Downloading ghcr.io/hazarduz/issuarr:latest..."));
        Assert.That(docker.Calls.Any(c => c.Method == HttpMethod.Delete && c.Path == "/containers/helper-1?force=true"), Is.True);
    }

    [Test]
    public async Task scheduled_check_auto_installs_only_when_enabled_in_docker_mode()
    {
        var http = new FakeHttp
        {
            Respond = (_, _) => FakeHttp.Text("""[{"tag_name":"v0.3.0","name":"0.3.0","body":"new","draft":false,"prerelease":false,"published_at":"2026-12-16T00:00:00Z","html_url":"https://example.com"}]"""),
        };
        var docker = new FakeDocker(available: true)
        {
            HandleJson = (method, path, _) =>
            {
                if (path.StartsWith("/containers/json")) return JsonNode.Parse("[]");
                if (method == HttpMethod.Get && path.StartsWith("/containers/"))
                    return JsonNode.Parse("""{"Id":"self-1","Image":"sha256:cur","Config":{"Image":"ghcr.io/hazarduz/issuarr:latest"},"Mounts":[]}""");
                if (method == HttpMethod.Post && path.StartsWith("/containers/create"))
                    return JsonNode.Parse("""{"Id":"helper-auto"}""");
                return null;
            },
        };

        var svc = new UpdateService(_config, docker, new FakeHttpFactory(http), _clock, NullLogger<UpdateService>.Instance, "0.2.0");

        // Auto-install off by default: only reports update available.
        var msg1 = await svc.RunScheduledCheckAsync();
        Assert.That(msg1, Is.EqualTo("Update available: v0.3.0"));
        Assert.That(docker.Calls.Any(c => c.Path.StartsWith("/containers/create")), Is.False);

        // Turn auto-install on: triggers detached OTA helper automatically.
        _config.SaveMany(new Dictionary<string, string> { ["autoInstallUpdates"] = "true" });
        var msg2 = await svc.RunScheduledCheckAsync();
        Assert.That(msg2, Does.Contain("Downloading v0.3.0"));
        Assert.That(docker.Calls.Any(c => c.Path.StartsWith("/containers/helper-auto/start")), Is.True);
    }
}
