using aisp.Common.DAL.Entities;
using Microsoft.EntityFrameworkCore;

namespace aisp.Common.DAL.Repositories;

public interface IUserAuditRepository
{
    Task RecordAsync(
        int userId,
        UserAuditAction action,
        string ipAddress,
        CancellationToken ct = default
    );

    Task<(IReadOnlyList<UserAudit> Items, int Total)> ListByUserAsync(
        int userId,
        int skip,
        int take,
        CancellationToken ct = default
    );
}

public sealed class UserAuditRepository(MainContext db) : IUserAuditRepository
{
    public const int MaxPageSize = 50;

    public async Task<(IReadOnlyList<UserAudit> Items, int Total)> ListByUserAsync(
        int userId,
        int skip,
        int take,
        CancellationToken ct = default
    )
    {
        var query = db.UserAudits.AsNoTracking().Where(x => x.UserId == userId);
        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Skip(Math.Max(skip, 0))
            .Take(Math.Clamp(take, 1, MaxPageSize))
            .ToListAsync(ct);
        return (items, total);
    }

    public async Task RecordAsync(
        int userId,
        UserAuditAction action,
        string ipAddress,
        CancellationToken ct = default
    )
    {
        db.UserAudits.Add(
            new UserAudit
            {
                UserId = userId,
                Action = action,
                IpAddress = ipAddress,
                CreatedAt = DateTime.UtcNow,
            }
        );
        await db.SaveChangesAsync(ct);
    }
}
