using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class EmailTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string NewPassword = "Brand-new-2";

    [Fact]
    public async Task Signing_up_sends_a_code_and_then_one_welcome()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var email = await factory.Emails.GetAsync(user.Email, EmailTemplates.WelcomeSubject);
        Assert.Contains("Welcome, Test!", email.Html);
        Assert.Contains("Welcome, Test!", email.Text);
        Assert.Equal(2, factory.Emails.CountTo(user.Email));

        // Refused: nothing more is sent.
        (await new ApiClient(factory.CreateClient()).PostAsync<bool>("auth/register",
            new RegisterRequest { Email = user.Email, Password = ApiClient.Password, FullName = "Someone Else" })).Expect(HttpStatusCode.Conflict);
        await factory.Emails.GetAsync((await ApiClient.RegisterAsync(factory)).Email, EmailTemplates.WelcomeSubject);
        Assert.Equal(2, factory.Emails.CountTo(user.Email));
    }

    [Fact]
    public async Task Changing_the_password_is_confirmed()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PostAsync<bool>("auth/change-password", new ChangePasswordRequest { CurrentPassword = "Wrong-pass-1", NewPassword = NewPassword }))
            .Expect(HttpStatusCode.BadRequest);
        (await user.PostAsync<bool>("auth/change-password", new ChangePasswordRequest { CurrentPassword = ApiClient.Password, NewPassword = NewPassword }))
            .Expect(HttpStatusCode.OK);
        var email = await factory.Emails.GetAsync(user.Email, EmailTemplates.PasswordChangedSubject);
        Assert.DoesNotContain(NewPassword, email.Html + email.Text);
        // The code, the welcome and this one: the wrong password sent nothing.
        Assert.Equal(3, factory.Emails.CountTo(user.Email));
    }

    [Fact]
    public async Task Resetting_the_password_sends_the_code_and_then_a_confirmation()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PostAsync<bool>("auth/forgot-password", new ForgotPasswordRequest { Email = user.Email })).Expect(HttpStatusCode.OK);
        var code = await factory.Emails.CodeAsync(user.Email);
        var email = await factory.Emails.GetAsync(user.Email, EmailTemplates.ResetCodeSubject);
        Assert.Contains(code, email.Html);
        // Subjects are logged when sending fails.
        Assert.DoesNotContain(code, email.Subject);

        (await user.PostAsync<bool>("auth/reset-password", new ResetPasswordRequest { Email = user.Email, Code = code, NewPassword = NewPassword })).Expect(HttpStatusCode.OK);
        Assert.DoesNotContain(code, (await factory.Emails.GetAsync(user.Email, EmailTemplates.PasswordChangedSubject)).Html);
    }

    [Fact]
    public async Task Deleting_the_account_is_confirmed()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.SendAsync<bool>(HttpMethod.Delete, "me", new DeleteAccountRequest { Password = ApiClient.Password })).Expect(HttpStatusCode.OK);
        await factory.Emails.GetAsync(user.Email, EmailTemplates.AccountDeletedSubject);
    }

    // Anyone can sign up with someone else's address, so the name must not carry a message to them.
    [Theory]
    [InlineData("Ada Okafor", "Welcome, Ada!")]
    [InlineData("Adé-Olú O’Neil", "Welcome, Adé-Olú!")]
    [InlineData("https://evil.example Win money", "Welcome!")]
    [InlineData("evil.example", "Welcome!")]
    [InlineData("<b>Ada</b>", "Welcome!")]
    public void Only_a_plain_first_name_is_repeated(string fullName, string greeting)
    {
        var email = EmailTemplates.Welcome("ada@example.com", fullName);
        Assert.Contains(greeting, email.Text);
        Assert.Contains(greeting, WebUtility.HtmlDecode(email.Html));
        Assert.DoesNotContain("evil", email.Html + email.Text);
    }
}
