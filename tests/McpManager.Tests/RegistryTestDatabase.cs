using McpManager.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace McpManager.Tests;

internal sealed class RegistryTestDatabase : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), $"mcpmanager-test-{Guid.NewGuid():N}.db");

    public RegistryTestDatabase()
    {
        var options = new DbContextOptionsBuilder<McpManagerDbContext>()
            .UseSqlite($"Data Source={Path}")
            .Options;
        using var context = new McpManagerDbContext(options);
        context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection($"Data Source={Path}");
        SqliteConnection.ClearPool(connection);
        File.Delete(Path);
        File.Delete(Path + "-wal");
        File.Delete(Path + "-shm");
    }
}
