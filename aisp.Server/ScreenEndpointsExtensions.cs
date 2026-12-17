using System.Net;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Network;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace aisp.Server;

/// <summary>
/// Pages for the in-game screens. The client's displays are IE controls navigated to URLs it
/// builds from its own templates; the launcher's hook rewrites those to these paths, keeping the
/// distinction between them, passes the client's parameters along as the query string, and adds
/// the map and channel the client is on (map=, ch=), which the URL itself does not carry:
///   /ai-sp/room-tv?movieid=...            a TV given a movie id (動画指定)
///   /ai-sp/channel-screen?tvid=..&chid=.. a TV or town screen on a channel
///   /ai-sp/live-watch?liveid=...          the Nico Live billboard
///   /ai-sp/screen?url=...                 anything else the client asked aisp.jp for
///   /ai-sp/screen-source?route=..&map=..  JSON {src} the page polls for changes
///   /ai-sp/yt-embed?v=..                   YouTube's player embed in a page (the yte: source)
/// All of them serve the same page: it shows which route and parameters it got, implements the
/// script contract the client drives (external_nico_0.ext_*), and publishes volume, mute and the
/// source to play in its title for the hook. The source is decided here from ScreenAssignments.
/// </summary>
internal static class ScreenEndpointsExtensions
{
    private static readonly string[] Routes = ["room-tv", "channel-screen", "live-watch", "screen"];
    private const string TitleMarker = "<title>aisp:vol=100;mute=0</title>";

    internal static WebApplication MapScreenEndpoints(this WebApplication app)
    {
        foreach (var route in Routes)
            app.MapGet(
                "/ai-sp/" + route,
                (
                    HttpContext context,
                    IWebHostEnvironment environment,
                    ScreenAssignments assignments,
                    INicotvRepository nicotvRepository,
                    ILoggerFactory loggers
                ) => ServePage(route, context, environment, assignments, nicotvRepository, loggers)
            );
        // Moves a video's shared timeline for everyone; the reply is the new source line. The
        // page does not use it yet: the client calls its ext_play/ext_pause around its own
        // lifecycle (leaving a map, arriving), which would pause the video for everyone.
        app.MapPost(
            "/ai-sp/screen-control",
            async (
                HttpContext context,
                ScreenAssignments assignments,
                INicotvRepository nicotvRepository,
                ILoggerFactory loggers
            ) =>
            {
                var query = context.Request.Query;
                uint? mapId = uint.TryParse(query["map"], out var parsedMap) ? parsedMap : null;
                var channel = int.TryParse(query["ch"], out var parsedChannel) ? parsedChannel : 0;
                uint? requestTvId = uint.TryParse(query["tvid"], out var parsedTvId)
                    ? parsedTvId
                    : null;
                var action = query["action"].ToString();
                var (route, movieId, _) = await ResolveRoomTvAsync(
                    query["route"].ToString(),
                    query,
                    nicotvRepository,
                    context.RequestAborted
                );
                var applied =
                    route == "room-tv" && !string.IsNullOrEmpty(movieId)
                        ? assignments.ControlMovie(mapId ?? 0, channel, movieId, action)
                        : mapId is { } m && assignments.Control(m, action);
                loggers
                    .CreateLogger("aisp.Server.ScreenEvents")
                    .LogInformation(
                        "screen control {Action} on route {Route} map {Map} movie {Movie} from {Remote}: {Applied}",
                        ForLog(action),
                        ForLog(route),
                        mapId,
                        ForLog(movieId),
                        context.Connection.RemoteIpAddress,
                        applied ? "applied" : "ignored"
                    );
                context.Response.Headers.CacheControl = "no-store";
                return Results.Json(
                    new
                    {
                        applied,
                        src = assignments.Resolve(route, movieId, mapId, channel, requestTvId)
                            ?? "",
                    }
                );
            }
        );
        // The page around YouTube's player embed for the yte: source, fetched by the hook's
        // off-screen browser; the id is checked, the rest of the query is the page's own.
        app.MapGet(
            ScreenAssignments.YouTubeEmbedPage,
            async (HttpContext context, IWebHostEnvironment environment) =>
            {
                if (!ScreenAssignments.IsYouTubeId(context.Request.Query["v"]))
                    return Results.BadRequest("v: a YouTube video id");
                var file = environment.WebRootFileProvider.GetFileInfo("screen/yt-embed.html");
                if (!file.Exists || file.PhysicalPath is null)
                    return Results.NotFound();
                var html = await File.ReadAllTextAsync(file.PhysicalPath, context.RequestAborted);
                context.Response.Headers.CacheControl = "no-store";
                return Results.Content(html, "text/html; charset=utf-8");
            }
        );
        // Polled by the page so a changed assignment reaches screens that are already open.
        app.MapGet(
            "/ai-sp/screen-source",
            async (
                HttpContext context,
                ScreenAssignments assignments,
                INicotvRepository nicotvRepository,
                ILoggerFactory loggers
            ) =>
            {
                var query = context.Request.Query;
                uint? mapId = uint.TryParse(query["map"], out var parsedMap) ? parsedMap : null;
                var channel = int.TryParse(query["ch"], out var parsedChannel) ? parsedChannel : 0;
                uint? requestTvId = uint.TryParse(query["tvid"], out var parsedTvId)
                    ? parsedTvId
                    : null;
                // TEMPORARY: log the raw query so we can see exactly what the client is polling
                // with. Remove once the tvid round-trip is confirmed end to end.
                loggers
                    .CreateLogger("aisp.Server.ScreenEvents")
                    .LogInformation(
                        "screen-source poll {Query}",
                        ForLog(context.Request.QueryString.Value)
                    );
                var (route, movieId, _) = await ResolveRoomTvAsync(
                    query["route"].ToString(),
                    query,
                    nicotvRepository,
                    context.RequestAborted
                );
                var source = assignments.Resolve(route, movieId, mapId, channel, requestTvId);
                context.Response.Headers.CacheControl = "no-store";
                return Results.Json(new { src = source ?? "" });
            }
        );
        return app;
    }

