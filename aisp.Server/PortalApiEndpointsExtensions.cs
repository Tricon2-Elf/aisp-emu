using System.Text;
using aisp.Common;
using aisp.Common.DAL;
using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Common.Localisation;
using aisp.Common.Services;
using aisp.Network;
using aisp.Portal;
using aisp.Server.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace aisp.Server;

internal static class PortalApiEndpointsExtensions
{
    internal static WebApplication MapPortalBackendApiEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth/portal")
            .WithTags("Portal Auth API")
            .AddEndpointFilter<PortalApiEndpointFilter>();
        var msg = app.MapGroup("/api/msg/portal")
            .WithTags("Portal Msg API")
            .AddEndpointFilter<PortalApiEndpointFilter>();
        var area = app.MapGroup("/api/area/portal")
            .WithTags("Portal Area API")
            .AddEndpointFilter<PortalApiEndpointFilter>();

        auth.MapPost("/register", RegisterAsync);
        auth.MapPost("/session", LoginAsync);
        auth.MapGet("/users", ListUsersAsync);
        auth.MapGet("/users/{userId:int}", GetUserAsync);
        auth.MapGet("/users/{userId:int}/audits", GetUserAuditsAsync);
        auth.MapPost("/users/{userId:int}/ban", BanAsync);
        auth.MapPost("/users/{userId:int}/kick", KickAsync);
        auth.MapPost("/users/{userId:int}/unban", UnbanAsync);
        auth.MapPost("/users/{userId:int}/role", SetRoleAsync);
        auth.MapPost("/users/{userId:int}/password", SetPasswordAsync);
        auth.MapPost("/users/{userId:int}/password/change", ChangePasswordAsync);
        auth.MapPost(
            "/users/{userId:int}/disconnect",
            (int userId, ServerTypeSessionService sessions, CancellationToken ct) =>
                DisconnectAsync(userId, ServerType.Auth, sessions, ct)
        );

