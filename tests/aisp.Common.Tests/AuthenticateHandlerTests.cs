using System.Buffers.Binary;
using System.Text;
using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Common.Handlers.Auth;
using aisp.Common.Localisation;
using aisp.Common.Tests.Support;
using aisp.Network;
using aisp.Network.Packets.Auth;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace aisp.Common.Tests;

public class AuthenticateHandlerTests
{
    [Fact]
    public async Task UnknownUser_SendsFailure_DoesNotCreateAccount()
    {
        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("newbie")).ReturnsAsync((User?)null);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession();
        var req = new AuthenticateRequest("newbie", "pw");

        var resp = await handler.HandleAsync(req, session, TestContext.Current.CancellationToken);

        Assert.Null(resp);
        Assert.Null(session.User);
        userRepo.Verify(r => r.AddAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Single(session.Sent);
        Assert.Equal(PacketType.AuthenticateFailureResponse, session.Sent[0].Type);
        Assert.Equal(
            (uint)AuthResponseResult.InvalidCredentials,
            BinaryPrimitives.ReadUInt32LittleEndian(session.Sent[0].Payload.AsSpan(0, 4))
        );
    }

    [Fact]
    public async Task WrongPassword_SendsFailure_DoesNotSetUser()
    {
        var user = new User { Id = 1, Username = "bob" };
        user.SetPassword("right");

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("bob")).ReturnsAsync(user);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession();
        var req = new AuthenticateRequest("bob", "wrong");

        var resp = await handler.HandleAsync(req, session, TestContext.Current.CancellationToken);

