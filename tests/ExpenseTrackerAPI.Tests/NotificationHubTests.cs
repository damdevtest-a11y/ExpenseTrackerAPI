using System.Net;
using System.Text.Json;
using ExpenseTrackerAPI.Service.Email;
using ExpenseTrackerAPI.Utilities;
using Microsoft.Extensions.Options;

namespace ExpenseTrackerAPI.Tests;

// The hub is faked: nothing here leaves the computer.
public class NotificationHubTests
{
    private static readonly EmailMessage Message = new("ada@example.com", "Your code", "Code 123456", "<p>Code &amp; <b>123456</b></p>");

    [Fact]
    public async Task Posts_the_message_in_the_shape_the_hub_expects()
    {
        var hub = new FakeHub(HttpStatusCode.OK, "");
        await SenderFor(hub).SendAsync(Message, CancellationToken.None);

        Assert.Equal("POST https://hub.example.com/send", hub.Request);
        using var sent = JsonDocument.Parse(hub.Body!);
        var root = sent.RootElement;
        Assert.Equal(["subject", "email_add", "message_body", "sender_name", "sender_mail", "provider"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Your code", root.GetProperty("subject").GetString());
        Assert.Equal("<p>Code &amp; <b>123456</b></p>", root.GetProperty("message_body").GetString());
        Assert.Equal("Expense Tracker", root.GetProperty("sender_name").GetString());
        Assert.Equal("app@example.com", root.GetProperty("sender_mail").GetString());
        Assert.Equal("SendGrid", root.GetProperty("provider").GetString());
        var recipient = Assert.Single(root.GetProperty("email_add").EnumerateArray());
        Assert.Equal("ada@example.com", recipient.GetProperty("email_address").GetString());
        Assert.Equal("", recipient.GetProperty("full_name").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task A_refusal_is_an_error_that_does_not_repeat_the_code(HttpStatusCode status)
    {
        var sender = SenderFor(new FakeHub(status, "Could not send: Code 123456"));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => sender.SendAsync(Message, CancellationToken.None));
        Assert.Contains(((int)status).ToString(), error.Message);
        Assert.DoesNotContain("123456", error.ToString());
    }

    private static NotificationHubEmailSender SenderFor(FakeHub hub) => new(new HttpClient(hub),
        Options.Create(new EmailSettings { HubUrl = "https://hub.example.com/send", FromEmail = "app@example.com" }));

    private sealed class FakeHub(HttpStatusCode status, string reply) : HttpMessageHandler
    {
        public string? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = $"{request.Method} {request.RequestUri}";
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(reply) };
        }
    }
}
