namespace aisp.Network.Packets.Area;

public sealed class RoboGetObtainedSkillListRequest
    : IIncomingPacket<RoboGetObtainedSkillListRequest>
{
    public uint RoboId { get; init; }

    public static RoboGetObtainedSkillListRequest FromBytes(ReadOnlySpan<byte> data)
    {
        var reader = new PacketReader(data);
        return new RoboGetObtainedSkillListRequest { RoboId = reader.ReadUInt() };
    }
}
