using AsyncVideoProcessing.Shared.Data;
using MediaWorker;
using MediaWorker.Configuration;
using MediaWorker.Processing;
using MediaWorker.Storage;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDbContextFactory<MediaDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSql")));
builder.Services.Configure<WorkerOptions>(
    builder.Configuration.GetSection(WorkerOptions.SectionName));
builder.Services.Configure<WorkerRabbitMqOptions>(
    builder.Configuration.GetSection(WorkerRabbitMqOptions.SectionName));
builder.Services.AddSingleton<IVideoFileStorage, LocalVideoFileStorage>();
builder.Services.AddSingleton<IVideoProcessor, ExternalVideoProcessor>();
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
