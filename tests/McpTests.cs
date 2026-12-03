using System.Diagnostics;
using System.Net;
using System.Net.ServerSentEvents;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Spectre.Console.Testing;
using SteamMcp.Cli;
using SteamMcp.Library;
using SteamMcp.Mcp;

namespace SteamMcp.Tests;

public sealed class McpTests
{
    private const string ModernProtocolVersion = "2026-07-28";
    private const string LegacyProtocolVersion = "2025-11-25";

    [Theory]
    [InlineData("--help", "serve")]
    [InlineData("--version", null)]
    public async Task CliHelpAndVersion(string argument, string? expected)
    {
        var console = new TestConsole();
        Assert.Equal(0, await SteamCli.RunAsync([argument], TestContext.Current.CancellationToken, console));
        Assert.Contains(expected ?? SteamCli.Version, console.Output);
    }

    [Theory]
    [InlineData("udp", "8080", "Transport")]
    [InlineData("http", "70000", "Port")]
    public async Task InvalidCliSettingsAreActionable(string transport, string port, string expected)
    {
        var console = new TestConsole();
        Assert.Equal(2, await SteamCli.RunAsync(["serve", "--transport", transport, "--port", port], TestContext.Current.CancellationToken, console));
        Assert.Contains(expected, console.Output);
    }

