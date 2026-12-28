using McpManager.Application.Services;
using McpManager.Core.Interfaces;
using McpManager.Core.Models;
using McpManager.Infrastructure.Connectors;
using McpManager.Infrastructure.Import;
using Moq;
using System.Text.Json.Nodes;
using System.Text.Json;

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
    public async Task GetConfiguredServersAsync_WriterHoldsGate_WaitsForCompletedEdit()
    {
        // Hold the writer gate explicitly so this test never depends on disk timing.
        var gate = (SemaphoreSlim)typeof(RovoCliConnector)
            .GetField("UpdateGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        await gate.WaitAsync();
        Task<IEnumerable<ConfiguredAgentServer>> read;
        try
        {
            read = _connector.GetConfiguredServersAsync();
            Assert.False(read.IsCompleted);
            _home.CreateSubdirectory(".rovo");
            await File.WriteAllTextAsync(await _connector.GetConfigurationPathAsync(), """{"mcpServers":{"ok":{}}}""");
        }
        finally
        {
            gate.Release();
        }
        Assert.Equal("ok", Assert.Single(await read).ServerId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetectInstalledAgentsAsync_ConfigReadFails_SkipsOnlyAffectedAgent(bool inaccessible)
    {
        _home.CreateSubdirectory(".rovo");
        var path = await _connector.GetConfigurationPathAsync();
        if (inaccessible)
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            await File.WriteAllTextAsync(path, "{");
        }
        var other = new Mock<IAgentConnector>();
        other.Setup(c => c.AgentType).Returns(AgentType.Claude);
        other.Setup(c => c.IsAgentInstalledAsync()).ReturnsAsync(true);
        other.Setup(c => c.GetConfiguredServersAsync()).ReturnsAsync([]);
        var manager = new AgentManager([_connector, other.Object]);

        Assert.Null(await manager.GetAgentByIdAsync("rovocli"));
        Assert.Equal("claude", Assert.Single(await manager.DetectInstalledAgentsAsync()).Id);

        if (inaccessible)
        {
            Directory.Delete(path);
        }
        await File.WriteAllTextAsync(path, """{"mcpServers":{}}""");
        var recovered = await manager.GetAgentByIdAsync("rovocli");
        Assert.NotNull(recovered);
        Assert.Empty(recovered.ConfiguredServers);
    }

    [Theory]
    [InlineData("\"say \\\"hello\\\" world\" --flag", "say \"hello\" world")]
    [InlineData("'say \\'hello\\' world' --flag", "say 'hello' world")]
    [InlineData("\"C:\\tool\\\"quoted text\" --flag", "C:\\tool\"quoted text")]
    [InlineData("\"C:\\tool\\\"quoted\\\" text\" --flag", "C:\\tool\"quoted\" text")]
    [InlineData("\"O'Brien\\my folder\\\" --flag", "O'Brien\\my folder\\")]
    [InlineData("\".\\my folder\\\" --flag", ".\\my folder\\")]
    [InlineData("\"..\\my folder\\\" --flag", "..\\my folder\\")]
    [InlineData("\"C:\\\" --flag", "C:\\")]
    public async Task AddServerToAgentAsync_QuotedArguments_PreservesArgumentBoundaries(string args, string expected)
    {
        Assert.True(await _connector.AddServerToAgentAsync("local", new() { ["command"] = "node", ["args"] = args }));
        var server = Assert.Single(await _connector.GetConfiguredServersAsync());
        var saved = JsonSerializer.Deserialize<string[]>(server.RawConfig["args"]);
        Assert.Equal(new[] { expected, "--flag" }, saved);
    }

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

    [Fact]
    public async Task AddServerToAgentAsync_ManualArguments_PreservesQuotedPathsAndEmptyArguments()
    {
        var config = new Dictionary<string, string>
        {
            ["command"] = "node",
            ["args"] = "\"my server.js\" --verbose 'two words' \"\""
        };

        Assert.True(await _connector.AddServerToAgentAsync("local", config));

        var server = Assert.Single(await _connector.GetConfiguredServersAsync());
        Assert.Equal("""["my server.js","--verbose","two words",""]""", server.RawConfig["args"]);
    }

    [Fact]
    public async Task ConcurrentEdits_AcrossConnectors_KeepEverySuccessfulChange()
    {
        var other = new RovoCliConnector(() => _home.FullName);
        var config = new Dictionary<string, string> { ["command"] = "node" };
        Assert.True(await _connector.AddServerToAgentAsync("old", config));

        var names = Enumerable.Range(1, 8).Select(i => $"new-{i}").ToArray();
        var edits = names.Select(name => other.AddServerToAgentAsync(name, config))
            .Append(_connector.RemoveServerFromAgentAsync("old"));

        Assert.All(await Task.WhenAll(edits), result => Assert.True(result));
        Assert.Equal(names, (await _connector.GetConfiguredServerIdsAsync()).Order());
    }

    [Fact]
    public async Task DetectSourcesAsync_ListsOnlyImportableRovoCommands()
    {
        _home.CreateSubdirectory(".rovo");
        await File.WriteAllTextAsync(await _connector.GetConfigurationPathAsync(), """
            {
              "mcpServers": {
                "local": { "command": "node", "args": ["my server.js"] },
                "http": { "transport": "http", "url": "https://example.org/http" },
                "events": { "transport": "sse", "url": "https://example.org/events" },
                "implicit": { "url": "https://example.org/mcp" }
              }
            }
            """);
        var importer = new ConfigImporter([_connector]);

        var source = Assert.Single(await importer.DetectSourcesAsync(), item => item.AgentName == "Rovo CLI");

        var local = Assert.Single(source.Servers);
        Assert.Equal("local", local.Name);
        Assert.Equal("node", local.Command);
        Assert.Equal("my server.js", Assert.Single(local.Args));
        Assert.Equal(4, (await _connector.GetConfiguredServerIdsAsync()).Count());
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

        await Assert.ThrowsAsync<InvalidDataException>(() => _connector.GetConfiguredServersAsync());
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
