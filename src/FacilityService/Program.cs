var builder = WebApplication.CreateBuilder(args);
builder.AddCommonApi();
builder.AddDomainService<FacilityDb>();
builder.Services.AddSingleton<RentalCalendar>();
builder.Services.AddSingleton(new GridStorage(builder.Configuration, "kluchnik_facility"));
builder.Services.AddHostedService<CleanupWorker<FacilityDb>>();
builder.Services.AddHostedService<RentalWorker>();
PdfSharp.Fonts.GlobalFontSettings.FontResolver = new ReportFontResolver();
var app = builder.Build();
app.UseDomainService();
app.MapGrpcService<FacilityRpc>();
FacilityApi.Map(app);
RentalApi.Map(app);
ChargeApi.Map(app);
DocumentApi.Map(app);
RequestApi.Map(app);
OverviewApi.Map(app);
ProposalApi.Map(app);
await app.MigrateAsync<FacilityDb>();
app.Run();



