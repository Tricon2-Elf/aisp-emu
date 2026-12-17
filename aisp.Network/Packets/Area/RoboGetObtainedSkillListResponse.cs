namespace aisp.Network.Packets.Area;

/// <summary>
/// recv_get_obtained_skill_list_r: result, robo id, skill count, then that many skill ids.
/// The client rejects a count above 500.
/// </summary>
public sealed class RoboGetObtainedSkillListResponse(
    uint result,
    uint roboId,
    IReadOnlyList<uint>? skillIds = null
) : IOutgoingPacket
{
    public const int MaximumSkillCount = 500;

    public byte[] ToBytes()
    {
        var skills = skillIds ?? [];
        if (skills.Count > MaximumSkillCount)
            throw new InvalidOperationException(
                $"RoboGetObtainedSkillListResponse cannot contain more than {MaximumSkillCount} skills."
            );

        var writer = new PacketWriter();
        writer.Write(result);
        writer.Write(roboId);
        writer.Write((uint)skills.Count);
        foreach (var skillId in skills)
            writer.Write(skillId);
        return writer.ToBytes();
    }
}
