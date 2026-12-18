var builder = WebApplication.CreateBuilder(args);
builder.AddCommonApi();
builder.AddDomainService<SubscriptionDb>();
builder.Services.AddScoped<SubscriptionAccess>();
builder.Services.AddHostedService<ExpiryWorker>();
var app = builder.Build();
app.UseDomainService();
app.MapGrpcService<SubscriptionRpc>();
SubscriptionApi.Map(app);
await app.MigrateAsync<SubscriptionDb>();
app.Run();

