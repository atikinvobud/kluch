using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
builder.AddCommonApi("/hubs/notifications");
builder.AddDomainService<UserDb>(checkUser: false);
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<SessionTokens>();
builder.Services.AddScoped<Recovery>();
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(ApiSetup.Required(builder.Configuration, "Redis:Connection")));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 25, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.Events.OnTokenValidated = async context =>
    {
        if (!Guid.TryParse(context.Principal?.FindFirst("sub")?.Value, out var id))
        {
            context.Fail("Invalid subject");
            return;
        }

        var db = context.HttpContext.RequestServices.GetRequiredService<UserDb>();
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && u.DeletedAt == null,
            context.HttpContext.RequestAborted);
        if (user is null || user.Version != context.Principal!.FindFirst("ver")?.Value)
            context.Fail("Inactive session");
    };
});
builder.Services.AddSignalR();
builder.Services.AddScoped<IDomainEventHandler, UserEventHandler>();
builder.Services.AddHostedService(provider => new InboxWorker<UserDb>(provider.GetRequiredService<IServiceScopeFactory>(),
    provider.GetRequiredService<RabbitTopology>(), "user", provider.GetRequiredService<ILogger<InboxWorker<UserDb>>>()));
var app = builder.Build();
app.UseDomainService();
app.UseRateLimiter();
app.MapGrpcService<UserStatusRpc>();
UserEndpoints.Map(app);
Notifications.Map(app);
await app.MigrateAsync<UserDb>();
app.Run();

