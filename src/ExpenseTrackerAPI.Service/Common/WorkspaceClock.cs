using ExpenseTrackerAPI.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Common;

// "Today" for the current workspace: its own time zone's date, not the server's.
public interface IWorkspaceClock
{
    Task<DateOnly> TodayAsync();
}

public sealed class WorkspaceClock : IWorkspaceClock
{
    private readonly ExpenseDbContext _db;
    private readonly TimeProvider _clock;

    public WorkspaceClock(ExpenseDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<DateOnly> TodayAsync()
    {
        var timeZone = await _db.Workspaces
            .Where(w => w.Id == _db.CurrentWorkspaceId)
            .Select(w => w.TimeZone)
            .FirstAsync();

        return TimeZones.Today(timeZone, _clock.GetUtcNow());
    }
}
