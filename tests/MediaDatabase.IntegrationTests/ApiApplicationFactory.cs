using AsyncVideoProcessing.Shared.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MediaDatabase.IntegrationTests;

public sealed class ApiApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;

    public ApiApplicationFactory()
    {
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
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = _connectionString,
                ["VideoStorage:RootPath"] = StorageRoot,
                ["VideoStorage:MaxUploadSizeBytes"] = "1024"
            });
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
