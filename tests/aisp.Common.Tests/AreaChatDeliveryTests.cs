using aisp.Common.DAL.Entities;
using aisp.Common.Game;
using aisp.Common.Tests.Support;
using aisp.Network;

namespace aisp.Common.Tests;

public sealed class AreaChatDeliveryTests
{
    [Fact]
    public async Task SendAsync_ReachesOnlyPlayersOnThatMapAndChannel()
    {
        var state = new SharedState();
        var here = Register(state, userId: 1, mapId: 10990100, channelId: 1);
        var otherMap = Register(state, userId: 2, mapId: 10010100, channelId: 1);
        var otherChannel = Register(state, userId: 3, mapId: 10990100, channelId: 2);
        var areaOnly = new CapturingPlayerSession
        {
            User = new User { Id = 4, Username = "area" },
            UserId = 4,
            MapId = 10990100,
            ChannelId = 1,
        };
        state.RegisterClient(ServerType.Area, areaOnly);

        var delivered = await AreaChatDelivery.SendAsync(
            state,
            10990100,
            1,
            "Mod: hello",
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(1, delivered);
        Assert.Contains(here.Area.Sent, sent => sent.Type == PacketType.AvatarNotifyData);
        var packet = Assert.Single(
            here.Msg.Sent,
            sent => sent.Type == PacketType.TalkForwardNotify
        );
        var reader = new PacketReader(packet.Payload);
        Assert.Equal(AreaChatDelivery.AdminCharacterId, reader.ReadUInt());
        Assert.Equal(0u, reader.ReadUInt());
        Assert.Equal("Mod: hello", reader.ReadString("utf-8"));
        Assert.Empty(otherMap.Area.Sent);
        Assert.Empty(otherMap.Msg.Sent);
        Assert.Empty(otherChannel.Area.Sent);
        Assert.Empty(otherChannel.Msg.Sent);
        Assert.Empty(areaOnly.Sent);
    }

    [Fact]
    public async Task SendAsync_MyRoomReachesOnlyPlayersInThatRoom()
    {
        var state = new SharedState();
        var here = Register(state, userId: 1, mapId: MyRoomInfo.SixTatamiMapId, channelId: 1);
        var otherRoom = Register(state, userId: 2, mapId: MyRoomInfo.SixTatamiMapId, channelId: 1);
        here.Area.MyRoomId = 7;
        otherRoom.Area.MyRoomId = 8;

        var delivered = await AreaChatDelivery.SendAsync(
            state,
            MyRoomInfo.SixTatamiMapId,
            1,
            "room only",
            roomId: 7,
            ct: TestContext.Current.CancellationToken
        );

        Assert.Equal(1, delivered);
        Assert.Contains(here.Area.Sent, sent => sent.Type == PacketType.AvatarNotifyData);
        Assert.Contains(here.Msg.Sent, sent => sent.Type == PacketType.TalkForwardNotify);
        Assert.Empty(otherRoom.Area.Sent);
        Assert.Empty(otherRoom.Msg.Sent);
    }

    private static (CapturingPlayerSession Area, CapturingPlayerSession Msg) Register(
        SharedState state,
        int userId,
        uint mapId,
        int channelId
    )
    {
        var user = new User { Id = userId, Username = $"user{userId}" };
        var area = new CapturingPlayerSession
        {
            User = user,
            UserId = userId,
            MapId = mapId,
            ChannelId = channelId,
            CharacterId = (uint)(userId + 1000),
        };
        var msg = new CapturingPlayerSession { User = user, UserId = userId };
        state.RegisterClient(ServerType.Area, area);
        state.RegisterClient(ServerType.Msg, msg);
        return (area, msg);
    }
}
