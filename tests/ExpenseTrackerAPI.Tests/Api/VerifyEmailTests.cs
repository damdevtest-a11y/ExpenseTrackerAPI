using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class VerifyEmailTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private ApiClient Anonymous => new(factory.CreateClient());

    private async Task<string> SignUpAsync()
    {
        var email = ApiClient.NewEmail();
        var reply = await Anonymous.PostAsync<bool>("auth/register", new RegisterRequest { Email = email, Password = ApiClient.Password, FullName = "Ada Okafor" });
        Assert.Contains(email, reply.Expect(HttpStatusCode.Created).Body.Message);
        return email;
    }

    private Task<string> CodeAsync(string email, int count = 1) => factory.Emails.CodeAsync(email, count, EmailTemplates.VerifyEmailSubject);

    private Task<Reply<AuthResponse>> VerifyAsync(string email, string? code) =>
        Anonymous.PostAsync<AuthResponse>("auth/verify-email", new VerifyEmailRequest { Email = email, Code = code });

    private async Task ExpectRefused(string email, string? code) =>
        Assert.Equal(AuthService.CodeRefused, (await VerifyAsync(email, code)).Expect(HttpStatusCode.BadRequest).Body.Message);

    private async Task ResendAsync(string email) =>
        Assert.Equal(AuthService.VerificationSent, (await Anonymous.PostAsync<bool>("auth/resend-verification", new ResendVerificationRequest { Email = email }))
            .Expect(HttpStatusCode.OK).Body.Message);

    private Task<Reply<AuthResponse>> LoginAsync(string email, string password = ApiClient.Password) =>
        Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = email, Password = password });

    private static string Wrong(string code) => code == "000000" ? "000001" : "000000";

    [Fact]
    public async Task There_is_no_way_in_before_the_code_and_it_works_once()
    {
        var email = await SignUpAsync();
        var code = await CodeAsync(email);
        Assert.Equal(AuthService.NotVerified, (await LoginAsync(email)).Expect(HttpStatusCode.Forbidden).Body.Message);
        await using (var db = factory.NewDb())
            Assert.False(await db.UserSessions.AnyAsync(s => s.User!.Email == email));
        // The first code still works, so logging in sent no other.
        Assert.Equal(1, factory.Emails.CodesTo(email, EmailTemplates.VerifyEmailSubject));

        await ExpectRefused(email, Wrong(code));
        var session = (await VerifyAsync(email.ToUpperInvariant(), $" {code} ")).Expect(HttpStatusCode.OK).Data;
        Assert.Equal(email, (await Anonymous.With(session.AccessToken).GetAsync<MeResponse>("me")).Data.Email);

        await ExpectRefused(email, code);
        (await LoginAsync(email)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_wrong_password_does_not_reveal_that_the_email_is_not_verified()
    {
        var email = await SignUpAsync();
        Assert.Equal(AuthService.WrongCredentials, (await LoginAsync(email, "Wrong-pass-1")).Expect(HttpStatusCode.Unauthorized).Body.Message);
    }

    [Fact]
    public async Task The_same_code_sent_twice_at_once_signs_in_once()
    {
        var email = await SignUpAsync();
        var code = await CodeAsync(email);
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => VerifyAsync(email, code)));
        Assert.Single(replies, r => r.Status == HttpStatusCode.OK);
        await factory.Emails.GetAsync(email, EmailTemplates.WelcomeSubject);
    }

    [Fact]
    public async Task Five_wrong_tries_or_15_minutes_end_a_code_and_logging_in_sends_another()
    {
        var email = await SignUpAsync();
        var first = await CodeAsync(email);
        for (var i = 0; i < 5; i++)
            await ExpectRefused(email, Wrong(first));
        await ExpectRefused(email, first);

        (await LoginAsync(email)).Expect(HttpStatusCode.Forbidden);
        var second = await CodeAsync(email, 2);
        var past = DateTime.UtcNow.AddSeconds(-1);
        await factory.SqlAsync($"UPDATE EmailCodes SET ExpiresAt = {past} WHERE UserId = (SELECT Id FROM Users WHERE Email = {email})");
        await ExpectRefused(email, second);

        (await LoginAsync(email)).Expect(HttpStatusCode.Forbidden);
        (await VerifyAsync(email, await CodeAsync(email, 3))).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_new_code_replaces_the_first_and_at_most_3_an_hour_are_sent()
    {
        var email = await SignUpAsync();
        var first = await CodeAsync(email);
        await ResendAsync(email);
        var second = await CodeAsync(email, 2);
        if (first != second)
            await ExpectRefused(email, first);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ResendAsync(email)));
        // Emails go out in order, so once this one has arrived, every earlier one has too.
        await CodeAsync(await SignUpAsync());
        Assert.Equal(3, factory.Emails.CodesTo(email, EmailTemplates.VerifyEmailSubject));
    }

    [Fact]
    public async Task Asking_again_says_the_same_for_unknown_and_verified_emails_and_sends_nothing()
    {
        var unknown = ApiClient.NewEmail();
        var user = await ApiClient.RegisterAsync(factory);
        await ResendAsync(unknown);
        await ResendAsync(user.Email);
        await CodeAsync(await SignUpAsync());
        Assert.Equal(0, factory.Emails.CountTo(unknown));
        Assert.Equal(1, factory.Emails.CodesTo(user.Email, EmailTemplates.VerifyEmailSubject));
        await ExpectRefused(unknown, "123456");
    }

    [Fact]
    public async Task The_two_kinds_of_code_are_not_interchangeable_but_a_reset_verifies_the_email()
    {
        var email = await SignUpAsync();
        var verify = await CodeAsync(email);
        await Anonymous.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = email });
        var reset = await factory.Emails.CodeAsync(email);

        Task<Reply<bool>> Reset(string code) =>
            Anonymous.PostAsync<bool>("auth/reset-password", new ResetPasswordRequest { Email = email, Code = code, NewPassword = "Brand-new-2" });
        if (verify != reset)
        {
            await ExpectRefused(email, reset);
            (await Reset(verify)).Expect(HttpStatusCode.BadRequest);
        }

        (await Reset(reset)).Expect(HttpStatusCode.OK);
        (await LoginAsync(email, "Brand-new-2")).Expect(HttpStatusCode.OK);
        await ExpectRefused(email, verify);
    }
}
