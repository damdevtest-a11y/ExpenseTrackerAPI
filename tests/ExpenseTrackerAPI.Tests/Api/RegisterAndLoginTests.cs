using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Auth;
using ExpenseTrackerAPI.Service.Common;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class RegisterAndLoginTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private ApiClient Anonymous => new(factory.CreateClient());

    private Task<Reply<AuthResponse>> LoginAsync(string email, string password = ApiClient.Password) =>
        Anonymous.PostAsync<AuthResponse>("auth/login", new LoginRequest { Email = email, Password = password });

    private static RegisterRequest NewAccount() => new()
    {
        Email = ApiClient.NewEmail(),
        Password = ApiClient.Password,
        FullName = "Ada Okafor"
    };

    [Fact]
    public async Task Signing_up_creates_a_workspace_with_defaults()
    {
        var session = (await ApiClient.RegisterAsync(factory)).Session;
        Assert.Equal("Owner", session.User.Role);
        Assert.Equal("My Expenses", session.User.Workspace.Name);
        Assert.Equal("NGN", session.User.Workspace.Currency);
        Assert.Equal("Africa/Lagos", session.User.Workspace.TimeZone);

        var me = await Anonymous.With(session.AccessToken).GetAsync<MeResponse>("me");
        Assert.Equal(session.User.Workspace.Id, me.Data.Workspace.Id);

        await using var db = factory.NewDb(session.User.Workspace.Id);
        var categories = await db.Categories.ToListAsync();
        Assert.Equal(DefaultCategories.Count, categories.Count);
        Assert.All(categories, c =>
        {
            Assert.True(c.IsDefault);
            Assert.Equal(session.User.UserId, c.CreatedBy);
        });
    }

    [Fact]
    public async Task Register_keeps_the_phones_time_zone()
    {
        var user = await ApiClient.RegisterAsync(factory, timeZone: "Europe/London");
        Assert.Equal("Europe/London", user.Session.User.Workspace.TimeZone);
    }

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("W. Central Africa Standard Time")]
    [InlineData("GMT Standard Time")]
    public async Task Register_refuses_a_time_zone_that_is_not_an_IANA_id(string timeZone)
    {
        var request = NewAccount();
        request.TimeZone = timeZone;
        var reply = await Anonymous.PostAsync<bool>("auth/register", request);
        Assert.Equal(TimeZones.InvalidMessage, reply.Expect(HttpStatusCode.BadRequest).Body.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("ada@localhost")]
    [InlineData("Ada <ada@example.com>")]
    public async Task Register_refuses_a_bad_email(string? email)
    {
        var request = NewAccount();
        request.Email = email;
        (await Anonymous.PostAsync<bool>("auth/register", request)).Expect(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short1")]
    [InlineData("onlyletters")]
    [InlineData("1234567890")]
    public async Task Register_refuses_a_weak_password(string? password)
    {
        var request = NewAccount();
        request.Password = password;
        (await Anonymous.PostAsync<bool>("auth/register", request)).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_email_can_register_once_in_any_letter_case()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var request = NewAccount();
        request.Email = $"  {user.Email.ToUpperInvariant()} ";

        var reply = await Anonymous.PostAsync<bool>("auth/register", request);

        Assert.Equal(AuthService.EmailTaken, reply.Expect(HttpStatusCode.Conflict).Body.Message);
    }

    [Fact]
    public async Task Two_registrations_racing_for_one_email_create_one_account()
    {
        var request = NewAccount();
        var replies = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => Anonymous.PostAsync<bool>("auth/register", request)));

        Assert.Single(replies, r => r.Status == HttpStatusCode.Created);
        Assert.Equal(3, replies.Count(r => r.Status == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Login_works_in_any_letter_case_of_the_email()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var reply = await LoginAsync(user.Email.ToUpperInvariant());
        Assert.Equal(user.UserId, reply.Expect(HttpStatusCode.OK).Data.User.UserId);
    }

    [Fact]
    public async Task A_wrong_password_and_an_unknown_email_get_the_same_answer()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var wrongPassword = await LoginAsync(user.Email, "Wrong-pass-1");
        var unknownEmail = await LoginAsync(ApiClient.NewEmail());

        Assert.Equal(AuthService.WrongCredentials, wrongPassword.Expect(HttpStatusCode.Unauthorized).Body.Message);
        Assert.Equal(AuthService.WrongCredentials, unknownEmail.Expect(HttpStatusCode.Unauthorized).Body.Message);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_until_the_lockout_ends()
    {
        var user = await ApiClient.RegisterAsync(factory);
        for (var i = 0; i < 4; i++)
            Assert.Equal(AuthService.WrongCredentials, (await LoginAsync(user.Email, "Wrong-pass-1")).Body.Message);

        Assert.Contains("15 minutes", (await LoginAsync(user.Email, "Wrong-pass-1")).Body.Message);
        // Even the correct password is refused now.
        Assert.Contains("Too many attempts", (await LoginAsync(user.Email)).Expect(HttpStatusCode.Unauthorized).Body.Message);

        var past = DateTime.UtcNow.AddMinutes(-1);
        await factory.SqlAsync($"UPDATE Users SET LockoutEnd = {past} WHERE Id = {user.UserId}");
        (await LoginAsync(user.Email)).Expect(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Wrong_passwords_sent_at_the_same_moment_are_all_counted()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => LoginAsync(user.Email, "Wrong-pass-1")));
        Assert.Contains("Too many attempts", (await LoginAsync(user.Email)).Expect(HttpStatusCode.Unauthorized).Body.Message);
    }

    [Fact]
    public async Task A_successful_login_resets_the_failure_count()
    {
        var user = await ApiClient.RegisterAsync(factory);
        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++)
                await LoginAsync(user.Email, "Wrong-pass-1");
            (await LoginAsync(user.Email)).Expect(HttpStatusCode.OK);
        }
    }
}
