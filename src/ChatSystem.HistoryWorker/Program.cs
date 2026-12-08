using ChatSystem.HistoryWorker.Data;
using ChatSystem.HistoryWorker.Services;
using ChatSystem.HistoryWorker.Workers;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);

builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

var connectionString = builder.Configuration.GetConnectionString("ChatDb")
    ?? "Host=localhost;Port=5432;Database=support_chat;Username=postgres;Password=postgres";

builder.Services.AddDbContext<HistoryDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddScoped<HistoryEventProcessor>();
builder.Services.AddHostedService<RabbitMqHistoryWorker>();

var host = builder.Build();

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HistoryWorker.Startup");
await HistorySchemaInitializer.InitializeWithRetryAsync(host.Services, logger);

await host.RunAsync();
