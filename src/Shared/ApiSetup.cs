using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;


using Serilog;
internal static class ApiSetup
{
    internal const string Issuer = "Kluchnik.UserService";
    internal const string Audience = "Kluchnik";

    public static void AddCommonApi(this WebApplicationBuilder builder, string? hub = null)
    {
        builder.Services.AddSerilog(log => log.MinimumLevel.Information().MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning).MinimumLevel.Override("Yarp", Serilog.Events.LogEventLevel.Warning).MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning).WriteTo.Console());
        builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
            context.ProblemDetails.Extensions.TryAdd("code", $"http_{context.ProblemDetails.Status}");
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
        builder.Services.AddHealthChecks();
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Logging.AddFilter("Yarp.ReverseProxy", LogLevel.Warning);
        var key = Required(builder.Configuration, "Auth:PublicKey");
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
        var publicKey = new RsaSecurityKey(rsa.ExportParameters(false));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = Issuer,
                ValidAudience = Audience,
                IssuerSigningKey = publicKey,
                ValidateIssuerSigningKey = true,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromSeconds(15),
                NameClaimType = "sub",
                RoleClaimType = "role"
            };
            options.Events.OnMessageReceived = context =>
            {
                var path = context.Request.Path;
                var permitted = hub == "*" ? path == "/hubs/chat" || path == "/hubs/notifications" : hub != null && path == hub;
                if (permitted && context.Request.Query.TryGetValue("access_token", out var token))
                    context.Token = token;
                return Task.CompletedTask;
            };
        });
        builder.Services.AddAuthorizationBuilder().AddPolicy("Landlord", policy => policy.RequireRole("Landlord"))
            .AddPolicy("Tenant", policy => policy.RequireRole("Tenant"));
    }

    public static void UseCommonApi(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.Use(async (context, next) =>
        {
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await next(context);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthChecks("/health").AllowAnonymous();
    }

    public static Guid UserId(this HttpContext context) => Guid.Parse(context.User.FindFirst("sub")!.Value);

    public static string Required(IConfiguration configuration, string name) =>
        configuration[name] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Missing configuration: {name}");
}



