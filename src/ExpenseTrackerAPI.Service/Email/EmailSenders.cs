using System.Net.Http.Json;
using System.Threading.Channels;
using ExpenseTrackerAPI.Utilities;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace ExpenseTrackerAPI.Service.Email;

// Text is the same message for mail apps that don't show HTML. EmailTemplates makes both.
public sealed record EmailMessage(string To, string Subject, string Text, string Html);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

// Emails wait here for the background worker. Requests don't wait for the mail server, which
// would also reveal, by taking longer, that an email address has an account.
public sealed class EmailQueue(ILogger<EmailQueue> logger)
{
    private readonly Channel<EmailMessage> _messages = Channel.CreateBounded<EmailMessage>(1000);

    // Never fails the request it belongs to.
    public void Add(EmailMessage message, Guid userId)
    {
        if (!_messages.Writer.TryWrite(message))
            logger.LogError("The email queue is full: \"{Subject}\" for user {UserId} was not sent.", message.Subject, userId);
    }

    public IAsyncEnumerable<EmailMessage> ReadAllAsync(CancellationToken cancellationToken) =>
        _messages.Reader.ReadAllAsync(cancellationToken);
}

// One HTTP call to the Notification Hub, which sends the email through its own provider.
public sealed class NotificationHubEmailSender : IEmailSender
{
    private readonly HttpClient _httpClient;
    private readonly EmailSettings _settings;

    public NotificationHubEmailSender(HttpClient httpClient, IOptions<EmailSettings> settings)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var payload = new
        {
            subject = message.Subject,
            email_add = new[] { new { email_address = message.To, full_name = string.Empty } },
            // The hub sends HTML only.
            message_body = message.Html,
            sender_name = _settings.FromName,
            sender_mail = _settings.FromEmail,
            provider = _settings.HubProvider
        };

        using var response = await _httpClient.PostAsJsonAsync(_settings.HubUrl, payload, cancellationToken);
        // Only the status: the reply could repeat the message, and the reset code must stay out of the logs.
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The Notification Hub returned {(int)response.StatusCode}.", null, response.StatusCode);
    }
}

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly EmailSettings _settings;

    public SmtpEmailSender(IOptions<EmailSettings> settings)
    {
        _settings = settings.Value;
    }

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(_settings.FromName, _settings.FromEmail));
        mail.To.Add(new MailboxAddress(string.Empty, message.To));
        mail.Subject = message.Subject;
        mail.Body = new MultipartAlternative { new TextPart("plain") { Text = message.Text }, new TextPart("html") { Text = message.Html } };

        using var client = new SmtpClient { Timeout = 15_000 };
        var security = _settings.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(_settings.Host, _settings.Port, security, cancellationToken);
        if (!string.IsNullOrEmpty(_settings.Username))
            await client.AuthenticateAsync(_settings.Username, _settings.Password, cancellationToken);
        await client.SendAsync(mail, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}
