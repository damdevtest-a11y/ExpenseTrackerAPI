using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ExpenseTrackerAPI.Service.Email;

namespace ExpenseTrackerAPI.Tests.Support;

// Keeps emails instead of sending them. They arrive a moment after the request, in order.
public sealed class CapturedEmails : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public int CountTo(string email) => _sent.Count(m => m.To == email);

    public int CodesTo(string email, string subject = EmailTemplates.ResetCodeSubject) => _sent.Count(m => m.To == email && m.Subject == subject);

    // Waits for the first email with this subject to the address.
    public async Task<EmailMessage> GetAsync(string email, string subject)
    {
        for (var i = 0; ; i++)
        {
            if (_sent.FirstOrDefault(m => m.To == email && m.Subject == subject) is { } message)
                return message;
            Assert.True(i < 200, $"No email \"{subject}\" arrived.");
            await Task.Delay(25);
        }
    }

    // Waits until this many codes of one kind have gone to the address; returns the last one.
    public async Task<string> CodeAsync(string email, int count = 1, string subject = EmailTemplates.ResetCodeSubject)
    {
        for (var i = 0; i < 200 && CodesTo(email, subject) < count; i++)
            await Task.Delay(25);

        Assert.Equal(count, CodesTo(email, subject));
        return Regex.Match(_sent.Last(m => m.To == email && m.Subject == subject).Text, @"\b\d{6}\b").Value;
    }
}
