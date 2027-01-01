using AsyncVideoProcessing.Shared.Data;
using MediaApi.Configuration;
using MediaApi.Endpoints;
using MediaApi.Messaging;
using MediaApi.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

var maxUploadBytes = builder.Configuration.GetValue<long?>("VideoStorage:MaxUploadSizeBytes")
    ?? 500_000_000;
if (maxUploadBytes <= 0)
{
    throw new InvalidOperationException("VideoStorage:MaxUploadSizeBytes must be greater than zero.");
}

var maxRequestBytes = checked(maxUploadBytes + 1024 * 1024);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxRequestBytes);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxRequestBytes);
builder.Services.AddOpenApi();
var allowedWebOrigins = builder.Configuration
    .GetSection("WebClient:AllowedOrigins")
    .Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowedWebOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()));
builder.Services.AddProblemDetails(options =>
    options.CustomizeProblemDetails = context =>
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier);
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddDbContext<MediaDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSql"),
        npgsql => npgsql.MigrationsAssembly("MediaApi")));
builder.Services.Configure<VideoStorageOptions>(builder.Configuration.GetSection("VideoStorage"));
builder.Services.AddSingleton<IVideoStorage, LocalVideoStorage>();
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));
builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddHostedService<OutboxPublisherBackgroundService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseCors();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .WithName("HealthCheck");
app.MapVideoEndpoints();
app.MapJobEndpoints();
app.MapDashboardEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<MediaDbContext>();
    await dbContext.Database.MigrateAsync();
}

app.Run();

public partial class Program
{
}
