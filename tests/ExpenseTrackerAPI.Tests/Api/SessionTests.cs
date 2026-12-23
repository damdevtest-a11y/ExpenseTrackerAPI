using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Tests.Support;
using ExpenseTrackerAPI.Utilities;
using Microsoft.IdentityModel.Tokens;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class SessionTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private ApiClient Anonymous => new(factory.CreateClient());

    private Task<Reply<AuthResponse>> RefreshAsync(string token) =>
        Anonymous.PostAsync<AuthResponse>("auth/refresh", new RefreshRequest { RefreshToken = token });

    private static async Task ExpectSessionEnded(ApiClient client) =>
        Assert.Equal(AuthService.SessionEnded, (await client.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized).Body.Message);

    [Fact]
    public async Task Refresh_gives_working_new_tokens()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var fresh = (await RefreshAsync(user.Session.RefreshToken)).Expect(HttpStatusCode.OK).Data;

        Assert.NotEqual(user.Session.RefreshToken, fresh.RefreshToken);
        (await user.With(fresh.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        (await RefreshAsync(fresh.RefreshToken)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refreshes_racing_with_one_token_swap_it_once()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var replies = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => RefreshAsync(user.Session.RefreshToken)));

        var winner = Assert.Single(replies, r => r.Status == HttpStatusCode.OK);
        Assert.Equal(4, replies.Count(r => r.Status == HttpStatusCode.Conflict));
        (await RefreshAsync(winner.Data.RefreshToken)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_old_refresh_token_used_again_later_ends_the_session()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var fresh = (await RefreshAsync(user.Session.RefreshToken)).Data;
        var earlier = DateTime.UtcNow.AddMinutes(-1);
        await factory.SqlAsync($"UPDATE UserSessions SET RotatedAt = {earlier} WHERE UserId = {user.UserId}");

        (await RefreshAsync(user.Session.RefreshToken)).Expect(HttpStatusCode.Unauthorized);

        (await RefreshAsync(fresh.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
        await ExpectSessionEnded(user.With(fresh.AccessToken));
    }

    [Fact]
    public async Task An_expired_or_unknown_refresh_token_is_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var past = DateTime.UtcNow.AddMinutes(-1);
        await factory.SqlAsync($"UPDATE UserSessions SET ExpiresAt = {past} WHERE UserId = {user.UserId}");

        (await RefreshAsync(user.Session.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync("no-such-token")).Expect(HttpStatusCode.Unauthorized);
        (await RefreshAsync("")).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_with_the_access_token_stops_both_tokens_at_once()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PostAsync<bool>("auth/logout", null)).Expect(HttpStatusCode.OK);

        await ExpectSessionEnded(user);
        (await RefreshAsync(user.Session.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Logout_with_only_the_refresh_token_works_and_can_be_repeated()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var body = new LogoutRequest { RefreshToken = user.Session.RefreshToken };
        (await Anonymous.PostAsync<bool>("auth/logout", body)).Expect(HttpStatusCode.OK);
        (await Anonymous.PostAsync<bool>("auth/logout", body)).Expect(HttpStatusCode.OK);
        await ExpectSessionEnded(user);
    }

    [Fact]
    public async Task Logout_with_no_token_at_all_is_a_bad_request() =>
        (await Anonymous.PostAsync<bool>("auth/logout", new LogoutRequest())).Expect(HttpStatusCode.BadRequest);

    [Fact]
    public async Task Logout_racing_a_refresh_always_ends_the_session()
    {
        for (var i = 0; i < 10; i++)
        {
            var user = await ApiClient.RegisterAsync(factory);
            var refresh = RefreshAsync(user.Session.RefreshToken);
            var logout = user.PostAsync<bool>("auth/logout", null);
            await Task.WhenAll(refresh, logout);

            (await logout).Expect(HttpStatusCode.OK);
            Assert.Contains((await refresh).Status, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
            await ExpectSessionEnded(user);
        }
    }

    [Fact]
    public async Task Logging_out_one_device_leaves_the_other_signed_in()
    {
        var phone = await ApiClient.RegisterAsync(factory);
        var tablet = (await Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = phone.Email, Password = ApiClient.Password })).Data;

        await phone.PostAsync<bool>("auth/logout", null);

        (await phone.With(tablet.AccessToken).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Changing_the_password_ends_every_session()
    {
        const string newPassword = "Brand-new-2";
        var phone = await ApiClient.RegisterAsync(factory);
        var tablet = (await Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = phone.Email, Password = ApiClient.Password })).Data;

        (await phone.PostAsync<bool>("auth/change-password", new ChangePasswordRequest { CurrentPassword = ApiClient.Password, NewPassword = newPassword }))
            .Expect(HttpStatusCode.OK);

        await ExpectSessionEnded(phone);
        await ExpectSessionEnded(phone.With(tablet.AccessToken));
        (await RefreshAsync(tablet.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
        (await Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = phone.Email, Password = ApiClient.Password })).Expect(HttpStatusCode.Unauthorized);
        (await Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = phone.Email, Password = newPassword })).Expect(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Wrong-pass-1", "Brand-new-2")]
    [InlineData(ApiClient.Password, "weak")]
    [InlineData(ApiClient.Password, ApiClient.Password)]
    public async Task A_refused_password_change_keeps_the_session(string current, string next)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PostAsync<bool>("auth/change-password", new ChangePasswordRequest { CurrentPassword = current, NewPassword = next }))
            .Expect(HttpStatusCode.BadRequest);
        (await user.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deactivating_the_workspace_or_user_stops_tokens_refresh_and_login(bool workspace)
    {
        var user = await ApiClient.RegisterAsync(factory);
        await factory.SqlAsync(workspace
            ? (FormattableString)$"UPDATE Workspaces SET IsActive = 0 WHERE Id = {user.WorkspaceId}"
            : $"UPDATE Users SET IsActive = 0 WHERE Id = {user.UserId}");

        await ExpectSessionEnded(user);
        (await RefreshAsync(user.Session.RefreshToken)).Expect(HttpStatusCode.Unauthorized);
        var login = await Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = user.Email, Password = ApiClient.Password });
        Assert.Equal(AuthService.Deactivated, login.Expect(HttpStatusCode.Unauthorized).Body.Message);
    }

    [Fact]
    public async Task An_expired_access_token_says_so_in_a_header()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var expired = Resign(user.Session.AccessToken, DateTime.UtcNow.AddSeconds(-5));
        var reply = (await user.With(expired).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        Assert.Equal("true", Assert.Single(reply.Headers.GetValues("Token-Expired")));
    }

    [Fact]
    public async Task A_token_naming_another_workspace_is_refused()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        var expires = DateTime.UtcNow.AddMinutes(10);

        // Re-signing alone works, so the refusal below is down to the workspace claim.
        (await bob.With(Resign(bob.Session.AccessToken, expires)).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.OK);
        await ExpectSessionEnded(bob.With(Resign(bob.Session.AccessToken, expires, alice.WorkspaceId)));
    }

    [Fact]
    public async Task A_token_signed_with_another_key_is_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var forged = Resign(user.Session.AccessToken, DateTime.UtcNow.AddMinutes(10), secret: new string('x', 48));
        (await user.With(forged).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
    }

    // The same claims in a new token, optionally with another workspace or signing key.
    private static string Resign(string token, DateTime expires, Guid? workspaceId = null, string secret = ApiFactory.JwtSecret)
    {
        var original = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var claims = original.Claims
            .Where(c => c.Type is not ("exp" or "nbf" or "iss" or "aud"))
            .Select(c => c.Type == TokenClaims.WorkspaceId && workspaceId != null ? new Claim(c.Type, workspaceId.Value.ToString()) : c);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            original.Issuer, original.Audiences.Single(), claims, expires.AddHours(-1), expires,
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }
}
