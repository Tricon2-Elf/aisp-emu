using aisp.Common.DAL.Entities;

namespace aisp.Common.DAL.Repositories;

public interface IUserAuditRepository
{
    Task RecordAsync(
        int userId,
        UserAuditAction action,
        string ipAddress,
        CancellationToken ct = default
    );
}

public sealed class UserAuditRepository(MainContext db) : IUserAuditRepository
{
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
