using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Domain.Models;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class PasswordResetTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string NewPassword = "Brand-new-2";

    private ApiClient Anonymous => new(factory.CreateClient());

    private async Task ForgotAsync(string email)
    {
        var reply = await Anonymous.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = email });
        Assert.Equal(AuthService.ResetCodeSent, reply.Expect(HttpStatusCode.OK).Body.Message);
    }

    private Task<Reply<bool>> ResetAsync(string email, string? code, string password = NewPassword) =>
        Anonymous.PostAsync<bool>("auth/reset-password", new ResetPasswordRequest { Email = email, Code = code, NewPassword = password });

    private async Task ExpectRefused(string email, string? code) =>
        Assert.Equal(AuthService.CodeRefused, (await ResetAsync(email, code)).Expect(HttpStatusCode.BadRequest).Body.Message);

    private Task<Reply<AuthResponse>> LoginAsync(string email, string password) =>
        Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = email, Password = password });

    private static string Wrong(string code) => code == "000000" ? "000001" : "000000";

    [Fact]
    public async Task The_code_sets_a_new_password_once_and_ends_old_sessions()
    {
        var user = await ApiClient.RegisterAsync(factory);
        for (var i = 0; i < 5; i++)
            await LoginAsync(user.Email, "Wrong-pass-1");
        await ForgotAsync(user.Email.ToUpperInvariant());
        var code = await factory.Emails.CodeAsync(user.Email);

        (await ResetAsync(user.Email, code)).Expect(HttpStatusCode.OK);

        (await user.GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);
        (await Anonymous.PostAsync<AuthResponse>("auth/refresh", new RefreshRequest { RefreshToken = user.Session.RefreshToken })).Expect(HttpStatusCode.Unauthorized);
        // The lockout is over too.
        (await LoginAsync(user.Email, NewPassword)).Expect(HttpStatusCode.OK);
        (await LoginAsync(user.Email, ApiClient.Password)).Expect(HttpStatusCode.Unauthorized);
        await ExpectRefused(user.Email, code);
    }

    [Fact]
    public async Task Unknown_and_deactivated_emails_get_the_same_answer_and_no_email()
    {
        var unknown = ApiClient.NewEmail();
        var closed = await ApiClient.RegisterAsync(factory);
        await factory.SqlAsync($"UPDATE Workspaces SET IsActive = 0 WHERE Id = {closed.WorkspaceId}");
        await ForgotAsync(unknown);
        await ForgotAsync(closed.Email);

        await WaitForQueueAsync();
        Assert.Equal(0, factory.Emails.CodesTo(unknown));
        Assert.Equal(0, factory.Emails.CodesTo(closed.Email));
        await ExpectRefused(unknown, "123456");
        (await Anonymous.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = "nonsense" })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Five_wrong_tries_kill_the_code()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var code = await factory.Emails.CodeAsync(user.Email);

        for (var i = 0; i < 5; i++)
            await ExpectRefused(user.Email, Wrong(code));
        await ExpectRefused(user.Email, code);
    }

    [Fact]
    public async Task Tries_sent_at_the_same_moment_share_the_limit()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var code = await factory.Emails.CodeAsync(user.Email);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => ResetAsync(user.Email, Wrong(code))));

        await using var db = factory.NewDb();
        Assert.Equal(5, (await db.EmailCodes.SingleAsync(c => c.UserId == user.UserId && c.Purpose == EmailCodePurpose.ResetPassword)).FailedAttempts);
        await ExpectRefused(user.Email, code);
    }

    [Fact]
    public async Task Malformed_codes_and_weak_passwords_do_not_use_up_tries()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var code = await factory.Emails.CodeAsync(user.Email);

        foreach (var malformed in new[] { null, "", "12345", "1234567", "12a456", "１２３４５６" })
            await ExpectRefused(user.Email, malformed);
        for (var i = 0; i < 6; i++)
            Assert.NotEqual(AuthService.CodeRefused, (await ResetAsync(user.Email, code, "weak")).Expect(HttpStatusCode.BadRequest).Body.Message);

        (await ResetAsync(user.Email, code)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_expired_code_is_refused()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var code = await factory.Emails.CodeAsync(user.Email);
        var past = DateTime.UtcNow.AddSeconds(-1);
        await factory.SqlAsync($"UPDATE EmailCodes SET ExpiresAt = {past} WHERE UserId = {user.UserId}");
        await ExpectRefused(user.Email, code);
    }

    [Fact]
    public async Task A_newer_code_replaces_the_earlier_one()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var first = await factory.Emails.CodeAsync(user.Email);
        await ForgotAsync(user.Email);
        var second = await factory.Emails.CodeAsync(user.Email, 2);

        if (first != second)
            await ExpectRefused(user.Email, first);
        (await ResetAsync(user.Email, second)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task At_most_3_codes_an_hour_are_sent_even_at_the_same_moment()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ForgotAsync(user.Email)));
        await WaitForQueueAsync();
        Assert.Equal(3, factory.Emails.CodesTo(user.Email));

        var earlier = DateTime.UtcNow.AddMinutes(-61);
        await factory.SqlAsync($"UPDATE EmailCodes SET CreatedAt = {earlier} WHERE UserId = {user.UserId}");
        await ForgotAsync(user.Email);
        await factory.Emails.CodeAsync(user.Email, 4);
    }

    [Fact]
    public async Task The_database_never_holds_the_code()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(user.Email);
        var code = await factory.Emails.CodeAsync(user.Email);
        await using var db = factory.NewDb();
        var stored = await db.EmailCodes.SingleAsync(c => c.UserId == user.UserId && c.Purpose == EmailCodePurpose.ResetPassword);
        Assert.Equal(64, stored.CodeHash.Length);
        Assert.NotEqual(SecureTokens.Hash(code), stored.CodeHash);
    }

    // Emails go out in order, so once this one has arrived, every earlier one has too.
    private async Task WaitForQueueAsync()
    {
        var marker = await ApiClient.RegisterAsync(factory);
        await ForgotAsync(marker.Email);
        await factory.Emails.CodeAsync(marker.Email);
    }
}
