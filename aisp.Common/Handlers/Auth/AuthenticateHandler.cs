using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Network;
using aisp.Network.Packets.Auth;
using Microsoft.Extensions.Logging;

namespace aisp.Common.Handlers.Auth;

public class AuthenticateHandler(
    IUserRepository userRepo,
    IUserAuditRepository userAudits,
    SharedState state,
    ILogger<AuthenticateHandler> logger
) : PacketHandlerBase<AuthenticateRequest, AuthenticateResponse>
{
    private readonly ILogger<AuthenticateHandler> _logger = logger;

    public override PacketType RequestType => PacketType.AuthenticateRequest;
    public override PacketType ResponseType => PacketType.AuthenticateResponse;
    public override ServerType ServerType => ServerType.Auth;

    public override async Task<AuthenticateResponse?> HandleAsync(
        AuthenticateRequest request,
        IPlayerSession session,
        CancellationToken ct = default
    )
    {
        _logger.LogInformation("Auth request: {Username}", request.Username);

        var user = await userRepo.GetByUsernameAsync(request.Username);

        if (user == null || !user.VerifyPassword(request.Password))
        {
            if (user == null)
            {
                _logger.LogWarning(
                    "Auth failed: Unknown user '{Username}' (accounts must be created via the web portal)",
                    request.Username
                );
            }
            else
            {
                _logger.LogWarning(
                    "Auth failed: Wrong password for user '{Username}'",
                    request.Username
                );
            }

            var failResp = new AuthenticateFailureResponse(AuthResponseResult.InvalidCredentials);
            await session.SendAsync(PacketType.AuthenticateFailureResponse, failResp.ToBytes(), ct);
            return null;
        }

        user =
            await UserModerationState.PrepareUserForGameLoginAsync(userRepo, user.Id, ct) ?? user;

        if (UserModerationState.IsCurrentlyBanned(user))
        {
            _logger.LogWarning(
                $"Auth rejected: User '{user.Username}' is banned. Reason: {user.BanReason}"
            );
            var banResp = new AuthenticateFailureResponse(AuthResponseResult.AccountBanned);
            await session.SendAsync(PacketType.AuthenticateFailureResponse, banResp.ToBytes(), ct);
            return null;
        }

        if (UserModerationState.IsCurrentlyKicked(user))
        {
            _logger.LogWarning(
                "Auth rejected: User '{Username}' is kicked until {KickedUntil}",
                user.Username,
                user.KickedUntil
            );
            var kickResp = new AuthenticateFailureResponse(AuthResponseResult.Failure);
            await session.SendAsync(PacketType.AuthenticateFailureResponse, kickResp.ToBytes(), ct);
            return null;
        }

        await userRepo.TouchLastLoggedInAsync(user.Id, ct);
        user.LastLoggedInAt = DateTime.UtcNow;
        await RecordLoginAsync(user.Id, session, ct);
        _logger.LogInformation(
            "User '{Username}' (ID: {UserId}) logged in from {IpAddress}",
            user.Username,
            user.Id,
            session.RemoteAddress ?? "unknown"
        );
        session.User = user;
        session.UserId = user.Id;
        session.Language = user.Language;
        state.DisconnectOtherConnectionsForUser(user.Id, session.ConnectionId);
        state.RegisterClient(ServerType.Auth, session);
        return new AuthenticateResponse((uint)user.Id);
    }

    private async Task RecordLoginAsync(int userId, IPlayerSession session, CancellationToken ct)
    {
        var ipAddress = session.RemoteAddress;
        if (string.IsNullOrWhiteSpace(ipAddress))
            return;

        try
        {
            await userAudits.RecordAsync(userId, UserAuditAction.LOGIN, ipAddress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to record login audit for user {UserId}", userId);
        }
    }
}
