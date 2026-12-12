using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OnlineTechStore.Api.Data;

namespace OnlineTechStore.Tests.Infrastructure;

/// <summary>
/// Creates isolated SQLite in-memory database instances for automated persistence and TDD tests.
/// Unlike EF Core's standard InMemory provider, SQLite enforces real relational constraints
/// (foreign keys, unique indexes, and concurrency tokens) and runs reliably in Linux CI.
/// </summary>
public sealed class TestDbContextFactory : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public TestDbContextFactory()
    {
        // Keep the in-memory SQLite connection open for the lifetime of the test so the schema persists across contexts
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        // Build all tables and constraints defined in AppDbContext.OnModelCreating
        using var context = new AppDbContext(_options);
        context.Database.EnsureCreated();
    }

    /// <summary>
    /// Creates a new AppDbContext instance sharing the same open in-memory SQLite database.
    /// Useful for simulating separate requests or concurrent users.
    /// </summary>
    public AppDbContext CreateContext() => new(_options);

    public void Dispose()
    {
        // Closing the connection immediately destroys the temporary in-memory database
        _connection.Dispose();
    }
}
