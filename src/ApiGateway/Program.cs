var builder = WebApplication.CreateBuilder(args);
builder.AddCommonApi("*");
builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
var app = builder.Build();
app.UseCommonApi();
app.UseStaticFiles();
app.MapReverseProxy();
app.MapFallback(context =>
{
    var path = context.Request.Path;
    if (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs") ||
        !File.Exists(Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "index.html")))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    return context.Response.SendFileAsync(Path.Combine(app.Environment.WebRootPath!, "index.html"));
});
app.Run();
