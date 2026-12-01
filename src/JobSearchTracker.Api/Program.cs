using JobSearchTracker.Api.Data;
using JobSearchTracker.Api.Health;
using JobSearchTracker.Api.Management;
using JobSearchTracker.Api.Sources;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// The connection string (including the password) comes from environment
// variables or user secrets. It is never committed. See docs/development.md.
// It is read lazily so configuration overrides (e.g. in tests) are honoured.
builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("Default")
        ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
    options.UseNpgsql(connectionString);
});
builder.Services.AddScoped<IDatabaseProbe, EfDatabaseProbe>();

// Phase 2 source contract (S2.2). Greenhouse (S2.4) is the first real adapter; S2.5 and S2.6 add their ISourceAdapter registrations here.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient(GreenhouseSourceAdapter.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("JobSearchTracker/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<GreenhouseSourceAdapter>();
builder.Services.AddSingleton<ISourceAdapter>(services => services.GetRequiredService<GreenhouseSourceAdapter>());
builder.Services.AddSingleton<SourceAdapterRegistry>();
builder.Services.AddScoped(services => new SourceScanService(
    services.GetRequiredService<AppDbContext>(), services.GetRequiredService<TimeProvider>()));

// Errors (including malformed request bodies and unexpected failures) are returned as RFC 7807 problem documents.
builder.Services.AddProblemDetails();
// A malformed request is always a 400 problem document, also in Development (where binding failures would otherwise throw).
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);

var app = builder.Build();

// Explicit, opt-in migration step: `dotnet JobSearchTracker.Api.dll --MigrateOnly=true` applies pending EF Core
// migrations and exits without starting the web server. Normal startup never changes the schema.
// Migrate() is idempotent: with no pending migrations it does nothing, and it never drops data.
if (app.Configuration.GetValue<bool>("MigrateOnly"))
{
    using var scope = app.Services.CreateScope();
    scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
    return;
}

app.UseExceptionHandler();
app.UseStatusCodePages();

var api = app.MapGroup("/api");
api.MapHealthEndpoints();
api.MapCandidateEndpoints();
api.MapEmployerEndpoints();
api.MapCompanyListEndpoints();
api.MapRoleListEndpoints();
api.MapLocationSetEndpoints();
api.MapSearchProfileEndpoints();
api.MapJobEndpoints();
api.MapApplicationEndpoints();

app.Run();

// Exposed so integration tests can use WebApplicationFactory<Program>.
public partial class Program;
