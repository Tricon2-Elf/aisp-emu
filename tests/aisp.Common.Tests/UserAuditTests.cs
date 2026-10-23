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

    [Fact]
    public async Task ListByUserAsync_ReturnsNewestFirstForThatUser()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        await using var db = new MainContext(options);
        var ct = TestContext.Current.CancellationToken;

        var alice = new User { Username = "alice" };
        alice.SetPassword("pw");
        var bob = new User { Username = "bob" };
        bob.SetPassword("pw");
        db.Users.AddRange(alice, bob);
        await db.SaveChangesAsync(ct);

        var repo = new UserAuditRepository(db);
        await repo.RecordAsync(alice.Id, UserAuditAction.LOGIN, "192.0.2.1", ct);
        await repo.RecordAsync(bob.Id, UserAuditAction.LOGIN, "192.0.2.2", ct);
        await repo.RecordAsync(alice.Id, UserAuditAction.LOGIN, "192.0.2.3", ct);

        var (items, total) = await repo.ListByUserAsync(alice.Id, 0, 10, ct);
        Assert.Equal(2, total);
        Assert.Equal(["192.0.2.3", "192.0.2.1"], items.Select(row => row.IpAddress));

        var (page, pageTotal) = await repo.ListByUserAsync(alice.Id, 1, 1, ct);
        Assert.Equal(2, pageTotal);
        Assert.Equal("192.0.2.1", Assert.Single(page).IpAddress);
    }
}
