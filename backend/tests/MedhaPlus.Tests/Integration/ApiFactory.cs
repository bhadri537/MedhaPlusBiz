using System.Net.Http.Headers;
using System.Net.Http.Json;
using MedhaPlus.Core.Background;
using MedhaPlus.Core.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace MedhaPlus.Tests.Integration;

/// <summary>
/// Boots the real API against a throw-away PostgreSQL database.
/// Set MEDHAPLUS_TEST_DB to point at a server (default: localhost, user/password medhaplus).
/// Background workers are disabled; tests drive the dispatcher explicitly for determinism.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@test.local";
    public const string AdminPassword = "Test@12345";
    private readonly string _dbName = $"medhaplus_test_{Guid.NewGuid():N}";
    private readonly string _server = Environment.GetEnvironmentVariable("MEDHAPLUS_TEST_DB") ?? "Host=localhost;Port=5432;Username=medhaplus;Password=medhaplus";
    private readonly string _exports = Path.Combine(Path.GetTempPath(), "medhaplus-tests", Guid.NewGuid().ToString("N"));

    public string ConnectionString => $"{_server};Database={_dbName}";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", ConnectionString);
        builder.UseSetting("Workers:Enabled", "false");
        builder.UseSetting("Security:EncryptionKey", "integration-test-encryption-key");
        builder.UseSetting("Security:HashingKey", "integration-test-hashing-key");
        builder.UseSetting("Jwt:SigningKey", "integration-test-signing-key-0123456789abcdef");
        builder.UseSetting("Seed:AdminEmail", AdminEmail);
        builder.UseSetting("Seed:AdminPassword", AdminPassword);
        builder.UseSetting("Seed:SampleData", "false");
        builder.UseSetting("Messaging:DefaultProvider", "simulator");
        builder.UseSetting("Messaging:RetryBaseSeconds", "0");
        builder.UseSetting("Messaging:MaxMessagesPerMinute", "6000");
        builder.UseSetting("WhatsApp:Simulator:FailureRate", "0");
        builder.UseSetting("WhatsApp:Simulator:DeliveredAfterSeconds", "0");
        builder.UseSetting("WhatsApp:Simulator:ReadAfterSeconds", "0");
        builder.UseSetting("WhatsApp:Meta:AppSecret", "meta-app-secret");
        builder.UseSetting("WhatsApp:Meta:VerifyToken", "verify-me");
        builder.UseSetting("RateLimiting:PermitPerMinute", "100000");
        builder.UseSetting("RateLimiting:SendPermitPerMinute", "100000");
        builder.UseSetting("Storage:ExportPath", _exports);
        builder.UseSetting("Storage:MediaPath", Path.Combine(_exports, "media"));
    }

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(_server + ";Database=postgres");
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{_dbName}\"", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(_server + ";Database=postgres");
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_dbName}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync();
        if (Directory.Exists(_exports)) Directory.Delete(_exports, true);
    }

    public async Task<HttpClient> AdminClientAsync()
    {
        var client = CreateClient();
        var res = await client.PostAsJsonAsync("/api/auth/login", new { email = AdminEmail, password = AdminPassword });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<LoginBody>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.Token);
        return client;
    }

    /// <summary>Runs the queue worker until nothing is due (sends, then applies simulated receipts).</summary>
    public async Task DrainQueueAsync()
    {
        var dispatcher = Services.GetRequiredService<MessageDispatcher>();
        for (var i = 0; i < 10; i++)
        {
            var n = await dispatcher.RunOnceAsync(CancellationToken.None);
            if (n == 0) { await dispatcher.RunOnceAsync(CancellationToken.None); break; }
        }
    }

    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> fn)
    {
        using var scope = Services.CreateScope();
        return await fn(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public async Task<string> RawSqlScalarAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? "";
    }

    private record LoginBody(string Token);
}

[CollectionDefinition("api")]
public class ApiCollection : ICollectionFixture<ApiFactory>;
