using aisp.Network;
using aisp.Network.Data;
using aisp.Network.Packets.Area;
using aisp.Network.Packets.Msg;

namespace aisp.Common.Game;

/// <summary>
/// Delivers an admin chat line to players standing on one map and channel.
/// The client only draws normal chat (DistId 0) when the speaker avatar is already loaded.
/// The avatar is spawned at the origin, far below the ground, so its speech bubble stays off screen.
/// The chat line is sent on the msg connection after a short wait so the client has registered the speaker.
/// </summary>
public static class AreaChatDelivery
{
    public const int MaxMessageLength = 200;

    /// <summary>Same DistId the live client sends for ordinary chat.</summary>
    public const uint ChatDistId = 0;

    /// <summary>Object id of the spawned Admin avatar. Avoids a character already on the map.</summary>
    public const uint AdminCharacterId = 1;

    const uint FallbackCharacterId = 0x5FFF_0001;
    const uint ModelId = 1001021;
    const uint HairstyleId = 10920010;

    // Far enough below 0,0 that the speech bubble is not drawn.
    const float UndergroundY = -1_000_000f;
    static readonly TimeSpan SpawnSettleDelay = TimeSpan.FromMilliseconds(300);

    public static async Task<int> SendAsync(
        SharedState state,
        uint mapId,
        int channelId,
        string text,
        uint roomId = 0,
        CancellationToken ct = default
    )
    {
        var recipients = state
            .GetAreaSessions(mapId, channelId)
            .Where(area => area.IsAuthenticated && area.UserId > 0 && area.MyRoomId == roomId)
            .GroupBy(area => area.UserId)
            .Select(group => group.First())
            .Select(area => (Area: area, Msg: state.GetMsgSessionByUserId(area.UserId)))
            .Where(pair => pair.Msg is { IsAuthenticated: true })
            .ToArray();
        if (recipients.Length == 0)
            return 0;

        var senderId = recipients.Any(pair => pair.Area.CharacterId == AdminCharacterId)
            ? FallbackCharacterId
            : AdminCharacterId;
        var appear = BuildAppearPacket(mapId, channelId, senderId);
        var talk = new TalkForwardNotify(senderId, ChatDistId, text, 0).ToBytes();
        foreach (var (area, _) in recipients)
            await area.SendAsync(PacketType.AvatarNotifyData, appear, ct);

        // Area and Msg are separate sockets. A chat line that arrives first is dropped,
        // because DistId 0 is ignored until the speaker exists.
        await Task.Delay(SpawnSettleDelay, ct);

        foreach (var (_, msg) in recipients)
            await msg!.SendAsync(PacketType.TalkForwardNotify, talk, ct);

        return recipients.Length;
    }

    private static byte[] BuildAppearPacket(uint mapId, int channelId, uint senderId)
    {
        var chara = new CharaData(senderId, ModelId, "Admin")
        {
            NamePlate = UserRole.Admin.ToNamePlate(),
            Map = new CharacterMapData
            {
                ChannelId = checked((uint)channelId),
                MapId = mapId,
                MapSerialId = mapId,
                Movement = new MovementData(0, UndergroundY, 0, 0, MovementType.Stopped),
            },
        };
        chara.Visual.VisualId = senderId;
        chara.Visual.Gender = 1;
        chara.Visual.Face = 0;
        chara.Visual.Hairstyle = HairstyleId;
        chara.AddEquip(
            [
                new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.Shirt, 10100220),
                new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.LowerBody, 10200100),
                new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.Socks, 10400030),
                new CharacterEquipSlot((byte)CharacterEquipmentSlotIndex.Shoes, 10500070),
            ],
            ItemEntityMapper.ResolveEquipSocket
        );
        return new AvatarNotifyData(1, new AvatarData(senderId, chara)).ToBytes();
    }
}
