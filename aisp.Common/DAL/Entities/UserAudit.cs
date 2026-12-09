namespace aisp.Common.DAL.Entities;

public enum UserAuditAction
{
    LOGIN = 1,
}

/// <summary>One account event, such as a game-client login, kept for later review.</summary>
public sealed class UserAudit
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public User User { get; set; } = default!;
    public UserAuditAction Action { get; set; }

    /// <summary>Remote IP of the connection. IPv4 or IPv6, without a port.</summary>
    public string IpAddress { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}
