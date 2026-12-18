var builder = WebApplication.CreateBuilder(args);
builder.AddCommonApi("/hubs/chat");
builder.AddDomainService<ChatDb>();
builder.Services.AddSignalR();
builder.Services.AddSingleton(new GridStorage(builder.Configuration, "kluchnik_chat"));
builder.Services.AddHostedService<CleanupWorker<ChatDb>>();
builder.Services.AddScoped<IDomainEventHandler, ChatEventHandler>();
builder.Services.AddHostedService(provider => new InboxWorker<ChatDb>(provider.GetRequiredService<IServiceScopeFactory>(),
    provider.GetRequiredService<RabbitTopology>(), "chat", provider.GetRequiredService<ILogger<InboxWorker<ChatDb>>>()));
builder.Services.AddScoped<ChatAccess>();
var app = builder.Build();
app.UseDomainService();
app.MapHub<ChatHub>("/hubs/chat", options => options.CloseOnAuthenticationExpiration = true).RequireAuthorization();
ChatApi.Map(app);
app.MapGrpcService<ChatRpc>();
await app.MigrateAsync<ChatDb>();
app.Run();

