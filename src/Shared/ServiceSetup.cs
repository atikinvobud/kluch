using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Grpc.Net.Client;
using Kluchnik.Internal.V1;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Npgsql;

internal static class ServiceSetup
{
    public static void AddDomainService<T>(this WebApplicationBuilder builder, bool checkUser = true) where T : DbContext
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(8080, listen => listen.Protocols = HttpProtocols.Http1);
            options.ListenAnyIP(8081, listen => listen.Protocols = HttpProtocols.Http2);
        });
        var database = new NpgsqlConnectionStringBuilder
        {
            Host = ApiSetup.Required(builder.Configuration, "Database:Host"),
            Database = ApiSetup.Required(builder.Configuration, "Database:Name"),
            Password = ApiSetup.Required(builder.Configuration, "Database:Password")
        };
        database.Username = database.Database;
        builder.Services.AddDbContext<T>(options => options.UseNpgsql(database.ConnectionString));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton<RabbitTopology>();
        builder.Services.AddHostedService<OutboxWorker<T>>();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        builder.Services.AddSingleton<InternalAccess>();
        if (checkUser)
        {
            builder.Services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.Events.OnTokenValidated = async context =>
                {
                    if (!Guid.TryParse(context.Principal?.FindFirst("sub")?.Value, out var userId))
                    {
                        context.Fail("Invalid subject");
                        return;
                    }

                    var service = context.HttpContext.RequestServices.GetRequiredService<InternalAccess>();
                    try
                    {
                        var status = await service.Users.GetUserStatusAsync(new UserRequest { UserId = userId.ToString() },
                            service.Options(context.HttpContext.RequestAborted));
                        if (!status.Active || status.Version != context.Principal!.FindFirst("ver")?.Value)
                            context.Fail("Inactive session");
                    }
                    catch (RpcException) { context.Fail("Session verification unavailable"); }
                };
            });
        }
    }

    public static async Task MigrateAsync<T>(this WebApplication app) where T : DbContext
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<T>().Database.MigrateAsync(app.Lifetime.ApplicationStopping);
    }

    public static void UseDomainService(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/kluchnik.internal.v1.Users") ||
                context.Request.Path.StartsWithSegments("/kluchnik.internal.v1.Facilities") ||
                context.Request.Path.StartsWithSegments("/kluchnik.internal.v1.Subscriptions") ||
                context.Request.Path.StartsWithSegments("/kluchnik.internal.v1.Chats"))
            {
                var access = context.RequestServices.GetRequiredService<InternalAccess>();
                if (!access.IsInternal(context))
                {
                    context.Response.StatusCode = 403;
                    return;
                }
            }

            try { await next(context); }
            catch (RpcException) when (!context.Response.HasStarted && context.Connection.LocalPort != 8081)
            {
                await Results.Problem(statusCode: 503, title: "Зависимый сервис временно недоступен.").ExecuteAsync(context);
            }
        });
        app.UseCommonApi();
        app.UseSwagger();
    }
}

internal sealed class InternalAccess(IConfiguration configuration) : IDisposable
{
    private readonly string key = ApiSetup.Required(configuration, "Internal:Key");
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, GrpcChannel> channels = new();
    public Users.UsersClient Users => new(Channel("Users"));
    public Facilities.FacilitiesClient Facilities => new(Channel("Facilities"));
    public Subscriptions.SubscriptionsClient Subscriptions => new(Channel("Subscriptions"));
    public Chats.ChatsClient Chats => new(Channel("Chats"));

    private GrpcChannel Channel(string domain) => channels.GetOrAdd(domain, name =>
        GrpcChannel.ForAddress(ApiSetup.Required(configuration, $"Internal:{name}")));

    public CallOptions Options(CancellationToken cancellationToken) =>
        new(new Metadata { { "x-internal-key", key } }, DateTime.UtcNow.AddSeconds(3), cancellationToken);

    public bool IsInternal(HttpContext context) => context.Connection.LocalPort == 8081 &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(key),
            Encoding.UTF8.GetBytes(context.Request.Headers["x-internal-key"].ToString()));

    public void Dispose()
    {
        foreach (var channel in channels.Values)
            channel.Dispose();
    }
}




