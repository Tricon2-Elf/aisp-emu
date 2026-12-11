using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;

namespace aisp.Common.Tests.Support;

internal sealed class CapturingChatLog : IChatLogRepository
{
    public List<ChatMessage> Entries { get; } = [];

    public Task AddAsync(ChatMessage message, CancellationToken ct = default)
    {
        if (message.CreatedAt == default)
            message.CreatedAt = DateTime.UtcNow;
        message.Id = Entries.Count + 1;
        Entries.Add(message);
        return Task.CompletedTask;
    }

    public Task SetToxicityAsync(
        long id,
        bool toxicity,
        string reason,
        CancellationToken ct = default
    )
    {
        var row = Entries.FirstOrDefault(x => x.Id == id);
        if (row is not null)
        {
            row.Toxicity = toxicity;
            row.ToxicityReason = reason;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<ChatMessage>> ListUnclassifiedAsync(
        int take,
        CancellationToken ct = default
    )
    {
        var items = Entries
            .Where(x => x.ToxicityReason == "" && !string.IsNullOrWhiteSpace(x.Message))
            .OrderByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 500))
            .ToList();
        return Task.FromResult<IReadOnlyList<ChatMessage>>(items);
    }

    public Task<(IReadOnlyList<ChatMessage> Items, int Total)> ListAsync(
        ChatLogKind? kind = null,
        int? userId = null,
        int? characterId = null,
        int? circleId = null,
        bool? rejected = null,
        int skip = 0,
        int take = 100,
        CancellationToken ct = default
    )
    {
        IEnumerable<ChatMessage> query = Entries;
        if (kind.HasValue)
            query = query.Where(x => x.Kind == kind.Value);
        if (userId.HasValue)
            query = query.Where(x => x.UserId == userId.Value);
        if (characterId.HasValue)
            query = query.Where(x => x.CharacterId == characterId.Value);
        if (circleId.HasValue)
            query = query.Where(x => x.CircleId == circleId.Value);
        if (rejected.HasValue)
            query = query.Where(x => x.Rejected == rejected.Value);

        var matched = query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .ToList();
        var page = matched.Skip(Math.Max(skip, 0)).Take(Math.Clamp(take, 1, 500)).ToList();
        return Task.FromResult<(IReadOnlyList<ChatMessage>, int)>((page, matched.Count));
    }

    public Task<int> PruneOlderThanAsync(DateTime cutoffUtc, CancellationToken ct = default)
    {
        var removed = Entries.RemoveAll(x => x.CreatedAt < cutoffUtc);
        return Task.FromResult(removed);
    }

    public Task<IReadOnlyList<ChatMessage>> ListRecentOnMapAsync(
        uint mapId,
        int channelId,
        DateTime sinceUtc,
        CancellationToken ct = default
    )
    {
        var items = Entries
            .Where(x =>
                (x.Kind == ChatLogKind.Public || x.Kind == ChatLogKind.Placard)
                && x.MapId == mapId
                && x.ChannelId == channelId
                && x.CreatedAt >= sinceUtc
            )
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToList();
        return Task.FromResult<IReadOnlyList<ChatMessage>>(items);
    }

    public Task<IReadOnlyList<ChatMessage>> ListRecentCircleAsync(
        int circleId,
        DateTime sinceUtc,
        int take,
        CancellationToken ct = default
    )
    {
        var items = Entries
            .Where(x =>
                x.Kind == ChatLogKind.Circle
                && x.CircleId == circleId
                && !x.Rejected
                && x.CreatedAt >= sinceUtc
            )
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 500))
            .Reverse()
            .ToList();
        return Task.FromResult<IReadOnlyList<ChatMessage>>(items);
    }

    public Task<IReadOnlyList<ChatMessage>> ListPublicOnMapAsync(
        uint mapId,
        int channelId,
        int take,
        long? afterId = null,
        uint? roomId = null,
        CancellationToken ct = default
    )
    {
        var pageSize = Math.Clamp(take, 1, 500);
        var query = Entries.Where(x =>
            x.Kind == ChatLogKind.Public && x.MapId == mapId && x.ChannelId == channelId
        );
        if (roomId is uint room)
            query = query.Where(x => x.MyRoomId == room);
        List<ChatMessage> items;
        if (afterId is long id)
        {
            items = query.Where(x => x.Id > id).OrderBy(x => x.Id).Take(pageSize).ToList();
        }
        else
        {
            items = query.OrderByDescending(x => x.Id).Take(pageSize).ToList();
            items.Reverse();
        }

        return Task.FromResult<IReadOnlyList<ChatMessage>>(items);
    }
}
