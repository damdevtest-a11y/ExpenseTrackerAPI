using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ExpenseTrackerAPI.Api.Middleware;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class PipelineTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private ApiClient Anonymous => new(factory.CreateClient());

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("""{ "email": 5 }""")]
    public async Task A_malformed_body_gets_a_plain_400(string body)
    {
        var reply = (await Anonymous.SendContentAsync<object>(HttpMethod.Post, "auth/login", Json(body))).Expect(HttpStatusCode.BadRequest);
        Assert.DoesNotContain("System.", reply.Body.Message);
        Assert.DoesNotContain("LineNumber", reply.Body.Message);
    }

    [Fact]
    public async Task A_body_over_1_MB_gets_a_413()
    {
        var body = $$"""{ "email": "{{new string('a', 1024 * 1024)}}" }""";
        (await Anonymous.SendContentAsync<object>(HttpMethod.Post, "auth/login", Json(body))).Expect(HttpStatusCode.RequestEntityTooLarge);
    }

    [Fact]
    public async Task Framework_errors_use_the_standard_shape()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.GetAsync<object>("no-such-route")).Expect(HttpStatusCode.NotFound);
        (await user.DeleteAsync<object>("auth/login")).Expect(HttpStatusCode.MethodNotAllowed);
        (await user.SendContentAsync<object>(HttpMethod.Post, "auth/login", new StringContent("hi", Encoding.UTF8, "text/plain")))
            .Expect(HttpStatusCode.UnsupportedMediaType);
    }

    [Fact]
    public async Task An_exception_never_reaches_the_client()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new ErrorHandlingMiddleware(
            _ => throw new InvalidOperationException("secret detail"), NullLogger<ErrorHandlingMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        var text = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Equal(500, context.Response.StatusCode);
        Assert.DoesNotContain("secret detail", text);
        Assert.Contains(ErrorHandlingMiddleware.UnexpectedError, text);
    }

    [Fact]
    public async Task Swagger_lists_the_versioned_routes()
    {
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json"));
        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/v1/auth/register", paths);
        Assert.All(paths, p => Assert.StartsWith("/api/v1/", p));
    }

    [Fact]
    public void Contracts_depends_on_nothing()
    {
        var references = typeof(ApiResponse<>).Assembly.GetReferencedAssemblies();
        Assert.All(references, r => Assert.StartsWith("System.", r.Name));

        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "ExpenseTrackerAPI.slnx")))
            folder = folder.Parent;
        var project = XDocument.Load(Path.Combine(folder!.FullName, "src", "ExpenseTrackerAPI.Contracts", "ExpenseTrackerAPI.Contracts.csproj"));
        Assert.DoesNotContain(project.Descendants(), e => e.Name.LocalName is "PackageReference" or "ProjectReference");
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    public void Outside_Development_a_missing_or_short_secret_stops_startup(string secret)
    {
        using var production = new StartupFactory(secret);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => production.CreateClient());
        Assert.Contains("Jwt:SecretKey", error.Message);
    }

    [Theory]
    [InlineData("Log", "app@example.com", "https://hub.example.com/send")]
    [InlineData("Smtp", "app@example.com", "https://hub.example.com/send")]
    [InlineData("NotificationHub", "", "https://hub.example.com/send")]
    [InlineData("NotificationHub", "app@example.com", "")]
    [InlineData("NotificationHub", "app@example.com", "http://hub.example.com/send")]
    public void Outside_Development_startup_needs_a_working_email_setup(string provider, string fromEmail, string hubUrl)
    {
        using var production = new StartupFactory(ApiFactory.JwtSecret, provider, fromEmail, hubUrl);
        var error = Assert.ThrowsAny<InvalidOperationException>(() => production.CreateClient());
        Assert.Contains("Email", error.Message);
    }

    [Theory]
    [InlineData("Log", "app@example.com")]
    [InlineData("NotificationHub", "")]
    [InlineData("NotificationHub", "app@example.com", "")]
    public void Development_needs_a_working_email_setup_too(string provider, string fromEmail, string? hubUrl = null)
    {
        using var development = new StartupFactory(ApiFactory.JwtSecret, provider, fromEmail, hubUrl, "Development");
        var error = Assert.ThrowsAny<InvalidOperationException>(() => development.CreateClient());
        Assert.Contains("Email", error.Message);
    }

    [Fact]
    public void Outside_Development_the_app_starts_with_the_default_provider_once_a_sender_and_hub_address_are_set()
    {
        using var production = new StartupFactory(ApiFactory.JwtSecret);
        using var client = production.CreateClient();
    }

    // Null leaves the value from appsettings.json, or for the hub address the one in ApiFactory.
    private sealed class StartupFactory(string secret, string? provider = null, string fromEmail = "app@example.com", string? hubUrl = null, string environment = "Production") : ApiFactory
    {
        protected override string EnvironmentName => environment;
        protected override IReadOnlyDictionary<string, string> ExtraSettings
        {
            get
            {
                var settings = new Dictionary<string, string> { ["Jwt:SecretKey"] = secret, ["Email:FromEmail"] = fromEmail };
                if (provider != null)
                    settings["Email:Provider"] = provider;
                if (hubUrl != null)
                    settings["Email:HubUrl"] = hubUrl;
                return settings;
            }
        }
    }
}