    [Fact]
    public async Task OfficialStdioClientGetsToolsAndActionableMissingLogin()
    {
        using var storage = new TemporaryData();
        var token = TestContext.Current.CancellationToken;
        var environment = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        environment["STEAM_MCP_DataDirectory"] = storage.Options.DataDirectory;
        var transport = new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = [typeof(McpHost).Assembly.Location, "serve"],
            InheritEnvironmentVariables = false,
            EnvironmentVariables = environment
        });
        await using var client = await ConnectModernAsync(transport, token);
        await AssertToolsAsync(client, token);

        var result = await client.CallToolAsync("get_library_summary", cancellationToken: token);

        Assert.True(result.IsError);
        Assert.Contains(
            result.Content.OfType<TextContentBlock>(),
            block => block.Text.Contains("steam-mcp login"));
    }

    [Fact]
    public async Task StreamableHttpInvokesLibraryAndRejectsCrossOriginOrForeignHost()
    {
        using var storage = new TemporaryData();
        var token = TestContext.Current.CancellationToken;
        await using var app = McpHost.BuildHttp(storage.Options with { Port = GetPort() }, services =>
            services.AddSingleton<ILibrarySnapshot>(new LibraryTests.Snapshot(LibraryTests.Games)));
        await app.StartAsync(token);
        var baseAddress = new Uri(app.Urls.Single());
        await using var transport = new HttpClientTransport(new() { Endpoint = new(baseAddress, "/mcp") });
        await using var client = await ConnectModernAsync(transport, token);
        await AssertToolsAsync(client, token);

        var result = await client.CallToolAsync("search_owned_games",
            new Dictionary<string, object?> { ["name"] = "Portal", ["limit"] = 1 }, cancellationToken: token);
        Assert.False(result.IsError ?? false);
        var data = result.StructuredContent!.Value;
        Assert.Equal(2, data.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, data.GetProperty("nextOffset").GetInt32());
        Assert.Equal(1, data.GetProperty("items").GetArrayLength());
        var invalid = await client.CallToolAsync("get_game_playtime",
            new Dictionary<string, object?> { ["appId"] = 0 }, cancellationToken: token);
        Assert.True(invalid.IsError);

        using var http = new HttpClient { BaseAddress = baseAddress };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("Origin", "https://untrusted.example");
        using var response = await http.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var foreign = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        foreign.Headers.Host = "untrusted.example";
        using var rebound = await http.SendAsync(foreign, token);
        Assert.Equal(HttpStatusCode.Forbidden, rebound.StatusCode);
        using var live = await http.GetAsync("/health/live", token);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        using var ready = await http.GetAsync("/health/ready", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    public async Task StreamableHttpDiscoversWithoutASessionAndRejectsLegacyInitialization()
    {
        using var storage = new TemporaryData();
        var token = TestContext.Current.CancellationToken;

        await using var app = McpHost.BuildHttp(storage.Options with { Port = GetPort() });
        await app.StartAsync(token);

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");

        using var discovery = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(DiscoveryRequest(1), Encoding.UTF8, "application/json")
        };
        discovery.Headers.Add("MCP-Protocol-Version", ModernProtocolVersion);
        discovery.Headers.Add("Mcp-Method", RequestMethods.ServerDiscover);

        using var discovered = await http.SendAsync(discovery, token);
        Assert.Equal(HttpStatusCode.OK, discovered.StatusCode);
        Assert.False(discovered.Headers.Contains("Mcp-Session-Id"));

        await using (var stream = await discovered.Content.ReadAsStreamAsync(token))
        {
            await using var events = SseParser.Create(stream)
                .EnumerateAsync(token)
                .GetAsyncEnumerator(token);
            Assert.True(await events.MoveNextAsync());

            using var discoveryJson = JsonDocument.Parse(events.Current.Data);
            AssertDiscovery(discoveryJson.RootElement, 1);
        }

        using var legacy = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(LegacyInitializeRequest(2), Encoding.UTF8, "application/json")
        };
        legacy.Headers.Add("MCP-Protocol-Version", LegacyProtocolVersion);

        using var rejected = await http.SendAsync(legacy, token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.False(rejected.Headers.Contains("Mcp-Session-Id"));

        using var rejectionJson = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync(token));
        AssertLegacyRejection(rejectionJson.RootElement, 2);
    }

    [Fact]
    public void NonLoopbackRequiresOptInAndExactHost()
    {
        var options = new AppOptions { Host = "0.0.0.0" };
        Assert.Throws<ConfigurationException>(() => new HttpAccess(options));
        Assert.Throws<ConfigurationException>(() => new HttpAccess(options with { AllowNonLoopback = true, AllowedHosts = "*" }));
        Assert.NotNull(new HttpAccess(options with { AllowNonLoopback = true, AllowedHosts = "steam-mcp" }));
    }

    [Fact]
    public async Task StdioStdoutContainsOnlyMcpMessagesEvenWithVerboseLogging()
    {
        using var storage = new TemporaryData();
        var token = TestContext.Current.CancellationToken;
        using var process = new Process
        {
            StartInfo = new("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { typeof(McpHost).Assembly.Location, "serve" }
            }
        };
        process.StartInfo.Environment["STEAM_MCP_DataDirectory"] = storage.Options.DataDirectory;
        process.StartInfo.Environment["Logging__LogLevel__Default"] = "Trace";
        Assert.True(process.Start());

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardInput.WriteLineAsync(LegacyInitializeRequest(1).AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);

            var rejection = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(rejection);
            using (var json = JsonDocument.Parse(rejection))
            {
                AssertLegacyRejection(json.RootElement, 1);
            }

            await process.StandardInput.WriteLineAsync(DiscoveryRequest(2).AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);

            var discovery = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(discovery);
            using (var json = JsonDocument.Parse(discovery))
            {
                AssertDiscovery(json.RootElement, 2);
            }

            process.StandardInput.Close();
            var rest = await process.StandardOutput.ReadToEndAsync(timeout.Token);

            foreach (var line in rest.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using var json = JsonDocument.Parse(line);
                Assert.Equal("2.0", json.RootElement.GetProperty("jsonrpc").GetString());
            }

            await process.WaitForExitAsync(timeout.Token);
            _ = await stderr;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public async Task OptionalLiveSteamLibrary()
    {
        var path = Environment.GetEnvironmentVariable("STEAM_MCP_LIVE_TEST_DATA");
        Assert.SkipWhen(string.IsNullOrEmpty(path), "Set STEAM_MCP_LIVE_TEST_DATA to explicitly opt in.");
        var environment = StdioClientTransportOptions.GetDefaultEnvironmentVariables();
        environment["STEAM_MCP_DataDirectory"] = path;
        var token = TestContext.Current.CancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var transport = new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = [typeof(McpHost).Assembly.Location, "serve"],
            InheritEnvironmentVariables = false,
            EnvironmentVariables = environment
        });
        await using var client = await ConnectModernAsync(transport, deadline.Token);
        while (true)
        {
            var result = await client.CallToolAsync("get_library_summary", cancellationToken: deadline.Token);
            if (result.IsError != true)
            {
                Assert.True(result.StructuredContent!.Value.GetProperty("gameCount").GetInt32() >= 0);
                return;
            }
            await Task.Delay(500, deadline.Token);
        }
    }

    [Fact]
    public async Task OptionalTunnelDevProxy()
    {
        var endpoint = Environment.GetEnvironmentVariable("STEAM_MCP_TEST_ENDPOINT");
        Assert.SkipWhen(string.IsNullOrEmpty(endpoint), "Set STEAM_MCP_TEST_ENDPOINT to the dev proxy URL.");
        var token = TestContext.Current.CancellationToken;
        await using var transport = new HttpClientTransport(new() { Endpoint = new Uri(endpoint!) });
        await using var client = await ConnectModernAsync(transport, token);
        await AssertToolsAsync(client, token);
    }

    private static Task<McpClient> ConnectModernAsync(IClientTransport transport, CancellationToken token) =>
        McpClient.CreateAsync(transport, new McpClientOptions { ProtocolVersion = ModernProtocolVersion },
            cancellationToken: token);

    private static string DiscoveryRequest(int id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id,
        method = RequestMethods.ServerDiscover,
        @params = new
        {
            _meta = new Dictionary<string, object>
            {
                [MetaKeys.ProtocolVersion] = ModernProtocolVersion,
                [MetaKeys.ClientInfo] = new { name = "protocol-test", version = "1" },
                [MetaKeys.ClientCapabilities] = new Dictionary<string, object>()
            }
        }
    });

    private static string LegacyInitializeRequest(int id) => JsonSerializer.Serialize(new
    {
        jsonrpc = "2.0",
        id,
        method = RequestMethods.Initialize,
        @params = new
        {
            protocolVersion = LegacyProtocolVersion,
            capabilities = new Dictionary<string, object>(),
            clientInfo = new { name = "legacy-test", version = "1" }
        }
    });

    private static void AssertDiscovery(JsonElement message, int id)
    {
        Assert.Equal("2.0", message.GetProperty("jsonrpc").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());

        var result = message.GetProperty("result");
        var version = Assert.Single(result.GetProperty("supportedVersions").EnumerateArray());
        Assert.Equal(ModernProtocolVersion, version.GetString());
    }

    private static void AssertLegacyRejection(JsonElement message, int id)
    {
        Assert.Equal("2.0", message.GetProperty("jsonrpc").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
        Assert.Equal(
            (int)McpErrorCode.UnsupportedProtocolVersion,
            message.GetProperty("error").GetProperty("code").GetInt32());
    }

    private static async Task AssertToolsAsync(McpClient client, CancellationToken token)
    {
        Assert.Equal(ModernProtocolVersion, client.NegotiatedProtocolVersion);

        var tools = await client.ListToolsAsync(cancellationToken: token);
        Assert.Equal(15, tools.Count);
        Assert.DoesNotContain(tools, tool => tool.Name == "get_wishlist");
        var search = Assert.Single(tools, tool => tool.Name == "search_owned_games");
        Assert.True(search.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.False(search.ProtocolTool.Annotations.DestructiveHint);
        Assert.True(search.ProtocolTool.Annotations.IdempotentHint);
        Assert.Contains("name", search.JsonSchema.GetProperty("required").EnumerateArray().Select(value => value.GetString()));
        Assert.True(search.ProtocolTool.OutputSchema.HasValue);
    }

    private static int GetPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
