using AsyncVideoProcessing.Shared.Data;
using MediaWorker;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDbContext<MediaDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSql")));
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
