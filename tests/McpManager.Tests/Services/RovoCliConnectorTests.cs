using McpManager.Application.Services;
using McpManager.Infrastructure.Connectors;
using System.Text.Json.Nodes;

namespace McpManager.Tests.Services;

public class RovoCliConnectorTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory();
    private readonly RovoCliConnector _connector;

    public RovoCliConnectorTests()
    {
        _connector = new RovoCliConnector(() => _home.FullName);
    }

    public void Dispose() => _home.Delete(recursive: true);

    [Fact]
    public async Task DetectInstalledAgentsAsync_RovoDirectoryExists_UsesDefaultMcpFile()
    {
        var manager = new AgentManager([_connector]);
        Assert.Empty(await manager.DetectInstalledAgentsAsync());
        var directory = _home.CreateSubdirectory(".rovo");

        var agent = Assert.Single(await manager.DetectInstalledAgentsAsync());

        Assert.Equal("Rovo CLI", agent.Name);
        Assert.Equal(Path.Combine(directory.FullName, "mcp.json"), agent.ConfigPath);
        Assert.Empty(agent.ConfiguredServers);
        Assert.False(File.Exists(agent.ConfigPath));
    }

    [Fact]
    public async Task AddServerToAgentAsync_Stdio_PreservesArgumentBoundariesAndEnvironment()
    {
        var config = new Dictionary<string, string>
        {
            ["command"] = "node",
            ["args"] = """["my server.js","--verbose"]""",
            ["env"] = """{"MODE":"test"}"""
        };

        Assert.True(await _connector.AddServerToAgentAsync("local", config));

        var server = Assert.Single(await _connector.GetConfiguredServersAsync());
        Assert.Equal("local", server.ConfiguredServerKey);
        Assert.Equal("stdio", server.RawConfig["transport"]);
        Assert.Equal("node", server.RawConfig["command"]);
        Assert.Equal(config["args"], server.RawConfig["args"]);
        Assert.Equal(config["env"], server.RawConfig["env"]);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("sse")]
    public async Task AddServerToAgentAsync_Remote_RoundTripsAndRemovesOnlyRequestedEntry(string transport)
    {
        _home.CreateSubdirectory(".rovo");
        var path = await _connector.GetConfigurationPathAsync();
        const string original = """{"version":1,"mcpServers":{"other":{"command":"node","extra":[1]}}}""";
        await File.WriteAllTextAsync(path, original);
        var config = new Dictionary<string, string>
        {
            ["type"] = transport,
            ["url"] = "https://example.org/mcp",
            ["headers"] = """{"X-Test":"value"}""",
            ["enable_instructions"] = "false"
        };

        Assert.True(await _connector.AddServerToAgentAsync("remote", config));

        var root = JsonNode.Parse(await File.ReadAllTextAsync(path));
        var remote = root!["mcpServers"]!["remote"]!;
        Assert.Equal(transport, remote["transport"]!.GetValue<string>());
        Assert.Equal(config["url"], remote["url"]!.GetValue<string>());
        Assert.Equal("value", remote["headers"]!["X-Test"]!.GetValue<string>());
        Assert.False(remote["enable_instructions"]!.GetValue<bool>());
        Assert.False(await _connector.AddServerToAgentAsync("other", config));
        Assert.False(await _connector.SetServerEnabledAsync("remote", false));
        Assert.False(await _connector.RemoveServerFromAgentAsync("missing"));
        Assert.True(await _connector.RemoveServerFromAgentAsync("remote"));
        Assert.Equal("other", Assert.Single(await _connector.GetConfiguredServerIdsAsync()));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original), JsonNode.Parse(await File.ReadAllTextAsync(path))));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"mcpServers":null}""")]
    [InlineData("""{"mcpServers":[]}""")]
    [InlineData("""{"mcpServers":{"bad":null}}""")]
    [InlineData("""{"mcpServers":{},"mcpServers":{}}""")]
    public async Task ReadConfigAsync_InvalidFile_DoesNotModifyContents(string original)
    {
        _home.CreateSubdirectory(".rovo");
        var path = await _connector.GetConfigurationPathAsync();
        await File.WriteAllTextAsync(path, original);

        Assert.Empty(await _connector.GetConfiguredServersAsync());
        Assert.False(await _connector.AddServerToAgentAsync("test", new() { ["command"] = "node" }));
        Assert.False(await _connector.RemoveServerFromAgentAsync("bad"));
        Assert.Equal(original, await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData("transport", "unknown")]
    [InlineData("type", "http")]
    [InlineData("args", "[null]")]
    [InlineData("env", "[]")]
    [InlineData("enable_instructions", "invalid")]
    public async Task AddServerToAgentAsync_InvalidOptions_DoesNotCreateFile(string key, string value)
    {
        var config = new Dictionary<string, string> { ["command"] = "node", [key] = value };

        Assert.False(await _connector.AddServerToAgentAsync("test", config));

        Assert.False(File.Exists(await _connector.GetConfigurationPathAsync()));
    }
}
