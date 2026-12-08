using ChatSystem.ChatService.Data;
using ChatSystem.ChatService.Hubs;
using ChatSystem.ChatService.Infrastructure;
using ChatSystem.ChatService.Messaging;
using ChatSystem.ChatService.Services;
using ChatSystem.Contracts;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
});

var connectionString = builder.Configuration.GetConnectionString("ChatDb")
    ?? "Host=localhost;Port=5432;Database=support_chat;Username=postgres;Password=postgres";

builder.Services.AddDbContext<ChatDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<IRabbitMqEventPublisher, RabbitMqEventPublisher>();
builder.Services.AddHostedService<OutboxDispatcherService>();
builder.Services.AddScoped<ConversationService>();

builder.Services.AddSignalR();

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:3000", "http://localhost:5002"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("ChatCors", policy =>
    {
        if (allowedOrigins.Contains("*"))
        {
            policy.SetIsOriginAllowed(_ => true)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
        else
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .AllowCredentials();
        }
    });
});

var app = builder.Build();

await SchemaInitializer.InitializeWithRetryAsync(app.Services, app.Logger);

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseCors("ChatCors");

app.MapGet("/health", async (ChatDbContext db, IRabbitMqEventPublisher publisher, CancellationToken ct) =>
{
    bool dbOk;
    try
    {
        dbOk = await db.Database.CanConnectAsync(ct);
    }
    catch
    {
        dbOk = false;
    }

    var rabbitConnected = publisher.IsConnected;
    var status = dbOk ? (rabbitConnected ? "Healthy" : "Degraded") : "Unhealthy";
    var payload = new
    {
        service = "ChatService",
        status,
        database = dbOk ? "Up" : "Down",
        rabbitmq = rabbitConnected ? "Connected" : "Disconnected (Outbox active)",
        timestamp = DateTimeOffset.UtcNow
    };

    return dbOk ? Results.Ok(payload) : Results.Json(payload, statusCode: 503);
});

app.MapPost("/conversations", async (
    CreateConversationRequest request,
    ConversationService service,
    HttpContext http,
    CancellationToken ct) =>
{
    var correlationId = CorrelationIdMiddleware.GetOrCreate(http);
    var result = await service.CreateConversationAsync(request, correlationId, ct);
    return result.Success
        ? Results.Created($"/conversations/{result.Data!.Id}", result.Data)
        : Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
});

app.MapGet("/conversations", async (
    string? status,
    ConversationService service,
    CancellationToken ct) =>
{
    var items = await service.ListConversationsAsync(status, ct);
    return Results.Ok(items);
});

app.MapGet("/conversations/{id:guid}", async (
    Guid id,
    ConversationService service,
    CancellationToken ct) =>
{
    var item = await service.GetConversationAsync(id, ct);
    return item is not null
        ? Results.Ok(item)
        : Results.NotFound(new { error = "Conversation not found." });
});

app.MapGet("/conversations/{id:guid}/messages", async (
    Guid id,
    ConversationService service,
    CancellationToken ct) =>
{
    var result = await service.GetMessagesAsync(id, ct);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
});

app.MapPost("/conversations/{id:guid}/join", async (
    Guid id,
    JoinConversationRequest request,
    ConversationService service,
    HttpContext http,
    CancellationToken ct) =>
{
    var correlationId = CorrelationIdMiddleware.GetOrCreate(http);
    var result = await service.JoinAsAgentAsync(id, request.AgentName, correlationId, ct);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
});

app.MapPost("/conversations/{id:guid}/close", async (
    Guid id,
    CloseConversationRequest? request,
    ConversationService service,
    HttpContext http,
    CancellationToken ct) =>
{
    var correlationId = CorrelationIdMiddleware.GetOrCreate(http);
    var result = await service.CloseConversationAsync(id, request, correlationId, ct);
    return result.Success
        ? Results.Ok(result.Data)
        : Results.Json(new { error = result.ErrorMessage }, statusCode: result.StatusCode);
});

app.MapHub<ChatHub>("/hubs/chat");

app.Run();
