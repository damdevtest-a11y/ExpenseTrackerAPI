using ExpenseTrackerAPI.Service.Email;

namespace ExpenseTrackerAPI.Api;

// Sends queued emails one at a time. A failure is logged and the next one still goes out;
// the user can ask for a new code.
public sealed class EmailWorker : BackgroundService
{
    private readonly EmailQueue _queue;
    private readonly IEmailSender _sender;
    private readonly ILogger<EmailWorker> _logger;

    public EmailWorker(EmailQueue queue, IEmailSender sender, ILogger<EmailWorker> logger)
    {
        _queue = queue;
        _sender = sender;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in _queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await _sender.SendAsync(message, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "An email could not be sent: {Subject}", message.Subject);
            }
        }
    }
}