    /// <summary>
    /// Removes line endings so a client-supplied value cannot start an extra log line.
    /// </summary>
    private static string? ForLog(string? value) => value?.ReplaceLineEndings(string.Empty);

    /// <summary>
    /// A room TV may identify the furniture it's for as an n: tag on movieid (the tag the server
    /// appends to its own Notify* broadcasts and get-info/open responses): when it does, the
    /// database's own movie and channel state for that Nicotv is authoritative over whatever the
    /// client's URL still says, and the route becomes room-tv so
    /// <see cref="ScreenAssignments.Resolve"/> plays it. The same row carries the TV's comment
    /// overlay default, which the page starts from (the client itself never sets it, see
    /// AreaNicotvOpenByFurnitureHandler).
    ///
    /// channel-screen's own tvid= query parameter is a different thing: the client's own word,
    /// not ours. It is the channel number itself (0 through 4, and 0 is a real channel, not "no
    /// channel"), sent when a room TV is tuned to a channel rather than a typed movie, including
    /// on room re-entry. It is only a channel reference on a MyRoom map: a town map's own screens
    /// (confirmed on Akihabara) send a tvid= too, and treating that as a channel would override
    /// the town screen's own /screen assignment. So only a room TV's tvid= indirects through
    /// channel:&lt;n&gt;, the same way the database lookup above does for a channel-tuned Nicotv
    /// row.
    /// </summary>
    private static async Task<(
        string Route,
        string? MovieId,
        bool CommentsVisible
    )> ResolveRoomTvAsync(
        string route,
        IQueryCollection query,
        INicotvRepository nicotvRepository,
        CancellationToken ct
    )
    {
        if (ScreenAssignments.TryGetNicotvId(query["movieid"], out var nicotvId))
        {
            var nicotv = await nicotvRepository.GetByIdAsync(nicotvId, ct);
            // A movie id and a channel are exclusive on a Nicotv row (see NicotvRepository), so
            // at most one of these is ever set.
            var content =
                nicotv is null ? null
                : !string.IsNullOrEmpty(nicotv.MovieId) ? nicotv.MovieId
                : nicotv.ChannelId != 0 ? $"channel:{nicotv.ChannelId}"
                : null;
            return (
                "room-tv",
                content is null ? null : $"{content} n:{nicotvId}",
                nicotv?.CommentVisibility == NicotvCommentVisibility.Visible
            );
        }

        if (
            route == "channel-screen"
            && uint.TryParse(query["map"], out var mapId)
            && MyRoomInfo.IsMyRoomMap(mapId)
            && uint.TryParse(query["tvid"], out var channelNumber)
        )
            return ("room-tv", $"channel:{channelNumber}", false);

        return (route, query["movieid"], false);
    }

