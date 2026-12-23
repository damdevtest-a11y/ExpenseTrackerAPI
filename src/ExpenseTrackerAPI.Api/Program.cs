using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ExpenseTrackerAPI.Api;
using ExpenseTrackerAPI.Api.Extensions;
using ExpenseTrackerAPI.Api.Middleware;
using ExpenseTrackerAPI.Api.Tenancy;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Infrastructure.Data;
using ExpenseTrackerAPI.Infrastructure.Tenancy;
using ExpenseTrackerAPI.Service.Account;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Budgets;
using ExpenseTrackerAPI.Service.Categories;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Service.Expenses;
using ExpenseTrackerAPI.Service.Export;
using ExpenseTrackerAPI.Service.Incomes;
using ExpenseTrackerAPI.Service.Receipts;
using ExpenseTrackerAPI.Service.Reminders;
using ExpenseTrackerAPI.Service.Reports;
using ExpenseTrackerAPI.Utilities;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

// JSON bodies are capped at 1 MB; receipt uploads raise the limit on their own action.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = RequestLimits.DefaultBodyBytes);

builder.Services
    .AddControllers(options =>
    {
        // Services validate input and return plain messages; MVC doesn't add its own "required" errors.
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
        options.ModelBinderProviders.Insert(0, new StrictDateBinder());
    })
    .AddJsonOptions(options =>
        // Enums travel as strings ("Cash"); numbers are refused, so values can be added later safely.
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)))
    .ConfigureApiBehaviorOptions(options =>
    {
        // Bare status codes (415 and the like) get the usual shape from UseStatusCodePages below.
        options.SuppressMapClientErrors = true;
        options.InvalidModelStateResponseFactory = context =>
            new BadRequestObjectResult(ApiResults.DescribeInvalidRequest(context.ModelState));
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSingleton(TimeProvider.System);

// Multi-tenancy: the workspace comes from the caller's access token, once per request.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentTenantService, CurrentTenantService>();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not configured.");
builder.Services.AddDbContext<ExpenseDbContext>(options => options.UseSqlServer(connectionString));

// JWT: a missing or short secret stops startup outside Development. In Development a random
// one is used if none is set (tokens then don't survive a restart).
var jwtSecret = builder.Configuration[$"{JwtSettings.SectionName}:SecretKey"];
if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret.Length < JwtSettings.MinimumSecretLength)
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException($"Jwt:SecretKey must be set to at least {JwtSettings.MinimumSecretLength} characters (user-secrets or the Jwt__SecretKey environment variable).");

    builder.Configuration[$"{JwtSettings.SectionName}:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}

builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection(JwtSettings.SectionName));
builder.Services.Configure<AccountSettings>(builder.Configuration.GetSection(AccountSettings.SectionName));
var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()!;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Claims keep their own names ("sub", "workspace_id") instead of being renamed.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtSettings.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey)),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            NameClaimType = TokenClaims.Name,
            // Expired means expired: clients refresh rather than ride a grace period.
            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            // Accepts "Bearer <token>", a bare token, and "Bearer Bearer <token>".
            OnMessageReceived = context =>
            {
                var header = context.Request.Headers.Authorization.ToString().Trim();
                while (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                    header = header["Bearer ".Length..].TrimStart();

                if (header.Length > 0 && !header.Contains(' ') && header.Count(c => c == '.') == 2)
                    context.Token = header;

                return Task.CompletedTask;
            },

            // Tells the client to use its refresh token rather than ask the user to log in.
            OnAuthenticationFailed = context =>
            {
                if (context.Exception is SecurityTokenExpiredException)
                    context.Response.Headers["Token-Expired"] = "true";

                return Task.CompletedTask;
            },

            // A 401 that says why, in the API's usual shape.
            OnChallenge = async context =>
            {
                context.HandleResponse();

                var failure = context.AuthenticateFailure;
                var message = failure switch
                {
                    null => "No access token was sent. Add the header 'Authorization: Bearer <token>'.",
                    SecurityTokenExpiredException => "The access token has expired. Refresh it with POST /api/v1/auth/refresh.",
                    _ when failure.Message.Contains("no longer valid") => AuthService.SessionEnded,
                    _ => "The access token is not valid."
                };

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await context.Response.WriteAsJsonAsync(new ApiResponse<object> { Success = false, Message = message });
            },

            // A token works only while its session is open, its user is active with an unchanged
            // SecurityStamp, its workspace is active, and the user still belongs to the workspace
            // named in the token. Logout, password changes and deactivation take effect at once.
            OnTokenValidated = async context =>
            {
                var principal = context.Principal!;
                if (!Guid.TryParse(principal.FindFirst(TokenClaims.Subject)?.Value, out var userId)
                    || !Guid.TryParse(principal.FindFirst(TokenClaims.WorkspaceId)?.Value, out var workspaceId)
                    || !Guid.TryParse(principal.FindFirst(TokenClaims.SessionId)?.Value, out var sessionId)
                    || principal.FindFirst(TokenClaims.SecurityStamp)?.Value is not { } stamp)
                {
                    context.Fail("Token is missing required claims.");
                    return;
                }

                // A separate scope: this request's own tenant service must not read the user yet.
                using var scope = context.HttpContext.RequestServices.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
                var valid = await db.UserSessions.AsNoTracking().AnyAsync(s =>
                    s.Id == sessionId
                    && s.UserId == userId
                    && s.RevokedAt == null
                    && s.User!.IsActive
                    && s.User.SecurityStamp == stamp
                    && s.User.WorkspaceId == workspaceId
                    && db.Workspaces.Any(w => w.Id == workspaceId && w.IsActive));

                if (!valid)
                    context.Fail("Token is no longer valid.");
            }
        };
    });

