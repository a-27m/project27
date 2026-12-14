using Project27.Server;
using Project27.Server.Auth;
using Project27.Server.Storage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(
        new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase)));
builder.Services.AddProject27Auth(builder.Configuration, builder.Environment);
builder.Services.AddSingleton(ServerStoreFactory.Create(builder.Configuration));
builder.Services.AddSingleton(new LockingOptions(
    TimeSpan.FromMinutes(builder.Configuration.GetValue("Locking:StaleAfterMinutes", 30))));
builder.Services.AddSingleton<ProjectEventBroker>();
builder.Services.AddProblemDetails();
// ASP.NET Core 11 defaults to OpenAPI 3.2; keep emitting 3.1 as on .NET 10 until consumers are checked.
builder.Services.AddOpenApi(options => options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapGet("/healthz", () => Results.Ok()).AllowAnonymous();
app.MapGet("/api/version", () => Results.Ok(new { imageTag = app.Configuration["IMAGE_TAG"] ?? "dev" })).AllowAnonymous();
app.MapGet("/api/auth/config", () => Results.Ok(new
{
    devAuth = app.Configuration.GetValue<bool>("Auth:DevAuth"),
    authority = app.Configuration["Auth:Authority"],
    clientId = app.Configuration["Auth:ClientId"],
    scopes = app.Configuration["Auth:Scopes"] ?? "openid profile offline_access",
})).AllowAnonymous();

app.MapProjectApi();

await app.Services.GetRequiredService<IServerStore>().Initialize(CancellationToken.None).ConfigureAwait(false);
await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed for WebApplicationFactory-based integration tests.</summary>
public partial class Program;
