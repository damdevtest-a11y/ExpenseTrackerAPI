using ExpenseTrackerAPI.Service.Account;

namespace ExpenseTrackerAPI.Api;

// Looks at startup and every hour for deleted accounts to erase for good. It only runs while the API does.
public sealed class ErasureWorker(AccountEraser eraser, TimeProvider clock, ILogger<ErasureWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        do
        {
            try
            {
                var erased = await eraser.EraseDueAsync(clock.GetUtcNow(), stoppingToken);
                if (erased > 0)
                    logger.LogInformation("Erased {Count} accounts deleted {Days} days ago or more.", erased, AccountEraser.KeptDays);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Deleted accounts could not be checked. Trying again in an hour.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
