using McpManager.Core.Interfaces;
using McpManager.Core.Models;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace McpManager.Infrastructure.Connectors;

/// <summary>
/// Manages Rovo CLI's default user-level MCP configuration.
/// </summary>
public class RovoCliConnector(Func<string>? homeDirectoryResolver = null) : IAgentConnector
{
    private readonly string _directory = Path.Combine(
        homeDirectoryResolver?.Invoke() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".rovo");
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <inheritdoc />
    public AgentType AgentType => AgentType.RovoCli;

    /// <inheritdoc />
    public Task<bool> IsAgentInstalledAsync() => Task.FromResult(Directory.Exists(_directory));

    /// <inheritdoc />
    public Task<string> GetConfigurationPathAsync() => Task.FromResult(Path.Combine(_directory, "mcp.json"));

    /// <inheritdoc />
    public async Task<IEnumerable<string>> GetConfiguredServerIdsAsync() =>
        (await GetConfiguredServersAsync()).Select(server => server.ServerId);

    /// <inheritdoc />
    public async Task<IEnumerable<ConfiguredAgentServer>> GetConfiguredServersAsync()
    {
        var root = await ReadConfigAsync();
        if (root?["mcpServers"] is not JsonObject servers)
        {
            return [];
        }

        return servers.Select(pair => new ConfiguredAgentServer
        {
            ServerId = pair.Key,
            ConfiguredServerKey = pair.Key,
            RawConfig = pair.Value!.AsObject().ToDictionary(
                field => field.Key, field => field.Value is JsonValue value && value.TryGetValue<string>(out var text)
                    ? text
                    : field.Value?.ToJsonString() ?? string.Empty)
        }).ToList();
    }

    /// <inheritdoc />
    public async Task<bool> AddServerToAgentAsync(string serverId, Dictionary<string, string>? config = null)
    {
        var root = await ReadConfigAsync();
        if (root == null || string.IsNullOrWhiteSpace(serverId) || config == null)
        {
            return false;
        }

        root["mcpServers"] ??= new JsonObject();
        var servers = root["mcpServers"]!.AsObject();
        if (servers.ContainsKey(serverId))
        {
            return false;
        }

        try
        {
            var entry = CreateEntry(config);
            if (entry == null)
            {
                return false;
            }

            servers.Add(serverId, entry);
            Directory.CreateDirectory(_directory);
            await File.WriteAllTextAsync(await GetConfigurationPathAsync(), root.ToJsonString(Indented));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> RemoveServerFromAgentAsync(string serverId)
    {
        var root = await ReadConfigAsync();
        if (root?["mcpServers"] is not JsonObject servers || !servers.Remove(serverId))
        {
            return false;
        }

        await File.WriteAllTextAsync(await GetConfigurationPathAsync(), root.ToJsonString(Indented));
        return true;
    }

    /// <inheritdoc />
    public Task<bool> SetServerEnabledAsync(string serverId, bool enabled)
    {
        // Rovo tracks disabled server signatures separately in config.yml.
        return Task.FromResult(false);
    }

    private async Task<JsonObject?> ReadConfigAsync()
    {
        var path = await GetConfigurationPathAsync();
        if (!File.Exists(path))
        {
            return new JsonObject();
        }

        try
        {
            // Keep unknown fields intact and refuse to replace malformed configurations.
            var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
            if (JsonNode.Parse(await File.ReadAllTextAsync(path), documentOptions: options) is JsonObject root &&
                (!root.TryGetPropertyValue("mcpServers", out var map) ||
                 map is JsonObject servers && servers.All(pair => pair.Value is JsonObject)))
            {
                return root;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // An unreadable file must not block discovery of other agents.
        }

        return null;
    }

    private static JsonObject? CreateEntry(Dictionary<string, string> config)
    {
        var transport = config.GetValueOrDefault("transport") ?? config.GetValueOrDefault("type")
            ?? (config.ContainsKey("url") ? "http" : "stdio");
        var entry = new JsonObject { ["transport"] = transport };
        if (transport == "stdio" && !string.IsNullOrWhiteSpace(config.GetValueOrDefault("command")))
        {
            entry["command"] = config["command"];
            if (config.TryGetValue("args", out var args))
            {
                var arguments = args.TrimStart().StartsWith('[')
                    ? JsonSerializer.Deserialize<string[]>(args)
                    : args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (arguments == null || arguments.Any(arg => arg == null))
                {
                    return null;
                }
                entry["args"] = JsonSerializer.SerializeToNode(arguments);
            }
        }
        else if (transport is "http" or "sse" && Uri.TryCreate(config.GetValueOrDefault("url"),
            UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        {
            entry["url"] = config["url"];
        }
        else
        {
            return null;
        }

        var key = transport == "stdio" ? "env" : "headers";
        if (config.TryGetValue(key, out var values))
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(values);
            if (map == null || map.Values.Any(value => value == null))
            {
                return null;
            }
            entry[key] = JsonSerializer.SerializeToNode(map);
        }

        if (config.TryGetValue("enable_instructions", out var instructions))
        {
            if (!bool.TryParse(instructions, out var enabled))
            {
                return null;
            }
            entry["enable_instructions"] = enabled;
        }

        return entry;
    }
}
