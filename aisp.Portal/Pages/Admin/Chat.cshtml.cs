using aisp.Portal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace aisp.Portal.Pages.Admin;

[Authorize(Policy = "PortalAdmin")]
public sealed class ChatModel(MsgPortalApiClient msgApi) : PageModel
{
    public const int PageSize = 80;
    public const int AreaChannelId = 1;

    public IReadOnlyList<PortalMapOptionDto> Maps { get; private set; } = [];
    public IReadOnlyList<PortalAreaChatMessageDto> Messages { get; private set; } = [];
    public IReadOnlyList<PortalAreaPlayerDto> Players { get; private set; } = [];
    public uint? MapId { get; private set; }
    public uint RoomId { get; private set; }
    public int? ChannelId { get; private set; }
    public int PlayerCount { get; private set; }
    public string Draft { get; private set; } = string.Empty;
    public bool Watching => MapId is > 0 && ChannelId is > 0;

    [TempData]
    public string? StatusMessage { get; set; }

    [TempData]
    public bool StatusIsError { get; set; }

    public async Task OnGetAsync(string? area, CancellationToken ct) => await LoadAsync(area, ct);

    public async Task<IActionResult> OnGetMessagesAsync(
        uint mapId,
        int channelId,
        uint roomId,
        long afterId,
        CancellationToken ct
    )
    {
        if (mapId == 0 || channelId <= 0)
            return BadRequest();

        try
        {
            var page = await msgApi.GetAreaChatAsync(
                mapId,
                channelId,
                afterId,
                PageSize,
                roomId,
                ct
            );
            return new JsonResult(new { messages = page.Messages, players = page.Players });
        }
        catch (PortalApiException)
        {
            return BadRequest();
        }
    }

    public async Task<IActionResult> OnPostSendAsync(
        uint mapId,
        uint roomId,
        string? message,
        CancellationToken ct
    )
    {
        Draft = message ?? string.Empty;
        MapId = mapId;
        RoomId = roomId;
        ChannelId = AreaChannelId;
        var area = AreaKey(mapId, roomId);
        if (mapId == 0)
        {
            StatusMessage = "Choose a map before sending.";
            StatusIsError = true;
            await LoadAsync(area, ct);
            return Page();
        }

        try
        {
            await msgApi.SendAreaChatAsync(
                new PortalSendAreaChatRequest(
                    PortalAuthClaims.GetUserId(User),
                    mapId,
                    AreaChannelId,
                    message ?? string.Empty,
                    roomId
                ),
                ct
            );
            return RedirectToPage(new { area });
        }
        catch (PortalApiException exception)
        {
            StatusMessage = exception.Message;
            StatusIsError = true;
            await LoadAsync(area, ct);
            return Page();
        }
    }

    private async Task LoadAsync(string? area, CancellationToken ct)
    {
        var areas = await msgApi.GetAreasAsync(ct);
        Maps = areas.Maps;

        TryParseArea(area, out var requestedMap, out var requestedRoom);
        var selected = Maps.FirstOrDefault(map =>
            map.MapId == requestedMap && map.RoomId == requestedRoom
        );
        if (selected is null && Maps.Count == 1 && requestedMap == 0)
            selected = Maps[0];
        if (selected is null)
            return;

        MapId = selected.MapId;
        RoomId = selected.RoomId;
        ChannelId = AreaChannelId;
        var chat = await msgApi.GetAreaChatAsync(
            selected.MapId,
            AreaChannelId,
            afterId: null,
            PageSize,
            selected.RoomId,
            ct
        );
        Messages = chat.Messages;
        Players = chat.Players;
        PlayerCount = chat.PlayerCount;
    }

    private static string AreaKey(uint mapId, uint roomId) => $"{mapId}:{roomId}";

    private static void TryParseArea(string? area, out uint mapId, out uint roomId)
    {
        mapId = 0;
        roomId = 0;
        if (string.IsNullOrWhiteSpace(area))
            return;
        var parts = area.Split(':', 2);
        if (!uint.TryParse(parts[0], out mapId))
            mapId = 0;
        if (parts.Length == 2 && !uint.TryParse(parts[1], out roomId))
            roomId = 0;
    }
}
