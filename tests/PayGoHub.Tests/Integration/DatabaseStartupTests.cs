using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PayGoHub.Infrastructure.Data;

namespace PayGoHub.Tests.Integration;

/// <summary>Runs only when a Postgres server is configured, as it is in CI.</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "ConnectionStrings__DefaultConnection";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to a Postgres server to run.";
        }
    }
}

public class DatabaseStartupTests
{
    // Nothing listens on port 1, so the connection is refused immediately.
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=paygohub;Username=paygohub;Timeout=2";

    private static WebApplicationFactory<Program> App(string connectionString, bool seedDemoApiClients = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Seed:DemoApiClients"] = seedDemoApiClients.ToString()
            }));
        });

    private static string EmptyDatabase() =>
        new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable))
        {
            Database = $"paygohub_it_{Guid.NewGuid():N}"
        }.ConnectionString;

    [Fact]
    public async Task Health_Returns503_WhenDatabaseIsUnreachable()
    {
        await using var app = App(Unreachable);
        using var client = app.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("unhealthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Liveness_Returns200_WithoutADatabase()
    {
        await using var app = App(Unreachable);
        using var client = app.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [PostgresFact]
    public async Task EmptyDatabase_IsMigratedSeededAndMatchesTheModel()
    {
        await using var app = App(EmptyDatabase());
        using var client = app.CreateClient();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PayGoHubDbContext>();
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

            var (missing, unmappedRequired) = await CompareSchemaAsync(db);
            Assert.Empty(missing);
            Assert.Empty(unmappedRequired);

            Assert.True(await db.ActivityLogs.AnyAsync());
            Assert.True(await db.Providers.AnyAsync());
            Assert.False(await db.ApiClients.AnyAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [PostgresFact]
    public async Task DemoApiClients_AreSeeded_OnlyWhenRequested()
    {
        await using var app = App(EmptyDatabase(), seedDemoApiClients: true);
        using var client = app.CreateClient();
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PayGoHubDbContext>();
        try
        {
            Assert.Equal(3, await db.ApiClients.CountAsync());
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>
    /// Columns the model maps that the database lacks, and required database columns the
    /// model never writes. Either one fails at runtime.
    /// </summary>
    private static async Task<(List<string> Missing, List<string> UnmappedRequired)> CompareSchemaAsync(PayGoHubDbContext db)
    {
        var mapped = db.Model.GetEntityTypes()
            .SelectMany(entity =>
            {
                var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
                return entity.GetProperties().Select(property => $"{table.Name}.{property.GetColumnName(table)}");
            })
            .ToHashSet();
        var tables = mapped.Select(column => column.Split('.')[0]).ToHashSet();

        var actual = new Dictionary<string, bool>();
        await db.Database.OpenConnectionAsync();
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = """
                SELECT table_name || '.' || column_name, is_nullable = 'NO' AND column_default IS NULL
                FROM information_schema.columns WHERE table_schema = 'public'
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                actual[reader.GetString(0)] = reader.GetBoolean(1);
            }
        }

        return (
            mapped.Where(column => !actual.ContainsKey(column)).Order().ToList(),
            actual.Where(column => column.Value && tables.Contains(column.Key.Split('.')[0]) && !mapped.Contains(column.Key))
                .Select(column => column.Key).Order().ToList());
    }
}
