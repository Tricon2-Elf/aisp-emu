using aisp.Common.DAL;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Common.Handlers.Area;
using aisp.Common.Tests.Support;
using aisp.Network;
using aisp.Network.Data;
using aisp.Network.Packets.Area;

namespace aisp.Common.Tests;

public class AreaRoboPostCallStubHandlerTests
{
    [Fact]
    public async Task GetAiPaletteList_ReturnsFixed296BytePayload()
    {
        var handler = new AreaGetAiPaletteListHandler();
        var session = new CapturingPlayerSession { CharacterId = 1 };
        var writer = new PacketWriter();
        writer.Write(1u);

        await handler.HandleAsync(writer.ToBytes(), session, TestContext.Current.CancellationToken);

        var sent = Assert.Single(session.Sent);
        Assert.Equal(PacketType.GetAiPaletteListResponse, sent.Type);
        Assert.Equal(296, sent.Payload.Length);
        var reader = new PacketReader(sent.Payload);
        Assert.Equal(0u, reader.ReadUInt());
        Assert.Equal(1u, reader.ReadUInt());
    }

    [Fact]
    public async Task GetCosplayList_ReturnsEmptySuccess()
    {
        var handler = new AreaGetCosplayListHandler();
        var session = new CapturingPlayerSession { CharacterId = 1 };
        var writer = new PacketWriter();
        writer.Write(1u);

        await handler.HandleAsync(writer.ToBytes(), session, TestContext.Current.CancellationToken);

        var sent = Assert.Single(session.Sent);
        Assert.Equal(PacketType.GetCosplayListResponse, sent.Type);
        Assert.Equal(0x13CF, (int)sent.Type);
        var reader = new PacketReader(sent.Payload);
        Assert.Equal(0u, reader.ReadUInt());
        Assert.Equal(1u, reader.ReadUInt());
        Assert.Equal(0u, reader.ReadUInt());
    }

    [Fact]
    public async Task GetObtainedSkillList_ReturnsEmptySuccessForRequestedRobo()
    {
        var handler = new AreaRoboGetObtainedSkillListHandler();
        var session = new CapturingPlayerSession { CharacterId = 1 };
        var writer = new PacketWriter();
        writer.Write(1u);

        await handler.HandleAsync(writer.ToBytes(), session, TestContext.Current.CancellationToken);

        var sent = Assert.Single(session.Sent);
        Assert.Equal(PacketType.RoboGetObtainedSkillListResponse, sent.Type);
        Assert.Equal(12, sent.Payload.Length);
        var reader = new PacketReader(sent.Payload);
        Assert.Equal(0u, reader.ReadUInt());
        Assert.Equal(1u, reader.ReadUInt());
        Assert.Equal(0u, reader.ReadUInt());
    }

    [Fact]
    public async Task MoveRobo_BroadcastsMovementToAreaPeers()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        try
        {
            await TestDb.SeedCharacterAsync(options, 1, TestContext.Current.CancellationToken);
            await using (var seedDb = new MainContext(options))
            {
                var objectId = RoboRepository.GetObjectId(1, 1);
                var robo = new RoboData(
                    1,
                    new CharaData(objectId, 1_002_011, "Moving Robo"),
                    (uint)RoboState.Accompanying
                )
                {
                    OwnerAvatarId = 1,
                };
                await new RoboRepository(seedDb).UpsertAsync(
                    1,
                    robo,
                    TestContext.Current.CancellationToken
                );
            }

            var state = new SharedState();
            var session = new CapturingPlayerSession
            {
                CharacterId = 1,
                MapId = 40990200,
                ChannelId = 1,
            };
            var peer = new CapturingPlayerSession
            {
                CharacterId = 2,
                MapId = 40990200,
                ChannelId = 1,
            };
            state.RegisterClient(ServerType.Area, session);
            state.RegisterClient(ServerType.Area, peer);
            session.AccompanyingRoboIds.Add(1);

            await using var handlerDb = new MainContext(options);
            var handler = new AreaMoveRoboHandler(new RoboRepository(handlerDb), state);
            var payloadWriter = new PacketWriter();
            payloadWriter.Write(1u);
            payloadWriter.Write(
                new MovementData(123, 0, -170, 180, MovementType.Running).ToBytes()
            );
            payloadWriter.Write(
                new MovementData(124, 0, -171, 180, MovementType.Running).ToBytes()
            );

            await handler.HandleAsync(
                payloadWriter.ToBytes(),
                session,
                TestContext.Current.CancellationToken
            );

            Assert.Empty(session.Sent);
            var sent = Assert.Single(peer.Sent);
            Assert.Equal(PacketType.AvatarNotifyMove, sent.Type);
            var reader = new PacketReader(sent.Payload);
            Assert.Equal(2u, reader.ReadUInt());
            Assert.Equal(RoboRepository.GetObjectId(1, 1), reader.ReadUInt());
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task MoveRobo_InMyRoom_BroadcastsWithoutAccompanyingFlag()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        try
        {
            await TestDb.SeedCharacterAsync(options, 1, TestContext.Current.CancellationToken);
            await using (var seedDb = new MainContext(options))
            {
                var objectId = RoboRepository.GetObjectId(1, 1);
                await new RoboRepository(seedDb).UpsertAsync(
                    1,
                    new RoboData(1, new CharaData(objectId, 1_002_011, "Room Robo"))
                    {
                        OwnerAvatarId = 1,
                    },
                    TestContext.Current.CancellationToken
                );
            }

            var state = new SharedState();
            var owner = new CapturingPlayerSession
            {
                CharacterId = 1,
                MapId = MyRoomInfo.TwelveTatamiMapId,
                MyRoomId = 1,
                ChannelId = 1,
            };
            var visitor = new CapturingPlayerSession
            {
                CharacterId = 2,
                MapId = MyRoomInfo.TwelveTatamiMapId,
                MyRoomId = 1,
                ChannelId = 1,
            };
            state.RegisterClient(ServerType.Area, owner);
            state.RegisterClient(ServerType.Area, visitor);

            await using var handlerDb = new MainContext(options);
            var handler = new AreaMoveRoboHandler(new RoboRepository(handlerDb), state);
            var payloadWriter = new PacketWriter();
            payloadWriter.Write(1u);
            payloadWriter.Write(new MovementData(10, 0, -20, 90, MovementType.Walking).ToBytes());
            payloadWriter.Write(new MovementData(11, 0, -21, 90, MovementType.Walking).ToBytes());

            await handler.HandleAsync(
                payloadWriter.ToBytes(),
                owner,
                TestContext.Current.CancellationToken
            );

            var sent = Assert.Single(visitor.Sent);
            Assert.Equal(PacketType.AvatarNotifyMove, sent.Type);
            var reader = new PacketReader(sent.Payload);
            Assert.Equal(2u, reader.ReadUInt());
            Assert.Equal(RoboRepository.GetObjectId(1, 1), reader.ReadUInt());
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task RoboAiscriptEnd_ParsesWithoutResponse()
    {
        var handler = new AreaRoboAiscriptEndHandler();
        var session = new CapturingPlayerSession { CharacterId = 1 };
        var writer = new PacketWriter();
        writer.Write(1u);

        await handler.HandleAsync(writer.ToBytes(), session, TestContext.Current.CancellationToken);
        Assert.Empty(session.Sent);
    }
}
