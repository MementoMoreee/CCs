using System.Net;
using System.Threading.RateLimiting;
using Aurora;

var builder = WebApplication.CreateBuilder(args);
var cfg = builder.Configuration;
var password = cfg["Aurora:PasswordFile"] is { Length: > 0 } passwordFile
    ? File.ReadAllText(passwordFile).TrimEnd('\r', '\n')
    : cfg["Aurora:Password"];
if (password is not { Length: >= 16 and <= 128 })
    throw new InvalidOperationException("Set Aurora__Password (16–128 characters).");
var room = new Room(password, TimeProvider.System);

builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 4096);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, IPAddress>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress ?? IPAddress.None,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 240, Window = TimeSpan.FromSeconds(10) }));
});
var app = builder.Build();
app.Use(async (ctx, next) =>
{
    if (!ctx.Request.IsHttps && (ctx.Connection.RemoteIpAddress == null || !IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress)))
    {
        ctx.Response.StatusCode = 403;
        return;
    }
    ctx.Response.Headers.CacheControl = "no-store";
    await next(ctx);
});
app.UseRateLimiter();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
room.Map(app);
app.MapGet("/health", () => Results.Ok("Aurora Link"));
app.MapGet("/v2/health", () => Results.Ok("Aurora Play 2.5"));
app.Lifetime.ApplicationStopping.Register(room.Stop);
await app.StartAsync();
using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
try
{
    while (await timer.WaitForNextTickAsync(app.Lifetime.ApplicationStopping))
        room.Expire();
}
catch (OperationCanceledException) when (app.Lifetime.ApplicationStopping.IsCancellationRequested) { }
await app.StopAsync();
