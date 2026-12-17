using AsyncVideoProcessing.Shared.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDatabase.IntegrationTests;

public class ApiApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly bool _enableOutboxPublisher;
    private readonly IReadOnlyDictionary<string, string?>? _configurationOverrides;

    public ApiApplicationFactory() : this(enableOutboxPublisher: false)
    {
    }

    protected ApiApplicationFactory(
        bool enableOutboxPublisher,
        IReadOnlyDictionary<string, string?>? configurationOverrides = null)
    {
        _enableOutboxPublisher = enableOutboxPublisher;
        _configurationOverrides = configurationOverrides;
        _connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__PostgreSql")
            ?? throw new InvalidOperationException(
                "Set ConnectionStrings__PostgreSql to a PostgreSQL test database before running API integration tests.");
        StorageRoot = Path.Combine(Path.GetTempPath(), $"media-api-tests-{Guid.NewGuid():N}");
    }

    public string StorageRoot { get; }

    public async Task EnsureDatabaseAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
        await dbContext.Database.MigrateAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var contentRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MediaApi"));
        builder.UseContentRoot(contentRoot);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = _connectionString,
                ["VideoStorage:RootPath"] = StorageRoot,
                ["VideoStorage:MaxUploadSizeBytes"] = "1024",
                ["RabbitMq:OutboxPublisherEnabled"] = _enableOutboxPublisher.ToString()
            };
            if (_configurationOverrides is not null)
            {
                foreach (var setting in _configurationOverrides)
                {
                    settings[setting.Key] = setting.Value;
                }
            }

            configuration.AddInMemoryCollection(settings);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(StorageRoot))
        {
            Directory.Delete(StorageRoot, recursive: true);
        }
    }
}
