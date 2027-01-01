using FiapX.Identity.Api;
using FiapX.Identity.Api.Auth;
using FiapX.Identity.Application.Users;
using FiapX.Identity.Infrastructure;
using FiapX.Identity.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.IncludeScopes = true;
    options.UseUtcTimestamp = true;
    options.TimestampFormat = "O";
});

builder.Services.AddProblemDetails();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<RegisterUserHandler>();
builder.Services.AddScoped<LoginHandler>();
builder.Services.AddLoginRateLimit(builder.Configuration);
builder.Services.AddObservability(builder.Configuration, defaultServiceName: "identity-service");

var app = builder.Build();

_ = app.Services.GetRequiredService<SigningKeyProvider>();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapWellKnownEndpoints();

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await app.Services.MigrateDatabaseAsync();
}

await app.RunAsync();

/// <summary>Entry point; partial so the integration tests can use WebApplicationFactory.</summary>
public partial class Program;
