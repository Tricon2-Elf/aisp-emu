using aisp.Common.Game;
using aisp.Network;
using aisp.Network.Packets.Area;

namespace aisp.Common.Handlers.Area;

public class AreaRoboGetObtainedSkillListHandler : IPacketHandler, IRequiresAuthenticatedSession
{
    public PacketType RequestType => PacketType.RoboGetObtainedSkillListRequest;
    public PacketType ResponseType => PacketType.RoboGetObtainedSkillListResponse;
    public ServerType ServerType => ServerType.Area;

    public async Task HandleAsync(
        ReadOnlyMemory<byte> payload,
        IPlayerSession session,
        CancellationToken ct = default
    )
    {
        var request = RoboGetObtainedSkillListRequest.FromBytes(payload.Span);
        await session.SendAsync(
            ResponseType,
            new RoboGetObtainedSkillListResponse(0, request.RoboId).ToBytes(),
            ct
        );
    }
}
