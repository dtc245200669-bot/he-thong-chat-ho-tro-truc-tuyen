using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient("ChatServiceInternal", client =>
{
    var internalUrl = builder.Configuration["ChatService:InternalUrl"] ?? "http://localhost:5001";
    client.BaseAddress = new Uri(internalUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(3);
});

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/app-config.js", (IConfiguration config) =>
{
    var publicUrl = config["ChatService:PublicUrl"] ?? "http://localhost:5001";
    var json = JsonSerializer.Serialize(new { chatServiceUrl = publicUrl.TrimEnd('/') });
    return Results.Content($"window.APP_CONFIG = {json};", "application/javascript");
});

app.MapGet("/health", () => Results.Ok(new
{
    service = "WebClient",
    status = "Healthy",
    timestamp = DateTimeOffset.UtcNow
}));

app.MapGet("/api/system-health", async (IHttpClientFactory httpFactory, CancellationToken ct) =>
{
    try
    {
        var client = httpFactory.CreateClient("ChatServiceInternal");
        using var response = await client.GetAsync("health", ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return Results.Content(body, "application/json", statusCode: (int)response.StatusCode);
    }
    catch (Exception ex)
    {
        return Results.Json(new
        {
            service = "ChatService",
            status = "Unreachable",
            error = ex.Message,
            timestamp = DateTimeOffset.UtcNow
        }, statusCode: 503);
    }
});

app.Run();
