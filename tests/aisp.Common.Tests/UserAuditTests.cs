using aisp.Common.DAL;
using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;
using aisp.Common.Tests.Support;

namespace aisp.Common.Tests;

public sealed class UserAuditTests
{
    [Fact]
    public async Task RecordAsync_StoresLoginIpForTheUser()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        await using var db = new MainContext(options);

        var user = new User { Username = "alice" };
        user.SetPassword("pw");
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new UserAuditRepository(db);
        await repo.RecordAsync(
            user.Id,
            UserAuditAction.LOGIN,
            "198.51.100.20",
            TestContext.Current.CancellationToken
        );

        var row = Assert.Single(db.UserAudits);
        Assert.Equal(user.Id, row.UserId);
        Assert.Equal(UserAuditAction.LOGIN, row.Action);
        Assert.Equal("198.51.100.20", row.IpAddress);
        Assert.Equal(DateTimeKind.Utc, row.CreatedAt.Kind);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Action FROM UserAudits";
        Assert.Equal(
            "LOGIN",
            await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)
        );
    }
}
