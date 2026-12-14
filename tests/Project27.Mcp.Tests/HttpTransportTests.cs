using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using Xunit;

namespace Project27.Mcp.Tests;

/// <summary>
/// Drives the real HTTP host with a real MCP client: what one tool call establishes must still
/// be there for the next one, which only holds if the transport is stateful and the request's DI
/// scope leaves the session's host alone.
/// </summary>
public sealed class HttpTransportTests
{
    [Fact]
    public async Task A_project_stays_open_and_locked_across_calls_in_one_session()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var requests = new ConcurrentQueue<string>();
        await using var backend = BuildBackend(requests);
        await backend.StartAsync(cancellationToken);

        // Program.cs picks its transport before the host exists, so only the environment reaches it.
        var environment = new Dictionary<string, string>
        {
            ["P27_MCP_TRANSPORT"] = "http",
            ["P27_SERVER"] = backend.Urls.First(),
            ["Auth__Authority"] = "https://issuer.invalid",
        };
        foreach (var (name, value) in environment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    options => options.Events = new JwtBearerEvents { OnMessageReceived = Authenticate })));

            using var http = factory.CreateClient();
            http.DefaultRequestHeaders.Add("Authorization", "Bearer test-token");
            await using var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = http.BaseAddress!, TransportMode = HttpTransportMode.StreamableHttp },
                http,
                ownsHttpClient: false);
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);

            Assert.NotNull(client.SessionId);
            var created = await client.CallToolAsync(
                "create_project", new Dictionary<string, object?> { ["name"] = "Alpha" }, cancellationToken: cancellationToken);
            Assert.NotEqual(true, created.IsError);
            var read = await client.CallToolAsync("get_project", cancellationToken: cancellationToken);
            Assert.NotEqual(true, read.IsError);
            Assert.DoesNotContain(requests, request => request.StartsWith("DELETE", StringComparison.Ordinal));
        }
        finally
        {
            foreach (var name in environment.Keys)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    private static Task Authenticate(MessageReceivedContext context)
    {
        context.Principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test"));
        context.Success();
        return Task.CompletedTask;
    }

    /// <summary>Just enough of Project27.Server's API to create, check out and read one project.</summary>
    private static WebApplication BuildBackend(ConcurrentQueue<string> requests)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");

        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        app.Use((context, next) =>
        {
            requests.Enqueue($"{context.Request.Method} {context.Request.Path}");
            return next(context);
        });
        app.MapPost("/api/projects", () => Results.Ok(new { id, name = "Alpha" }));
        app.MapPost("/api/projects/{project:guid}/checkout", () => Results.Ok(new
        {
            version = 1,
            @lock = new { userId = "alice", acquiredAt = now, refreshedAt = now, stale = false },
        }));
        app.MapGet("/api/projects/{project:guid}/schedule", () => Results.Ok(new { version = 1, project = new { id, name = "Alpha" } }));
        app.MapDelete("/api/projects/{project:guid}/lock", () => Results.NoContent());
        return app;
    }
}
