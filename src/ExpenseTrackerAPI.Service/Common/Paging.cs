using ExpenseTrackerAPI.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExpenseTrackerAPI.Service.Common;

public static class Paging
{
    public const int MaxPageSize = 100;

    // Out-of-range values are clamped; a page past the end is empty with the right total.
    public static async Task<PagedResult<TResponse>> PageAsync<T, TResponse>(IQueryable<T> sorted, int page, int pageSize, Func<T, TResponse> map)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Clamp(page, 1, int.MaxValue / MaxPageSize);

        var total = await sorted.CountAsync();
        var items = await sorted.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        return new PagedResult<TResponse>
        {
            Items = items.Select(map).ToList(),
            Page = page,
            PageSize = pageSize,
            TotalCount = total,
            TotalPages = (total + pageSize - 1) / pageSize
        };
    }
}
