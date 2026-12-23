using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Service.Reminders;
using ExpenseTrackerAPI.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class ReminderTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.UtcNow);

    // New accounts are in Lagos: an hour ahead of UTC, all year.
    private Task RunAsync(string lagosTime, int daysLater = 0) => factory.Services.GetRequiredService<ReminderService>()
        .SendDueAsync(new DateTimeOffset(Day.AddDays(daysLater).ToDateTime(TimeOnly.Parse(lagosTime)), TimeSpan.FromHours(1)), CancellationToken.None);

    private int SentTo(ApiClient user) => factory.Emails.CodesTo(user.Email, EmailTemplates.EveningReminderSubject);

    [Fact]
    public async Task It_goes_out_once_an_evening_from_8()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await RunAsync("19:59");
        Assert.Equal(0, SentTo(user));

        await RunAsync("20:00");
        await RunAsync("20:05");
        Assert.Equal(1, SentTo(user));
        Assert.Contains("Hi Test, nothing is logged", (await factory.Emails.GetAsync(user.Email, EmailTemplates.EveningReminderSubject)).Text);

        await RunAsync("20:00", daysLater: 1);
        Assert.Equal(2, SentTo(user));
    }

    [Fact]
    public async Task Servers_checking_at_the_same_moment_send_one()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync("20:00")));
        Assert.Equal(1, SentTo(user));
    }

    [Fact]
    public async Task An_API_that_was_down_at_8_still_sends_until_10()
    {
        var user = await ApiClient.RegisterAsync(factory);
        await RunAsync("22:00");
        Assert.Equal(0, SentTo(user));
        await RunAsync("21:59");
        Assert.Equal(1, SentTo(user));
    }

    [Fact]
    public async Task It_says_how_many_expenses_are_logged_today()
    {
        async Task<string> TextFor(params int[] daysAgo)
        {
            var user = await ApiClient.RegisterAsync(factory);
            foreach (var days in daysAgo)
                await user.SpendAsync(100, date: Day.AddDays(-days));
            await RunAsync("20:00");
            return (await factory.Emails.GetAsync(user.Email, EmailTemplates.EveningReminderSubject)).Text;
        }

        Assert.Contains("nothing is logged for today yet", await TextFor(1));
        Assert.Contains("you have logged 1 expense today", await TextFor(0, 1));
        Assert.Contains("you have logged 2 expenses today", await TextFor(0, 0));
    }

    [Fact]
    public async Task Eight_o_clock_is_in_the_workspaces_time_zone()
    {
        var user = await ApiClient.RegisterAsync(factory, timeZone: "Africa/Abidjan");
        await RunAsync("20:30");
        Assert.Equal(0, SentTo(user));
        await RunAsync("21:00");
        Assert.Equal(1, SentTo(user));
    }

    [Fact]
    public async Task It_can_be_turned_off_and_on()
    {
        var user = await ApiClient.RegisterAsync(factory);
        Assert.True(user.Session.User.EveningReminder);
        Assert.False((await user.PutAsync<MeResponse>("me", new UpdateMeRequest { EveningReminder = false })).Data.EveningReminder);
        // Leaving it out changes nothing.
        Assert.False((await user.PutAsync<MeResponse>("me", new UpdateMeRequest { FullName = "Ada" })).Data.EveningReminder);
        await RunAsync("20:00");
        Assert.Equal(0, SentTo(user));

        await user.PutAsync<MeResponse>("me", new UpdateMeRequest { EveningReminder = true });
        await RunAsync("20:05");
        Assert.Equal(1, SentTo(user));
    }

    [Fact]
    public async Task Unverified_and_deactivated_accounts_get_none()
    {
        var email = ApiClient.NewEmail();
        (await new ApiClient(factory.CreateClient()).PostAsync<bool>("auth/register",
            new RegisterRequest { Email = email, Password = ApiClient.Password, FullName = "Ada" })).Expect(HttpStatusCode.Created);
        var closed = await ApiClient.RegisterAsync(factory);
        await factory.SqlAsync($"UPDATE Workspaces SET IsActive = 0 WHERE Id = {closed.WorkspaceId}");
        await RunAsync("20:00");
        Assert.Equal((0, 0), (factory.Emails.CodesTo(email, EmailTemplates.EveningReminderSubject), SentTo(closed)));
    }

    [Fact]
    public async Task It_stops_for_someone_who_stopped_using_the_app()
    {
        var gone = await ApiClient.RegisterAsync(factory);
        var back = await ApiClient.RegisterAsync(factory);
        var longAgo = DateTime.UtcNow.AddDays(-40);
        await factory.SqlAsync($"UPDATE Users SET CreatedAt = {longAgo} WHERE Id IN ({gone.UserId}, {back.UserId})");
        await gone.SpendAsync(100, date: Day.AddDays(-15));
        await back.SpendAsync(100, date: Day.AddDays(-14));
        await RunAsync("20:00");
        Assert.Equal((0, 1), (SentTo(gone), SentTo(back)));
    }
}