// Every endpoint needs a signed-in user unless it says [AllowAnonymous]: fails closed.
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

builder.Services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();

// Rate limits for the anonymous auth endpoints, per client IP. Loose on purpose: many phones on
// mobile networks share one public IP. Brute force is stopped per account instead.
var rateLimits = builder.Configuration.GetSection(RateLimitSettings.SectionName).Get<RateLimitSettings>() ?? new RateLimitSettings();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();

        await context.HttpContext.Response.WriteAsJsonAsync(
            new ApiResponse<object> { Success = false, Message = "Too many requests. Try again shortly." }, cancellationToken);
    };
    options.AddPolicy(RateLimitPolicies.Auth, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = rateLimits.AuthPerMinute, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy(RateLimitPolicies.EmailCodes, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = rateLimits.EmailCodesPer15Minutes, Window = TimeSpan.FromMinutes(15) }));
});

// Behind a reverse proxy: the client's real IP from X-Forwarded-For, trusted only from the
// configured proxy addresses. Off when none are configured.
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>();
var knownNetworks = builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? Array.Empty<string>();
var useForwardedHeaders = knownProxies.Length + knownNetworks.Length > 0;
if (useForwardedHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in knownProxies)
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        foreach (var network in knownNetworks)
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    });
}

builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Expense Tracker API",
        Version = "v1",
        Description = "Daily expense tracking with budgets and reports. Every route is under /api/v1."
    });

    var xmlFile = Path.Combine(AppContext.BaseDirectory, "ExpenseTrackerAPI.Api.xml");
    if (File.Exists(xmlFile))
        c.IncludeXmlComments(xmlFile);

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Paste the accessToken from register, login or refresh."
    });

    // The reference must be given the document, or Swagger UI never sends the header.
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        { new OpenApiSecuritySchemeReference("Bearer", document), new List<string>() }
    });
});

builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IAccountService, AccountService>();
builder.Services.AddScoped<IWorkspaceClock, WorkspaceClock>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<IExpenseService, ExpenseService>();
builder.Services.AddScoped<IBudgetService, BudgetService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddScoped<IIncomeService, IncomeService>();
builder.Services.AddScoped<IReceiptService, ReceiptService>();
builder.Services.AddScoped<IExportService, ExportService>();

// Email (EmailTemplates lists them). Needed in Development too: reset codes are only ever emailed, never logged.
var emailSettings = builder.Configuration.GetSection(EmailSettings.SectionName).Get<EmailSettings>() ?? new EmailSettings();
builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection(EmailSettings.SectionName));
if (emailSettings.Provider == EmailSettings.NotificationHub && emailSettings.FromEmail.Length > 0
    && Uri.TryCreate(emailSettings.HubUrl, UriKind.Absolute, out var hubUrl) && hubUrl.Scheme == Uri.UriSchemeHttps)
{
    // No redirects: a page the hub redirected to could answer 200 without anything being sent.
    builder.Services.AddSingleton(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        Timeout = TimeSpan.FromSeconds(30)
    });
    builder.Services.AddSingleton<IEmailSender, NotificationHubEmailSender>();
}
else if (emailSettings.Provider == EmailSettings.Smtp && emailSettings.Host.Length > 0 && emailSettings.FromEmail.Length > 0)
    builder.Services.AddSingleton<IEmailSender, SmtpEmailSender>();
else
    throw new InvalidOperationException("Email isn't set up: set Email:FromEmail, and Email:Provider to NotificationHub with an https Email:HubUrl or to Smtp with Email:Host.");
builder.Services.AddSingleton<EmailQueue>();
builder.Services.AddHostedService<EmailWorker>();
builder.Services.AddSingleton<AccountEraser>();
builder.Services.AddHostedService<ErasureWorker>();
builder.Services.AddSingleton<ReminderService>();
if (builder.Configuration.GetValue("Reminders:Enabled", true))
    builder.Services.AddHostedService<ReminderWorker>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    scope.ServiceProvider.GetRequiredService<ExpenseDbContext>().Database.Migrate();
}

if (useForwardedHeaders)
    app.UseForwardedHeaders();

app.UseMiddleware<ErrorHandlingMiddleware>();
app.UseStatusCodePages(context => ApiResults.WriteStatusAsync(context.HttpContext));
app.UseMiddleware<RequestSizeGuard>();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Expense Tracker API v1");
    c.RoutePrefix = string.Empty;
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

app.Run();

// Lets the integration tests start the app with WebApplicationFactory<Program>.
public partial class Program;