        msg.MapPost(
            "/users/{userId:int}/disconnect",
            (int userId, ServerTypeSessionService sessions, CancellationToken ct) =>
                DisconnectAsync(userId, ServerType.Msg, sessions, ct)
        );
        msg.MapGet("/users/{userId:int}/chat", GetUserChatAsync);
        msg.MapGet("/areas", ListAreasAsync);
        msg.MapGet("/areas/chat", GetAreaChatAsync);
        msg.MapPost("/areas/chat", SendAreaChatAsync);
        msg.MapGet("/reports", ListReportsAsync);
        msg.MapGet("/reports/{id:long}", GetReportAsync);
        msg.MapPost("/reports/{id:long}/resolve", ResolveReportAsync);
        area.MapGet("/users/{userId:int}/account", GetAccountAsync);
        area.MapPost("/users/{userId:int}/language", SetPreferredLanguageAsync);
        area.MapPost(
            "/users/{userId:int}/characters/{characterId:int}/robos/{roboId:int}/reset",
            ResetRoboAsync
        );
        area.MapPost("/users/summaries", GetSummariesAsync);
        area.MapGet("/users/online-ids", GetOnlineUserIds);
        area.MapPost(
            "/users/{userId:int}/disconnect",
            (int userId, ServerTypeSessionService sessions, CancellationToken ct) =>
                DisconnectAsync(userId, ServerType.Area, sessions, ct)
        );
        return app;
    }

    private static async Task<IResult> RegisterAsync(
        RegisterPortalAccountRequest request,
        IUserRepository users,
        IOptions<PortalOptions> portalOptions,
        IWordFilter wordFilter,
        CancellationToken ct
    )
    {
        if (!portalOptions.Value.AllowRegistration)
            return TypedResults.NotFound();

        var username = request.Username.Trim();
        if (
            !IsValidUsername(username)
            || string.IsNullOrWhiteSpace(request.Password)
            || request.Password != request.ConfirmPassword
            || request.Password.Length is < 8 or > 128
        )
            return TypedResults.BadRequest(new PortalErrorDto("Invalid registration details."));
        if (wordFilter.ContainsBlockedWord(WordFilterLevel.Complete, username))
            return TypedResults.BadRequest(new PortalErrorDto("That username is not allowed."));
        if (await users.GetByUsernameAsync(username) is not null)
            return TypedResults.Conflict(new PortalErrorDto("Username already exists."));

        await users.AddAsync(username, request.Password);
        var user = await users.GetByUsernameAsync(username);
        if (user is null)
            return TypedResults.Problem(
                "Account creation failed.",
                statusCode: StatusCodes.Status500InternalServerError
            );

        await UserRoleBootstrapService.PromoteIfListedAsync(
            users,
            username,
            portalOptions.Value.AdminUsernames,
            ct
        );
        user = await users.GetById(user.Id) ?? user;

        await users.TouchLastLoggedInAsync(user.Id, ct);
        return TypedResults.Ok(new PortalIdentityDto(user.Id, user.Username, user.Role));
    }

    private static async Task<IResult> LoginAsync(
        PortalLoginRequest request,
        IUserRepository users,
        IOptions<PortalOptions> portalOptions,
        ILoggerFactory loggerFactory,
        CancellationToken ct
    )
    {
        var user = await users.AuthenticateAsync(request.Username, request.Password);
        if (user is null)
        {
            loggerFactory
                .CreateLogger("PortalAuthApi")
                .LogInformation(
                    "Portal login rejected for {Username}: invalid credentials",
                    request.Username
                );
            return TypedResults.Unauthorized();
        }

        user = await UserModerationState.PrepareUserForGameLoginAsync(users, user.Id, ct) ?? user;

        if (UserModerationState.IsCurrentlyBanned(user))
        {
            loggerFactory
                .CreateLogger("PortalAuthApi")
                .LogInformation(
                    "Portal login rejected for {Username}: account is banned",
                    user.Username
                );
            return TypedResults.Unauthorized();
        }

        await UserRoleBootstrapService.PromoteIfListedAsync(
            users,
            user.Username,
            portalOptions.Value.AdminUsernames,
            ct
        );
        user = await users.GetById(user.Id) ?? user;

        await users.TouchLastLoggedInAsync(user.Id, ct);
        return TypedResults.Ok(new PortalIdentityDto(user.Id, user.Username, user.Role));
    }

    private static async Task<IResult> ListUsersAsync(
        string? search,
        int? skip,
        int? take,
        bool? all,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var returnAll = all == true;
        var actualSkip = returnAll ? 0 : Math.Max(skip ?? 0, 0);
        var actualTake = returnAll ? int.MaxValue : Math.Clamp(take ?? 50, 1, 100);
        var result = await users.GetAllAsync(search, actualSkip, actualTake);
        var total = await users.CountAsync(search);
        return TypedResults.Ok(new PortalUserPageDto(result.Select(MapSummary).ToArray(), total));
    }

    private static async Task<IResult> GetUserAsync(
        int userId,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var user = await users.GetById(userId);
        return user is null
            ? TypedResults.NotFound(new PortalErrorDto("User not found."))
            : TypedResults.Ok(MapDetail(user));
    }

    private static async Task<IResult> BanAsync(
        int userId,
        PortalBanRequest request,
        ModerationService moderation,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var target = await users.GetById(userId);
        if (target is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var (error, _) = await moderation.BanAsync(
            request.ActorUserId,
            target.Username,
            request.Days,
            request.Reason,
            ct: ct
        );
        return MapModerationResult(error);
    }

    private static async Task<IResult> KickAsync(
        int userId,
        PortalKickRequest request,
        ModerationService moderation,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var target = await users.GetById(userId);
        if (target is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var (error, _) = await moderation.KickAsync(
            request.ActorUserId,
            target.Username,
            request.Minutes,
            request.Reason,
            ct: ct
        );
        return MapModerationResult(error);
    }

    private static async Task<IResult> UnbanAsync(
        int userId,
        PortalActorRequest request,
        ModerationService moderation,
        IUserRepository users,
        CancellationToken ct
    )
    {
        var target = await users.GetById(userId);
        if (target is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var error = await moderation.UnbanAsync(request.ActorUserId, target.Username, ct: ct);
        return MapModerationResult(error);
    }

    private static async Task<IResult> SetRoleAsync(
        int userId,
        PortalSetRoleRequest request,
        ModerationService moderation,
        IUserRepository users,
        CancellationToken ct
    )
    {
        if (await users.GetById(userId) is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var error = await moderation.SetRoleAsync(request.ActorUserId, userId, request.Role, ct);
        return MapModerationResult(error);
    }

    private static IResult MapModerationResult(ModerationError error) =>
        error switch
        {
            ModerationError.None => TypedResults.NoContent(),
            ModerationError.TargetNotFound => TypedResults.NotFound(
                new PortalErrorDto("User not found.")
            ),
            ModerationError.PermissionDenied => TypedResults.Forbid(),
            ModerationError.CannotTargetSelf => TypedResults.BadRequest(
                new PortalErrorDto("You cannot target yourself.")
            ),
            ModerationError.AlreadyModerator => TypedResults.BadRequest(
                new PortalErrorDto("That player is already staff.")
            ),
            ModerationError.NotModerator => TypedResults.BadRequest(
                new PortalErrorDto("That player is not a Moderator.")
            ),
            ModerationError.InvalidRoleChange => TypedResults.BadRequest(
                new PortalErrorDto("Invalid role change.")
            ),
            _ => TypedResults.BadRequest(new PortalErrorDto("Moderation action failed.")),
        };

    private static async Task<IResult> SetPasswordAsync(
        int userId,
        PortalSetPasswordRequest request,
        ModerationService moderation,
        CancellationToken ct
    )
    {
        if (!IsValidPassword(request.NewPassword, request.ConfirmPassword))
            return TypedResults.BadRequest(
                new PortalErrorDto(
                    "The new password must be 8 to 128 characters and both entries must match."
                )
            );

        var error = await moderation.ResetPasswordAsync(
            request.ActorUserId,
            userId,
            request.NewPassword,
            ct
        );
        if (error == ModerationError.TargetNotFound)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));
        if (error != ModerationError.None)
            return MapModerationResult(error);

        return TypedResults.NoContent();
    }

    private static async Task<IResult> ChangePasswordAsync(
        int userId,
        PortalChangePasswordRequest request,
        IUserRepository users,
        CancellationToken ct
    )
    {
        if (
            !IsValidPassword(request.NewPassword, request.ConfirmPassword)
            || string.IsNullOrWhiteSpace(request.CurrentPassword)
        )
            return TypedResults.BadRequest(
                new PortalErrorDto(
                    "The new password must be 8 to 128 characters and both entries must match."
                )
            );

        var user = await users.GetById(userId);
        if (user is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));
        if (!user.VerifyPassword(request.CurrentPassword))
            return Results.Json(
                new PortalErrorDto("The current password is incorrect."),
                statusCode: StatusCodes.Status401Unauthorized
            );
        if (user.VerifyPassword(request.NewPassword))
            return TypedResults.BadRequest(
                new PortalErrorDto("The new password must be different from the current password.")
            );

        await users.UpdatePasswordAsync(userId, request.NewPassword);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> DisconnectAsync(
        int userId,
        ServerType serverType,
        ServerTypeSessionService sessions,
        CancellationToken ct
    ) =>
        TypedResults.Ok(
            new PortalDisconnectResultDto(
                await sessions.DisconnectUserAsync(userId, serverType, ct)
            )
        );

    private static async Task<IResult> GetAccountAsync(
        int userId,
        MainContext db,
        ITextLocaliser localiser,
        CancellationToken ct
    )
    {
        var user = await db
            .Users.AsNoTracking()
            .Include(u => u.StorageItems)
                .ThenInclude(item => item.Item)
            .Include(u => u.Characters)
                .ThenInclude(character => character.Inventory)
                    .ThenInclude(item => item.Item)
            .Include(u => u.Characters)
                .ThenInclude(character => character.Equipment)
                    .ThenInclude(item => item.Item)
            .Include(u => u.Characters)
                .ThenInclude(character => character.Robos)
                    .ThenInclude(robo => robo.Equipment)
            .SingleOrDefaultAsync(user => user.Id == userId, ct);
        if (user is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var roboItemIds = user
            .Characters.SelectMany(character => character.Robos)
            .SelectMany(robo => robo.Equipment)
            .Select(item => (int)item.ItemId)
            .Where(itemId => itemId != 0)
            .Distinct()
            .ToArray();
        var roboItems = await db
            .Items.AsNoTracking()
            .Where(item => roboItemIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, item => (item.Name, item.Socket, item.IconId), ct);
        return TypedResults.Ok(MapAccount(user, roboItems, localiser));
    }

    private static async Task<IResult> SetPreferredLanguageAsync(
        int userId,
        PortalChangeLanguageRequest request,
        IUserRepository users,
        CancellationToken ct
    )
    {
        if (!GameLanguages.TryParse(request.PreferredLanguage, out var language))
            return TypedResults.BadRequest(new PortalErrorDto("Unsupported language."));

        var user = await users.GetById(userId);
        if (user is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        await users.SetLanguageAsync(userId, language, ct);
        return TypedResults.Ok(new PortalChangeLanguageRequest(language.ToTag()));
    }

    private static async Task<IResult> ResetRoboAsync(
        int userId,
        int characterId,
        int roboId,
        PortalResetRoboRequest request,
        MainContext db,
        IRoboRepository roboRepository,
        IWordFilter wordFilter,
        CancellationToken ct
    )
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 37)
            return TypedResults.BadRequest(
                new PortalErrorDto("Doll name must be between 1 and 37 characters.")
            );
        if (wordFilter.ContainsBlockedWord(WordFilterLevel.Complete, name))
            return TypedResults.BadRequest(new PortalErrorDto("That doll name is not allowed."));

        if (
            !TryParseResetPersonality(request.Personality, out var personality)
            || personality is not (CharadollPersonality.Active or CharadollPersonality.Quiet)
        )
            return TypedResults.BadRequest(
                new PortalErrorDto("Personality must be Active or Quiet.")
            );

        var ownsCharacter = await db
            .Characters.AsNoTracking()
            .AnyAsync(character => character.Id == characterId && character.UserId == userId, ct);
        if (!ownsCharacter)
            return TypedResults.NotFound(new PortalErrorDto("Character not found."));

        if (roboId is < 1 or > 10)
            return TypedResults.NotFound(new PortalErrorDto("Doll not found."));

        var reset = await roboRepository.ResetEquipmentAndRenameAsync(
            characterId,
            (uint)roboId,
            name,
            personality,
            ct
        );
        if (!reset)
            return TypedResults.NotFound(new PortalErrorDto("Doll not found."));

        return TypedResults.NoContent();
    }

    private static bool TryParseResetPersonality(
        string? value,
        out CharadollPersonality personality
    )
    {
        personality = CharadollPersonality.None;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (string.Equals(value, "Active", StringComparison.OrdinalIgnoreCase))
        {
            personality = CharadollPersonality.Active;
            return true;
        }
        if (string.Equals(value, "Quiet", StringComparison.OrdinalIgnoreCase))
        {
            personality = CharadollPersonality.Quiet;
            return true;
        }
        return false;
    }

    private static IResult GetOnlineUserIds(SharedState state)
    {
        // Same presence rule as summaries: authenticated Area or Msg session with a character.
        var onlineUserIds = state
            .GetServerClients(ServerType.Area)
            .Concat(state.GetServerClients(ServerType.Msg))
            .Where(session =>
                session.IsAuthenticated && session.UserId != 0 && session.CharacterId != 0
            )
            .Select(session => session.UserId)
            .Distinct()
            .OrderBy(userId => userId)
            .ToArray();
        return TypedResults.Ok<IReadOnlyList<int>>(onlineUserIds);
    }

    private static async Task<IResult> GetSummariesAsync(
        PortalUserIdsRequest request,
        MainContext db,
        SharedState state,
        CancellationToken ct
    )
    {
        var ids = request.UserIds.Distinct().ToArray();
        if (ids.Length == 0)
            return TypedResults.BadRequest(new PortalErrorDto("At least one user ID is required."));

        var areaSessions = state
            .GetServerClients(ServerType.Area)
            .Where(session => session.IsAuthenticated && session.CharacterId != 0)
            .GroupBy(session => session.CharacterId)
            .ToDictionary(group => group.Key, group => group.First());
        var msgCharacterIds = state
            .GetServerClients(ServerType.Msg)
            .Where(session => session.IsAuthenticated && session.CharacterId != 0)
            .Select(session => session.CharacterId)
            .ToHashSet();
        var mapIds = areaSessions
            .Values.Select(session => (long)session.MapId)
            .Distinct()
            .ToArray();
        var maps = await db
            .Maps.AsNoTracking()
            .Where(map => mapIds.Contains(map.MapId))
            .ToDictionaryAsync(map => map.MapId, map => map.Name, ct);
        var roomIds = areaSessions
            .Values.Where(session => MyRoomInfo.IsMyRoomMap(session.MapId) && session.MyRoomId != 0)
            .Select(session => checked((int)session.MyRoomId))
            .Distinct()
            .ToArray();
        var rooms = await db
            .Rooms.AsNoTracking()
            .Where(room => roomIds.Contains(room.Id))
            .ToDictionaryAsync(room => room.Id, room => room.Name, ct);

        string ResolveLocation(int characterId)
        {
            if (!areaSessions.TryGetValue((uint)characterId, out var session))
                return msgCharacterIds.Contains((uint)characterId) ? "Character select" : "—";
            if (
                MyRoomInfo.IsMyRoomMap(session.MapId) && session.MyRoomId is > 0 and <= int.MaxValue
            )
            {
                var roomId = (int)session.MyRoomId;
                var roomName = rooms.GetValueOrDefault(roomId, "MYROOM");
                return $"{roomName}({roomId})";
            }

            return maps.GetValueOrDefault(session.MapId, $"Map {session.MapId}");
        }

        // Presence is complete above; batch only the DB user/character load (Contains size limit).
        var summaries = new List<PortalCharacterRoboSummaryDto>(ids.Length);
        foreach (var batch in ids.Chunk(100))
        {
            var users = await db
                .Users.AsNoTracking()
                .Where(user => batch.Contains(user.Id))
                .Include(user => user.Characters)
                    .ThenInclude(character => character.Robos)
                .ToListAsync(ct);
            summaries.AddRange(
                users.Select(user => new PortalCharacterRoboSummaryDto(
                    user.Id,
                    user.Characters.Select(character => new PortalCharacterRoboEntryDto(
                            character.Id,
                            character.Name,
                            character.Robos.Count,
                            areaSessions.ContainsKey((uint)character.Id)
                                || msgCharacterIds.Contains((uint)character.Id),
                            ResolveLocation(character.Id)
                        ))
                        .ToArray()
                ))
            );
        }

        return TypedResults.Ok<IReadOnlyList<PortalCharacterRoboSummaryDto>>(summaries);
    }

    private static PortalUserSummaryDto MapSummary(User user) =>
        new(
            user.Id,
            user.Username,
            user.Role,
            UserModerationState.IsCurrentlyBanned(user),
            user.CreatedAt,
            user.Characters.Count,
            user.Characters.Select(character => character.Name).ToArray()
        );

    private static PortalUserDetailDto MapDetail(User user) =>
        new(
            user.Id,
            user.Username,
            user.Role,
            UserModerationState.IsCurrentlyBanned(user),
            user.BanReason,
            user.CreatedAt,
            user.LastLoggedInAt,
            user.BannedAt,
            user.BannedUntil,
            user.KickedUntil
        );

    private static async Task<IResult> GetUserAuditsAsync(
        int userId,
        int? skip,
        int? take,
        IUserRepository users,
        IUserAuditRepository audits,
        CancellationToken ct
    )
    {
        if (await users.GetById(userId) is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var pageSize = Math.Clamp(
            take ?? UserAuditRepository.MaxPageSize,
            1,
            UserAuditRepository.MaxPageSize
        );
        var offset = Math.Max(skip ?? 0, 0);
        var (items, total) = await audits.ListByUserAsync(userId, offset, pageSize, ct);
        return TypedResults.Ok(
            new PortalUserAuditPageDto(
                items
                    .Select(row => new PortalUserAuditDto(
                        row.Id,
                        row.Action.ToString(),
                        row.IpAddress,
                        row.CreatedAt
                    ))
                    .ToArray(),
                total
            )
        );
    }

    private static async Task<IResult> GetUserChatAsync(
        int userId,
        int? skip,
        int? take,
        IUserRepository users,
        IChatLogRepository chatLog,
        CancellationToken ct
    )
    {
        if (await users.GetById(userId) is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));

        var pageSize = Math.Clamp(take ?? 50, 1, 50);
        var offset = Math.Max(skip ?? 0, 0);
        var (items, total) = await chatLog.ListAsync(
            userId: userId,
            skip: offset,
            take: pageSize,
            ct: ct
        );
        return TypedResults.Ok(new PortalChatPageDto(items.Select(MapChat).ToArray(), total));
    }

    private static async Task<IResult> ListAreasAsync(
        MainContext db,
        SharedState state,
        CancellationToken ct
    )
    {
        var sessions = state
            .GetServerClients(ServerType.Area)
            .Where(session =>
                session.IsAuthenticated
                && session.UserId > 0
                && session.MapId > 0
                && session.ChannelId is 0 or 1
            )
            .ToArray();
        var maps = await db
            .Maps.AsNoTracking()
            .OrderBy(map => map.Island)
            .ThenBy(map => map.Name)
            .ThenBy(map => map.MapId)
            .ToListAsync(ct);
        var catalog = maps.ToDictionary(map => map.MapId);
        var roomIds = sessions
            .Where(session => MyRoomInfo.IsMyRoomMap(session.MapId) && session.MyRoomId != 0)
            .Select(session => checked((int)session.MyRoomId))
            .Distinct()
            .ToArray();
        var rooms =
            roomIds.Length == 0
                ? []
                : await db
                    .Rooms.AsNoTracking()
                    .Include(room => room.OwnerCharacter)
                    .Where(room => roomIds.Contains(room.Id))
                    .ToListAsync(ct);
        var roomsById = rooms.ToDictionary(room => room.Id);
        var options = sessions
            .GroupBy(session =>
                (
                    MapId: (long)session.MapId,
                    RoomId: MyRoomInfo.IsMyRoomMap(session.MapId) ? session.MyRoomId : 0u
                )
            )
            .Select(group =>
            {
                catalog.TryGetValue(group.Key.MapId, out var map);
                var count = group.Select(session => session.UserId).Distinct().Count();
                if (group.Key.RoomId == 0)
                {
                    if (map is null)
                        return null;
                    return new PortalMapOptionDto(
                        checked((uint)group.Key.MapId),
                        map.Island,
                        map.Name,
                        count,
                        RoomId: 0
                    );
                }

                roomsById.TryGetValue(checked((int)group.Key.RoomId), out var room);
                var roomName = string.IsNullOrWhiteSpace(room?.Name)
                    ? "My Room"
                    : room!.Name.Trim();
                var owner = room?.OwnerCharacter?.Name?.Trim();
                var label = string.IsNullOrWhiteSpace(owner) ? roomName : $"{owner}: {roomName}";
                return new PortalMapOptionDto(
                    checked((uint)group.Key.MapId),
                    string.IsNullOrWhiteSpace(map?.Name) ? "My Room" : map!.Name,
                    label,
                    count,
                    group.Key.RoomId
                );
            })
            .Where(option => option is not null)
            .Select(option => option!)
            .ToArray();
        var duplicateLabels = options
            .GroupBy(option => (option.Island, option.Name))
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        options = options
            .Select(option =>
                option.RoomId > 0 && duplicateLabels.Contains((option.Island, option.Name))
                    ? option with
                    {
                        Name = $"{option.Name} #{option.RoomId}",
                    }
                    : option
            )
            .OrderBy(option => option.Island)
            .ThenBy(option => option.Name)
            .ThenBy(option => option.MapId)
            .ThenBy(option => option.RoomId)
            .ToArray();
        var channels = await db
            .Channels.AsNoTracking()
            .OrderBy(channel => channel.ChannelNum)
            .ToListAsync(ct);
        return TypedResults.Ok(
            new PortalAreaOptionsDto(
                options,
                channels.Select(channel => new PortalChannelOptionDto(channel.ChannelNum)).ToArray()
            )
        );
    }

    private static async Task<IResult> GetAreaChatAsync(
        uint? mapId,
        int? channelId,
        long? afterId,
        int? take,
        uint? roomId,
        MainContext db,
        SharedState state,
        IChatLogRepository chatLog,
        CancellationToken ct
    )
    {
        if (mapId is not uint selectedMap || channelId is not int selectedChannel)
            return TypedResults.BadRequest(new PortalErrorDto("Choose a map and channel."));
        if (!await AreaExistsAsync(db, selectedMap, selectedChannel, ct))
            return TypedResults.BadRequest(
                new PortalErrorDto("That map or channel does not exist.")
            );

        var pageSize = Math.Clamp(take ?? 80, 1, 100);
        var room = roomId is > 0 ? roomId : null;
        var messages = await chatLog.ListPublicOnMapAsync(
            selectedMap,
            selectedChannel,
            pageSize,
            afterId,
            room,
            ct
        );
        var players = ListPlayers(state, selectedMap, selectedChannel, roomId ?? 0);
        return TypedResults.Ok(
            new PortalAreaChatPageDto(
                messages.Select(MapAreaChat).ToArray(),
                players.Length,
                players
            )
        );
    }

    private static async Task<IResult> SendAreaChatAsync(
        PortalSendAreaChatRequest request,
        MainContext db,
        SharedState state,
        IUserRepository users,
        IChatLogRepository chatLog,
        ILoggerFactory loggerFactory,
        CancellationToken ct
    )
    {
        if (request.ActorUserId <= 0)
            return TypedResults.BadRequest(new PortalErrorDto("Invalid actor user id."));

        var actor = await users.GetById(request.ActorUserId);
        if (actor is null)
            return TypedResults.NotFound(new PortalErrorDto("User not found."));
        if (!actor.Role.HasPortalAccess())
            return TypedResults.Json(
                new PortalErrorDto("Only staff can send area chat."),
                statusCode: StatusCodes.Status403Forbidden
            );
        if (!await AreaExistsAsync(db, request.MapId, request.ChannelId, ct))
            return TypedResults.BadRequest(
                new PortalErrorDto("That map or channel does not exist.")
            );

        var message = NormalizeChatMessage(request.Message);
        if (string.IsNullOrWhiteSpace(message))
            return TypedResults.BadRequest(new PortalErrorDto("Message is required."));
        if (message.Contains('\0') || message.Length > AreaChatDelivery.MaxMessageLength)
            return TypedResults.BadRequest(new PortalErrorDto("Message is too long."));

        var speaker = $"Admin({actor.Id})";
        if (Encoding.UTF8.GetByteCount(message) > SystemNotice.MaxLineBytes)
            return TypedResults.BadRequest(new PortalErrorDto("Message is too long."));

        var row = new ChatMessage
        {
            Kind = ChatLogKind.Public,
            UserId = actor.Id,
            CharacterId = 0,
            CharacterName = speaker,
            Message = message,
            DistId = AreaChatDelivery.ChatDistId,
            MapId = request.MapId,
            ChannelId = request.ChannelId,
            MyRoomId = request.RoomId > 0 ? request.RoomId : null,
        };
        await chatLog.AddAsync(row, ct);

        var delivered = await AreaChatDelivery.SendAsync(
            state,
            request.MapId,
            request.ChannelId,
            message,
            request.RoomId,
            ct
        );
        loggerFactory
            .CreateLogger("PortalAreaChat")
            .LogInformation(
                "Portal staff {UserId} sent area chat on map {MapId} channel {ChannelId} room {RoomId} to {Delivered} players",
                actor.Id,
                request.MapId,
                request.ChannelId,
                request.RoomId,
                delivered
            );
        return TypedResults.Ok(new PortalSendAreaChatResultDto(row.Id, delivered));
    }

    private static async Task<bool> AreaExistsAsync(
        MainContext db,
        uint mapId,
        int channelId,
        CancellationToken ct
    )
    {
        if (mapId == 0 || channelId <= 0)
            return false;
        var mapExists = await db.Maps.AsNoTracking().AnyAsync(map => map.MapId == (long)mapId, ct);
        if (!mapExists)
            return false;
        return await db
            .Channels.AsNoTracking()
            .AnyAsync(channel => channel.ChannelNum == channelId, ct);
    }

    private static PortalAreaPlayerDto[] ListPlayers(
        SharedState state,
        uint mapId,
        int channelId,
        uint roomId
    ) =>
        state
            .GetAreaSessions(mapId, channelId)
            .Where(session =>
                session.IsAuthenticated && session.UserId > 0 && session.MyRoomId == roomId
            )
            .GroupBy(session => session.UserId)
            .Select(group => group.First())
            .Select(session => new PortalAreaPlayerDto(session.UserId, PlayerName(session)))
            .OrderBy(player => player.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string PlayerName(IPlayerSession session)
    {
        var character = session.Character?.Name?.Trim();
        if (!string.IsNullOrWhiteSpace(character))
            return character;
        var username = session.User?.Username?.Trim();
        return string.IsNullOrWhiteSpace(username) ? $"User {session.UserId}" : username;
    }

    private static string NormalizeChatMessage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        var collapsed = string.Join(
            ' ',
            raw.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
        );
        return collapsed.Trim();
    }

    private static PortalAreaChatMessageDto MapAreaChat(ChatMessage row) =>
        new(
            row.Id,
            row.UserId,
            row.CharacterId,
            row.CharacterId == 0 ? $"Admin({row.UserId})" : row.CharacterName,
            row.Message,
            row.Rejected,
            row.Toxicity,
            row.CreatedAt
        );

    private static PortalChatMessageDto MapChat(ChatMessage row) =>
        new(
            row.Id,
            row.Kind.ToString(),
            row.CharacterId,
            row.CharacterName,
            row.Message,
            row.CircleId,
            row.MapId,
            row.ChannelId,
            row.Rejected,
            row.Toxicity,
            row.ToxicityReason,
            row.CreatedAt
        );

    private static async Task<IResult> ListReportsAsync(
        string? status,
        int? skip,
        int? take,
        IReportTicketRepository reports,
        CancellationToken ct
    )
    {
        ReportTicketStatus? filter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ReportTicketStatus>(status, ignoreCase: true, out var parsed))
                return TypedResults.BadRequest(new PortalErrorDto("Invalid report status."));
            filter = parsed;
        }
        else
        {
            filter = ReportTicketStatus.Open;
        }

        var pageSize = Math.Clamp(take ?? 50, 1, ReportTicketRepository.MaxPageSize);
        var offset = Math.Max(skip ?? 0, 0);
        var (items, total) = await reports.ListAsync(filter, offset, pageSize, ct);
        return TypedResults.Ok(
            new PortalReportPageDto(items.Select(MapReportSummary).ToArray(), total)
        );
    }

    private static async Task<IResult> GetReportAsync(
        long id,
        IReportTicketRepository reports,
        CancellationToken ct
    )
    {
        var ticket = await reports.GetByIdAsync(id, ct);
        return ticket is null
            ? TypedResults.NotFound(new PortalErrorDto("Report not found."))
            : TypedResults.Ok(MapReportDetail(ticket));
    }

    private static async Task<IResult> ResolveReportAsync(
        long id,
        PortalResolveReportRequest request,
        IReportTicketRepository reports,
        CancellationToken ct
    )
    {
        if (request.ActorUserId <= 0)
            return TypedResults.BadRequest(new PortalErrorDto("Invalid actor user id."));

        var action = request.Action.Trim();
        if (string.IsNullOrWhiteSpace(action))
            return TypedResults.BadRequest(new PortalErrorDto("Resolution action is required."));
        if (action.Length > 1024)
            return TypedResults.BadRequest(new PortalErrorDto("Resolution action is too long."));

        var resolved = await reports.ResolveAsync(id, request.ActorUserId, action, ct);
        return resolved
            ? TypedResults.Ok()
            : TypedResults.NotFound(new PortalErrorDto("Report not found or already resolved."));
    }

    private static PortalReportSummaryDto MapReportSummary(ReportTicket ticket)
    {
        var preview = ticket.Reason.Length <= 120 ? ticket.Reason : $"{ticket.Reason[..117]}...";
        return new(
            ticket.Id,
            ticket.CreatedAt,
            ticket.ReporterUserId,
            ticket.ReporterUsername,
            ticket.ReporterCharacterId,
            ticket.ReporterCharacterName,
            preview,
            ticket.MapId,
            ticket.ChannelId,
            ticket.MapName,
            ticket.Players.Count,
            ticket.Status.ToString()
        );
    }

    private static PortalReportDetailDto MapReportDetail(ReportTicket ticket) =>
        new(
            ticket.Id,
            ticket.CreatedAt,
            ticket.Status.ToString(),
            ticket.ReporterUserId,
            ticket.ReporterUsername,
            ticket.ReporterCharacterId,
            ticket.ReporterCharacterName,
            ticket.Reason,
            ticket.MapId,
            ticket.ChannelId,
            ticket.MapName,
            ticket.ResolvedAt,
            ticket.ResolvedByUserId,
            ticket.ResolutionAction,
            ticket
                .Players.Select(player => new PortalReportPlayerDto(
                    player.UserId,
                    player.Username,
                    player.CharacterId,
                    player.CharacterName
                ))
                .ToArray(),
            ticket
                .ChatMessages.OrderByDescending(chat => chat.CreatedAt)
                .ThenByDescending(chat => chat.Id)
                .Select(chat => new PortalReportChatMessageDto(
                    chat.CreatedAt,
                    chat.CharacterId,
                    chat.CharacterName,
                    chat.Message,
                    chat.Rejected,
                    chat.Toxicity,
                    chat.ToxicityReason
                ))
                .ToArray()
        );

    private static PortalAccountDataDto MapAccount(
        User user,
        IReadOnlyDictionary<int, (string Name, int Socket, int IconId)> roboItems,
        ITextLocaliser localiser
    )
    {
        var language = user.Language;
        return new(
            user.Id,
            user.Username,
            user.CreatedAt,
            user.LastLoggedInAt,
            user.AiPoints,
            user.NicoPoints,
            user.StorageDeposit,
            user.StorageItems.OrderBy(item => item.ItemId)
                .Select(item => new PortalItemDto(
                    item.ItemId,
                    localiser.Get(language, L.Item.Name(item.ItemId)),
                    item.Item.Socket,
                    item.Item.IconId,
                    item.Quantity
                ))
                .ToArray(),
            user.Characters.OrderBy(character => character.Id)
                .Select(character => new PortalCharacterDto(
                    character.Id,
                    character.Name,
                    character.ModelId,
                    character.Birthdate,
                    character.CreatedAt,
                    character.LastLoggedInAt,
                    character.BloodType.ToString(),
                    character.AvatarDesc,
                    character.Like1,
                    character.LikeDesc1,
                    character.Like2,
                    character.LikeDesc2,
                    character.Like3,
                    character.LikeDesc3,
                    character.CurrentMapId,
                    character.CurrentMapId == 0
                        ? localiser.Get(language, L.Map.NoCurrentMap)
                        : localiser.Get(language, L.Map.Name(character.CurrentMapId)),
                    character.HomeIslandId,
                    ResolveHomeIslandName(character.HomeIslandId, language, localiser),
                    character.CharadollPersonality.ToString(),
                    character
                        .Inventory.OrderBy(item => item.ItemId)
                        .Select(item => new PortalItemDto(
                            item.ItemId,
                            localiser.Get(language, L.Item.Name(item.ItemId)),
                            item.Item.Socket,
                            item.Item.IconId,
                            item.Quantity
                        ))
                        .ToArray(),
                    character
                        .Equipment.OrderBy(item => item.SlotIndex)
                        .Select(item => new PortalCharacterEquipmentDto(
                            item.SlotIndex,
                            ResolveEquipmentSlotName(item.SlotIndex, language, localiser),
                            item.ItemId,
                            localiser.Get(language, L.Item.Name(item.ItemId)),
                            item.Item.Socket,
                            item.Item.IconId
                        ))
                        .ToArray(),
                    character
                        .Robos.OrderBy(robo => robo.RoboId)
                        .Select(robo => new PortalRoboDto(
                            robo.RoboId,
                            robo.Name,
                            robo.ModelId,
                            ResolvePersonalityName(
                                character.CharadollPersonality,
                                language,
                                localiser
                            ),
                            robo.Level,
                            robo.Experience,
                            robo.ExperienceToNextLevel,
                            robo.StatusPoints,
                            robo.AvailableStatusPoints,
                            robo.Equipment.Where(item => item.ItemId != 0)
                                .OrderBy(item => item.SlotIndex)
                                .Select(item =>
                                {
                                    var itemId = (int)item.ItemId;
                                    var catalog = roboItems.GetValueOrDefault(itemId);
                                    var catalogName = string.IsNullOrWhiteSpace(catalog.Name)
                                        ? localiser.Get(
                                            language,
                                            L.Equipment.UnknownItemFormat,
                                            itemId
                                        )
                                        : localiser.Get(language, L.Item.Name(itemId));
                                    return new PortalRoboEquipmentDto(
                                        item.SlotIndex,
                                        ResolveEquipmentSlotName(
                                            item.SlotIndex,
                                            language,
                                            localiser
                                        ),
                                        itemId,
                                        catalogName,
                                        catalog.Socket != 0 ? catalog.Socket : (int)item.Socket,
                                        catalog.IconId != 0 ? catalog.IconId : itemId
                                    );
                                })
                                .ToArray()
                        ))
                        .ToArray()
                ))
                .ToArray(),
            language.ToTag()
        );
    }

    private static string ResolveHomeIslandName(
        uint homeIslandId,
        GameLanguage language,
        ITextLocaliser localiser
    ) =>
        homeIslandId == 0
            ? localiser.Get(language, L.Island.NotSelected)
            : localiser.Get(language, L.Island.Name(homeIslandId));

    private static string ResolvePersonalityName(
        CharadollPersonality personality,
        GameLanguage language,
        ITextLocaliser localiser
    ) =>
        personality switch
        {
            CharadollPersonality.Active => localiser.Get(language, L.Charadoll.PersonalityActive),
            CharadollPersonality.Quiet => localiser.Get(language, L.Charadoll.PersonalityQuiet),
            CharadollPersonality.None => localiser.Get(language, L.Charadoll.PersonalityNone),
            _ => personality.ToString(),
        };

    private static string ResolveEquipmentSlotName(
        byte slotIndex,
        GameLanguage language,
        ITextLocaliser localiser
    ) =>
        slotIndex <= 9
            ? localiser.Get(language, L.Equipment.Slot(slotIndex))
            : localiser.Get(language, L.Equipment.Accessory);

    private static bool IsValidUsername(string username) =>
        username.Length is >= 3 and <= 64
        && username.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-'
        );

    private static bool IsValidPassword(string password, string confirmPassword) =>
        !string.IsNullOrWhiteSpace(password)
        && password.Length is >= 8 and <= 128
        && password == confirmPassword;
}
