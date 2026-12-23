using System.Net;
using System.Net.Http.Headers;
using ExpenseTrackerAPI.Api.Controllers;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ExpenseTrackerAPI.Tests.Api;

// Cookies are sent and read by hand, so each test decides which one goes along.
public sealed class WebAuthTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private ApiClient Anonymous => new(factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false }));

    private Task<Reply<T>> SendAsync<T>(string action, object? body = null, string? cookie = null, string? accessToken = null)
    {
        var headers = new List<(string, string)> { (RequireWebClientHeaderAttribute.HeaderName, "1") };
        if (cookie != null)
            headers.Add(("Cookie", $"{WebAuthController.CookieName}={cookie}"));
        return Anonymous.With(accessToken).SendAsync<T>(HttpMethod.Post, "auth/web/" + action, body, [.. headers]);
    }

    private Task<Reply<AuthResponse>> LogInAsync(string email, string password = ApiClient.Password, string? cookie = null) =>
        SendAsync<AuthResponse>("login", new LoginRequest { Email = email, Password = password }, cookie);

    private Task<Reply<AuthResponse>> RefreshAsync(string? cookie) => SendAsync<AuthResponse>("refresh", cookie: cookie);

    private static string SetCookie(HttpResponseHeaders headers) => Assert.Single(headers.GetValues("Set-Cookie"));

    private static string Token<T>(Reply<T> reply) => Uri.UnescapeDataString(SetCookie(reply.Headers).Split(';')[0].Split('=', 2)[1]);

    private static void ExpectSafeCookie(Reply<AuthResponse> reply)
    {
        var parts = SetCookie(reply.Headers).Split(';', StringSplitOptions.TrimEntries).Select(p => p.ToLowerInvariant()).ToList();
        Assert.Contains("httponly", parts);
        Assert.Contains("secure", parts);
        Assert.Contains("samesite=strict", parts);
        Assert.Contains("path=/api/v1/auth/web", parts);
        var expires = DateTimeOffset.Parse(parts.Single(p => p.StartsWith("expires=")).Split('=', 2)[1]);
        Assert.Equal(reply.Data.RefreshTokenExpiresAt, expires.UtcDateTime, TimeSpan.FromSeconds(2));

        Assert.NotEmpty(Token(reply));
        Assert.Equal("", reply.Data.RefreshToken);
        Assert.NotEmpty(reply.Data.AccessToken);
    }

    [Fact]
    public async Task Login_puts_the_refresh_token_only_in_a_safe_cookie()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var reply = (await LogInAsync(user.Email)).Expect(HttpStatusCode.OK);

        ExpectSafeCookie(reply);
        (await user.With(reply.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Verifying_the_email_does_the_same()
    {
        var email = ApiClient.NewEmail();
        (await Anonymous.PostAsync<bool>("auth/register", new RegisterRequest { Email = email, Password = ApiClient.Password, FullName = "Web User" }))
            .Expect(HttpStatusCode.Created);
        var code = await factory.Emails.CodeAsync(email, 1, EmailTemplates.VerifyEmailSubject);

        ExpectSafeCookie((await SendAsync<AuthResponse>("verify-email", new VerifyEmailRequest { Email = email, Code = code })).Expect(HttpStatusCode.OK));
    }

    [Fact]
    public async Task A_refused_login_sets_no_cookie_and_an_unverified_email_gets_403()
    {
        var user = await ApiClient.RegisterAsync(factory);
        Assert.False((await LogInAsync(user.Email, "Wrong-pass-1")).Expect(HttpStatusCode.Unauthorized).Headers.Contains("Set-Cookie"));

        var email = ApiClient.NewEmail();
        await Anonymous.PostAsync<bool>("auth/register", new RegisterRequest { Email = email, Password = ApiClient.Password, FullName = "Web User" });
        Assert.False((await LogInAsync(email)).Expect(HttpStatusCode.Forbidden).Headers.Contains("Set-Cookie"));
    }

    [Theory]
    [InlineData("login")]
    [InlineData("verify-email")]
    [InlineData("refresh")]
    [InlineData("logout")]
    public async Task Without_the_header_nothing_happens(string action)
    {
        var user = await ApiClient.RegisterAsync(factory);
        var cookie = Token(await LogInAsync(user.Email));

        var reply = await Anonymous.SendAsync<object>(HttpMethod.Post, "auth/web/" + action,
            new LoginRequest { Email = user.Email, Password = ApiClient.Password }, ("Cookie", $"{WebAuthController.CookieName}={cookie}"));

        Assert.Contains(RequireWebClientHeaderAttribute.HeaderName, reply.Expect(HttpStatusCode.BadRequest).Body.Message);
        Assert.False(reply.Headers.Contains("Set-Cookie"));
        // The session is untouched.
        (await RefreshAsync(cookie)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_replaces_the_cookie()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var first = Token(await LogInAsync(user.Email));
        var reply = (await RefreshAsync(first)).Expect(HttpStatusCode.OK);

        ExpectSafeCookie(reply);
        Assert.NotEqual(first, Token(reply));
        (await user.With(reply.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        (await RefreshAsync(Token(reply))).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_replaced_cookie_is_a_conflict_at_first_and_ends_the_session_later()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var first = Token(await LogInAsync(user.Email));
        var second = Token(await RefreshAsync(first));

        var raced = (await RefreshAsync(first)).Expect(HttpStatusCode.Conflict);
        Assert.False(raced.Headers.Contains("Set-Cookie"));

        var earlier = DateTime.UtcNow.AddMinutes(-1);
        await factory.SqlAsync($"UPDATE UserSessions SET RotatedAt = {earlier} WHERE UserId = {user.UserId} AND RotatedAt IS NOT NULL");
        (await RefreshAsync(first)).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(second)).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Refresh_without_a_cookie_is_refused_even_with_a_token_in_the_body()
    {
        var user = await ApiClient.RegisterAsync(factory);
        Assert.Equal(AuthService.SessionEnded, (await RefreshAsync(null)).Expect(HttpStatusCode.Unauthorized).Body.Message);
        (await SendAsync<AuthResponse>("refresh", new RefreshRequest { RefreshToken = user.Session.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_ends_the_session_and_removes_the_cookie()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var login = await LogInAsync(user.Email);
        var cookie = Token(login);

        var reply = (await SendAsync<bool>("logout", cookie: cookie)).Expect(HttpStatusCode.OK);
        var removed = SetCookie(reply.Headers).ToLowerInvariant();
        Assert.StartsWith(WebAuthController.CookieName.ToLowerInvariant() + "=;", removed);
        Assert.Contains("expires=thu, 01 jan 1970", removed);
        // A browser only removes it when the path is the same, and __Secure- needs the flag.
        Assert.Contains("path=/api/v1/auth/web", removed);
        Assert.Contains("secure", removed.Split(';', StringSplitOptions.TrimEntries));

        (await RefreshAsync(cookie)).Expect(HttpStatusCode.Unauthorized);
        (await user.With(login.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        // The user's other session goes on.
        (await user.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        // Again, and with no cookie left.
        (await SendAsync<bool>("logout", cookie: cookie)).Expect(HttpStatusCode.OK);
        (await SendAsync<bool>("logout")).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_with_an_access_token_leaves_another_sessions_cookie_alone()
    {
        var a = await ApiClient.RegisterAsync(factory);
        var b = await ApiClient.RegisterAsync(factory);
        var loginA = await LogInAsync(a.Email);
        var cookieB = Token(await LogInAsync(b.Email));

        var reply = (await SendAsync<bool>("logout", cookie: cookieB, accessToken: loginA.Data.AccessToken)).Expect(HttpStatusCode.OK);

        Assert.False(reply.Headers.Contains("Set-Cookie"));
        (await a.With(loginA.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(Token(loginA))).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(cookieB)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Logout_with_the_access_token_of_the_cookies_session_removes_the_cookie()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var login = await LogInAsync(user.Email);

        var reply = (await SendAsync<bool>("logout", cookie: Token(login), accessToken: login.Data.AccessToken)).Expect(HttpStatusCode.OK);

        Assert.Contains("expires=thu, 01 jan 1970", SetCookie(reply.Headers).ToLowerInvariant());
        (await RefreshAsync(Token(login))).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logging_in_ends_the_session_the_cookie_held()
    {
        var a = await ApiClient.RegisterAsync(factory);
        var b = await ApiClient.RegisterAsync(factory);
        var loginA = await LogInAsync(a.Email);
        var cookieA = Token(loginA);

        // A refused login changes nothing.
        (await LogInAsync(b.Email, "Wrong-pass-1", cookieA)).Expect(HttpStatusCode.Unauthorized);
        (await a.With(loginA.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);

        var loginB = (await LogInAsync(b.Email, cookie: cookieA)).Expect(HttpStatusCode.OK);
        (await a.With(loginA.Data.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(cookieA)).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(Token(loginB))).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Verifying_an_email_ends_the_session_the_cookie_held()
    {
        var a = await ApiClient.RegisterAsync(factory);
        var cookieA = Token(await LogInAsync(a.Email));
        var email = ApiClient.NewEmail();
        (await Anonymous.PostAsync<bool>("auth/register", new RegisterRequest { Email = email, Password = ApiClient.Password, FullName = "Web User" }))
            .Expect(HttpStatusCode.Created);
        var code = await factory.Emails.CodeAsync(email, 1, EmailTemplates.VerifyEmailSubject);

        var reply = (await SendAsync<AuthResponse>("verify-email", new VerifyEmailRequest { Email = email, Code = code }, cookieA)).Expect(HttpStatusCode.OK);

        (await RefreshAsync(cookieA)).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync(Token(reply))).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Changing_the_password_makes_the_cookie_useless()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var cookie = Token(await LogInAsync(user.Email));
        (await user.PostAsync<bool>("auth/change-password", new ChangePasswordRequest { CurrentPassword = ApiClient.Password, NewPassword = "Brand-new-2" }))
            .Expect(HttpStatusCode.OK);
        (await RefreshAsync(cookie)).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_rate_limit_is_shared_with_the_other_auth_calls()
    {
        const string ip = "20.0.1.1";
        for (var i = 0; i < 60; i++)
            await Anonymous.SendAsync<AuthResponse>(HttpMethod.Post, "auth/refresh", new RefreshRequest(), (ApiFactory.ClientIpHeader, ip));

        (await Anonymous.SendAsync<AuthResponse>(HttpMethod.Post, "auth/web/refresh", null,
            (ApiFactory.ClientIpHeader, ip), (RequireWebClientHeaderAttribute.HeaderName, "1"))).Expect(HttpStatusCode.TooManyRequests);
    }
}
