using System.Net;
using ExpenseTrackerAPI.Contracts;
using ExpenseTrackerAPI.Tests.Support;

namespace ExpenseTrackerAPI.Tests.Api;

public sealed class MeTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Me_needs_a_token() =>
        (await new ApiClient(factory.CreateClient()).GetAsync<MeResponse>("me")).Expect(HttpStatusCode.Unauthorized);

    [Fact]
    public async Task Update_changes_only_the_fields_sent()
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PutAsync<MeResponse>("me", new UpdateMeRequest { WorkspaceName = "  Home  ", TimeZone = "Europe/London" })).Expect(HttpStatusCode.OK);

        var me = (await user.GetAsync<MeResponse>("me")).Data;
        Assert.Equal("Home", me.Workspace.Name);
        Assert.Equal("Europe/London", me.Workspace.TimeZone);
        Assert.Equal("NGN", me.Workspace.Currency);
        Assert.Equal("Test User", me.FullName);
    }

    [Fact]
    public async Task Changing_the_currency_says_amounts_are_not_converted()
    {
        var user = await ApiClient.RegisterAsync(factory);
        var reply = await user.PutAsync<MeResponse>("me", new UpdateMeRequest { Currency = "usd" });
        Assert.Equal("USD", reply.Data.Workspace.Currency);
        Assert.Contains("aren't converted", reply.Body.Message);
    }

    [Theory]
    [InlineData("fullName", " ")]
    [InlineData("workspaceName", "")]
    [InlineData("currency", "NAIRA")]
    [InlineData("timeZone", "W. Central Africa Standard Time")]
    [InlineData("timeZone", "Nowhere")]
    public async Task Update_refuses_bad_values(string field, string value)
    {
        var user = await ApiClient.RegisterAsync(factory);
        (await user.PutAsync<MeResponse>("me", new Dictionary<string, string> { [field] = value })).Expect(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Update_never_touches_another_workspace()
    {
        var alice = await ApiClient.RegisterAsync(factory);
        var bob = await ApiClient.RegisterAsync(factory);
        await bob.PutAsync<MeResponse>("me", new UpdateMeRequest { FullName = "Bob", WorkspaceName = "Bob's" });

        var me = (await alice.GetAsync<MeResponse>("me")).Data;
        Assert.Equal("Test User", me.FullName);
        Assert.Equal("My Expenses", me.Workspace.Name);
    }
}