        Assert.Null(resp);
        Assert.Null(session.User);
        Assert.Single(session.Sent);
        Assert.Equal(PacketType.AuthenticateFailureResponse, session.Sent[0].Type);
        Assert.Equal(
            (uint)AuthResponseResult.InvalidCredentials,
            BinaryPrimitives.ReadUInt32LittleEndian(session.Sent[0].Payload.AsSpan(0, 4))
        );
    }

    [Fact]
    public async Task CorrectPassword_ReturnsSuccess()
    {
        var user = new User
        {
            Id = 3,
            Username = "alice",
            Language = GameLanguage.English,
        };
        user.SetPassword("ok");

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("alice")).ReturnsAsync(user);
        SetupLoginModerationMocks(userRepo, user);

        var state = new SharedState();
        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            state,
            NullLogger<AuthenticateHandler>.Instance
        );
        IPacketHandler wire = handler;
        var session = new CapturingPlayerSession();
        var w = new PacketWriter();
        w.Write("alice");
        w.Write("ok");

        await wire.HandleAsync(w.ToBytes(), session, TestContext.Current.CancellationToken);

        Assert.Equal(3, session.UserId);
        Assert.Equal(GameLanguage.English, session.Language);
        Assert.Contains(state.AuthClients, client => client.ConnectionId == session.ConnectionId);
        Assert.Single(session.Sent);
        Assert.Equal(PacketType.AuthenticateResponse, session.Sent[0].Type);
        Assert.Equal(
            3u,
            BinaryPrimitives.ReadUInt32LittleEndian(session.Sent[0].Payload.AsSpan(0, 4))
        );
    }

    [Fact]
    public async Task SuccessfulAuth_DropsExistingConnectionsForSameUser()
    {
        var user = new User { Id = 3, Username = "alice" };
        user.SetPassword("ok");
        user.Language = GameLanguage.English;

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("alice")).ReturnsAsync(user);
        SetupLoginModerationMocks(userRepo, user);

        var state = new SharedState();
        var staleAuth = new CapturingPlayerSession { UserId = 3, User = user };
        var staleMsg = new CapturingPlayerSession { UserId = 3, User = user };
        var staleArea = new CapturingPlayerSession
        {
            UserId = 3,
            User = user,
            CharacterId = 30,
        };
        state.RegisterClient(ServerType.Auth, staleAuth);
        state.RegisterClient(ServerType.Msg, staleMsg);
        state.RegisterClient(ServerType.Area, staleArea);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            state,
            NullLogger<AuthenticateHandler>.Instance
        );
        IPacketHandler wire = handler;
        var session = new CapturingPlayerSession();
        var w = new PacketWriter();
        w.Write("alice");
        w.Write("ok");

        await wire.HandleAsync(w.ToBytes(), session, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(
            state.AuthClients,
            client => client.ConnectionId == staleAuth.ConnectionId
        );
        Assert.DoesNotContain(
            state.MsgClients,
            client => client.ConnectionId == staleMsg.ConnectionId
        );
        Assert.Contains(state.AreaClients, client => client.ConnectionId == staleArea.ConnectionId);
        Assert.Contains(state.AuthClients, client => client.ConnectionId == session.ConnectionId);
    }

    [Fact]
    public async Task BannedUser_SendsAccountBanned_DoesNotSetUser()
    {
        var user = new User
        {
            Id = 5,
            Username = "banned",
            IsBanned = true,
            BanReason = "cheating",
        };
        user.SetPassword("pw");

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("banned")).ReturnsAsync(user);
        SetupLoginModerationMocks(userRepo, user);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession();
        var req = new AuthenticateRequest("banned", "pw");

        var resp = await handler.HandleAsync(req, session, TestContext.Current.CancellationToken);

        Assert.Null(resp);
        Assert.Null(session.User);
        Assert.Single(session.Sent);
        Assert.Equal(PacketType.AuthenticateFailureResponse, session.Sent[0].Type);
        Assert.Equal(
            (uint)AuthResponseResult.AccountBanned,
            BinaryPrimitives.ReadUInt32LittleEndian(session.Sent[0].Payload.AsSpan(0, 4))
        );
    }

    [Fact]
    public async Task KickedUser_SendsFailure_DoesNotSetUser()
    {
        var user = new User
        {
            Id = 6,
            Username = "kicked",
            KickedUntil = DateTime.UtcNow.AddMinutes(10),
        };
        user.SetPassword("pw");

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("kicked")).ReturnsAsync(user);
        SetupLoginModerationMocks(userRepo, user);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession();
        var req = new AuthenticateRequest("kicked", "pw");

        var resp = await handler.HandleAsync(req, session, TestContext.Current.CancellationToken);

        Assert.Null(resp);
        Assert.Null(session.User);
        Assert.Equal(
            (uint)AuthResponseResult.Failure,
            BinaryPrimitives.ReadUInt32LittleEndian(session.Sent[0].Payload.AsSpan(0, 4))
        );
    }

    [Fact]
    public async Task ExpiredBan_AllowsLogin()
    {
        var user = new User
        {
            Id = 7,
            Username = "expired",
            IsBanned = true,
            BannedUntil = DateTime.UtcNow.AddMinutes(-5),
        };
        user.SetPassword("pw");

        var refreshed = new User
        {
            Id = 7,
            Username = "expired",
            IsBanned = false,
        };
        refreshed.SetPassword("pw");

        var userRepo = new Mock<aisp.Common.DAL.Repositories.IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("expired")).ReturnsAsync(user);
        userRepo
            .Setup(r => r.ClearExpiredBanAsync(7, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        userRepo.Setup(r => r.GetById(7)).ReturnsAsync(refreshed);
        userRepo
            .Setup(r => r.TouchLastLoggedInAsync(7, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            EmptyUserAudits(),
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession();
        var req = new AuthenticateRequest("expired", "pw");

        var resp = await handler.HandleAsync(req, session, TestContext.Current.CancellationToken);

        Assert.NotNull(resp);
        Assert.Equal(7, session.UserId);
        Assert.NotNull(session.User);
    }

    [Fact]
    public async Task SuccessfulAuth_RecordsRemoteIp()
    {
        var user = new User { Id = 3, Username = "alice" };
        user.SetPassword("ok");

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(r => r.GetByUsernameAsync("alice")).ReturnsAsync(user);
        SetupLoginModerationMocks(userRepo, user);

        var userAudits = new Mock<IUserAuditRepository>();
        userAudits
            .Setup(r =>
                r.RecordAsync(
                    3,
                    UserAuditAction.LOGIN,
                    "203.0.113.8",
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);

        var handler = new AuthenticateHandler(
            userRepo.Object,
            userAudits.Object,
            new SharedState(),
            NullLogger<AuthenticateHandler>.Instance
        );
        var session = new CapturingPlayerSession { RemoteAddress = "203.0.113.8" };

        var resp = await handler.HandleAsync(
            new AuthenticateRequest("alice", "ok"),
            session,
            TestContext.Current.CancellationToken
        );

        Assert.NotNull(resp);
        userAudits.Verify(
            r =>
                r.RecordAsync(
                    3,
                    UserAuditAction.LOGIN,
                    "203.0.113.8",
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    private static IUserAuditRepository EmptyUserAudits()
    {
        var userAudits = new Mock<IUserAuditRepository>();
        userAudits
            .Setup(r =>
                r.RecordAsync(
                    It.IsAny<int>(),
                    It.IsAny<UserAuditAction>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Task.CompletedTask);
        return userAudits.Object;
    }

    private static void SetupLoginModerationMocks(
        Mock<aisp.Common.DAL.Repositories.IUserRepository> userRepo,
        User user
    )
    {
        userRepo
            .Setup(r => r.ClearExpiredBanAsync(user.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        userRepo.Setup(r => r.GetById(user.Id)).ReturnsAsync(user);
        userRepo
            .Setup(r => r.TouchLastLoggedInAsync(user.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }
}
