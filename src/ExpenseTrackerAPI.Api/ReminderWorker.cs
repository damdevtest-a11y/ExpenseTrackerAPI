using ExpenseTrackerAPI.Service.Reminders;

namespace ExpenseTrackerAPI.Api;

// Looks every few minutes for evening reminders to send. It only runs while the API does.
public sealed class ReminderWorker(ReminderService reminders, TimeProvider clock, ILogger<ReminderWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                var sent = await reminders.SendDueAsync(clock.GetUtcNow(), stoppingToken);
                if (sent > 0)
                    logger.LogInformation("Sent {Count} evening reminders.", sent);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "The evening reminders could not be checked. Trying again in {Minutes} minutes.", Interval.TotalMinutes);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