    private static async Task<IResult> ServePage(
        string route,
        HttpContext context,
        IWebHostEnvironment environment,
        ScreenAssignments assignments,
        INicotvRepository nicotvRepository,
        ILoggerFactory loggers
    )
    {
        var file = environment.WebRootFileProvider.GetFileInfo("screen/screen.html");
        if (!file.Exists || file.PhysicalPath is null)
            return Results.NotFound();

        // TEMPORARY: log the raw query of the page navigation itself. Remove once the tvid
        // round-trip is confirmed end to end.
        loggers
            .CreateLogger("aisp.Server.ScreenEvents")
            .LogInformation(
                "screen page GET /ai-sp/{Route}{Query}",
                route,
                ForLog(context.Request.QueryString.Value)
            );

        var query = context.Request.Query;
        uint? mapId = uint.TryParse(query["map"], out var parsedMap) ? parsedMap : null;
        var channel = int.TryParse(query["ch"], out var parsedChannel) ? parsedChannel : 0;
        uint? requestTvId = uint.TryParse(query["tvid"], out var parsedTvId) ? parsedTvId : null;
        var (effectiveRoute, movieId, commentsVisible) = await ResolveRoomTvAsync(
            route,
            query,
            nicotvRepository,
            context.RequestAborted
        );
        var source = assignments.Resolve(effectiveRoute, movieId, mapId, channel, requestTvId);

        // A genuine room TV (whether reached as /room-tv, or as /channel-screen resolved onto
        // one by a MyRoom map above) never needs the page to poll: the client re-navigates it on
        // every assignment change (movie set, channel switch, room re-entry). live-watch (the
        // Stage) is pushed too: both /screen and /channel on a map it is bound to send it
        // notify_nicolive_reload (CmdExecHandler), and so is a /channel-screen that did not
        // resolve to a room TV, a town screen (confirmed on Akihabara): the launcher hook reloads
        // its page on that same notify. Only the catch-all /screen page, which nothing pushes,
        // keeps polling. roomtv is a separate, narrower flag: only a genuine room TV shows the
        // comment overlay, never the Stage or a town screen, no matter what the page is told by
        // ext_setCommentVisible; the page cannot tell a room TV from anything else on its own,
        // only the server (map lookup) can. comment=1 is the TV's own default for the overlay
        // (off when absent): the client never sets it, so the page must start from the server's
        // value, and it starts over on every re-navigation.
        var isRoomTv = effectiveRoute == "room-tv";
        var noPoll = effectiveRoute != "screen";
        var titleSuffix =
            (isRoomTv ? ";roomtv=1" : "")
            + (noPoll ? ";nopoll=1" : "")
            + (commentsVisible ? ";comment=1" : "")
            + (source is not null ? $";src={WebUtility.HtmlEncode(source)}" : "");

        var html = await File.ReadAllTextAsync(file.PhysicalPath, context.RequestAborted);
        if (titleSuffix.Length > 0)
            html = html.Replace(TitleMarker, $"<title>aisp:vol=100;mute=0{titleSuffix}</title>");

        // The control fetches a page once per screen and the client keeps drawing that document,
        // so nothing here should ever be cached or redirected after it loaded.
        context.Response.Headers.CacheControl = "no-store";
        return Results.Content(html, "text/html; charset=utf-8");
    }
}
