using System.Net;
using System.Security.Cryptography;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Service.Email;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ExpenseTrackerAPI.Tests.Support;

// The real API (Program.cs and all) on a throwaway LocalDB database, created by the app's own
// migrations and dropped afterwards.
public class ApiFactory : WebApplicationFactory<Program>
{
    // Requests carrying this header come from that IP; all others each get a random one, so
    // the per-IP rate limits don't get in the way.
    public const string ClientIpHeader = "X-Test-Client-Ip";
    public const string JwtSecret = "tests-only-secret-0123456789-0123456789-0123456789";

    private const string SqlServer = @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true;Connect Timeout=60";

    public CapturedEmails Emails { get; } = new();
    public string DatabaseName { get; } = $"ExpenseTracker_Tests_{Guid.NewGuid():N}";
    public string ConnectionString => $"{SqlServer};Database={DatabaseName}";

    protected virtual string EnvironmentName => "Development";
    protected virtual IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
        builder.UseSetting("Jwt:SecretKey", JwtSecret);
        // Required at startup, but nothing is sent: CapturedEmails replaces the sender below.
        builder.UseSetting("Email:FromEmail", "app@example.com");
        builder.UseSetting("Email:HubUrl", "https://hub.example.com/send");
        // Tests run them at a time they choose, not when it happens to be 8 pm.
        builder.UseSetting("Reminders:Enabled", "false");
        foreach (var (key, value) in ExtraSettings)
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IStartupFilter, TestClientIp>();
            services.AddSingleton<IEmailSender>(Emails);
        });
    }

    // A context acting for one workspace (or none), outside any request.
    public ExpenseDbContext NewDb(Guid? workspaceId = null, Guid? userId = null)
    {
        _ = Services; // starts the app, which creates the database
        var options = new DbContextOptionsBuilder<ExpenseDbContext>().UseSqlServer(ConnectionString).Options;
        return new ExpenseDbContext(options, new FakeTenant(workspaceId, userId));
    }

    // Direct SQL, to move times back or deactivate something as an administrator would.
    public async Task SqlAsync(FormattableString sql)
    {
        await using var db = NewDb();
        Assert.True(await db.Database.ExecuteSqlAsync(sql) > 0, "The test's SQL changed no rows.");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        using (var pooled = new SqlConnection(ConnectionString))
            SqlConnection.ClearPool(pooled);

        using var connection = new SqlConnection(SqlServer + ";Database=master");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"IF DB_ID('{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END";
        command.ExecuteNonQuery();
    }

    private sealed class TestClientIp : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.TryParse(context.Request.Headers[ClientIpHeader], out var ip)
                    ? ip
                    : new IPAddress(RandomNumberGenerator.GetBytes(16));
                return nextMiddleware();
            });
            next(app);
        };
    }
}
