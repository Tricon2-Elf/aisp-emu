using System.Net;
using System.Text.Json.Nodes;
using aisp.Common.Config;
using aisp.Common.DAL;
using aisp.Common.DAL.Entities;
using aisp.Common.DAL.Repositories;
using aisp.Common.Game;
using aisp.Common.Services;
using aisp.Common.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace aisp.Common.Tests;

public sealed class ModerationServiceReportTests
{
    [Fact]
    public async Task SubmitReportAsync_CreatesTicketAndPostsWebhook()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        var ct = TestContext.Current.CancellationToken;

        await using (var db = new MainContext(options))
        {
            var user = new User { Id = 1, Username = "reporter" };
            user.SetPassword("pw");
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }

        var handler = new CaptureHandler(HttpStatusCode.NoContent);
        var service = CreateService(
            options,
            handler,
            new ReportWebhookOptions
            {
                Url = "https://example.test/hook",
                PortalBaseUrl = "https://portal.example/",
            }
        );

        var ticket = await service.SubmitReportAsync(
            new ReportTicketCreateRequest(
                1,
                "reporter",
                10,
                "Reporter",
                "harassment",
                10990100,
                1,
                "Akihabara",
                [new ReportTicketPlayerSnapshot(1, "reporter", 10, "Reporter")],
                []
            ),
            ct
        );

        await using var verify = new MainContext(options);
        Assert.Equal(ticket.Id, Assert.Single(verify.ReportTickets).Id);

        Assert.Equal("https://example.test/hook", handler.RequestUri?.ToString());
        var body = JsonNode.Parse(handler.Body)!;
        var link = $"https://portal.example/admin/reports/{ticket.Id}";
        Assert.Contains(link, body["content"]!.GetValue<string>());
        Assert.Contains("harassment", body["content"]!.GetValue<string>());
        Assert.Equal(link, body["embeds"]![0]!["url"]!.GetValue<string>());
        Assert.Equal($"Report #{ticket.Id}", body["embeds"]![0]!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task SubmitReportAsync_SkipsWebhookWhenUrlIsEmpty()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        var ct = TestContext.Current.CancellationToken;

        await using (var db = new MainContext(options))
        {
            var user = new User { Id = 1, Username = "reporter" };
            user.SetPassword("pw");
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }

        var handler = new CaptureHandler(HttpStatusCode.NoContent);
        var factory = new Mock<IHttpClientFactory>();
        factory
            .Setup(f => f.CreateClient(ModerationService.ReportWebhookHttpClientName))
            .Returns(new HttpClient(handler));
        var service = new ModerationService(
            new UserRepository(new MainContext(options)),
            new CharacterRepository(
                new MainContext(options),
                NullLogger<CharacterRepository>.Instance
            ),
            new CircleRepository(new MainContext(options)),
            new MainContext(options),
            new SharedState(),
            NullLogger<ModerationService>.Instance,
            new ReportTicketRepository(new MainContext(options)),
            factory.Object,
            Options.Create(new ReportWebhookOptions())
        );

        await service.SubmitReportAsync(
            new ReportTicketCreateRequest(
                1,
                "reporter",
                10,
                "Reporter",
                "harassment",
                10990100,
                1,
                "Akihabara",
                [],
                []
            ),
            ct
        );

        factory.Verify(f => f.CreateClient(It.IsAny<string>()), Times.Never);
        Assert.Null(handler.RequestUri);
    }

    [Fact]
    public async Task SubmitReportAsync_HttpFailureDoesNotThrow()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        var ct = TestContext.Current.CancellationToken;

        await using (var db = new MainContext(options))
        {
            var user = new User { Id = 1, Username = "reporter" };
            user.SetPassword("pw");
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }

        var handler = new CaptureHandler(HttpStatusCode.BadRequest);
        var service = CreateService(
            options,
            handler,
            new ReportWebhookOptions { Url = "https://example.test/hook" }
        );

        var ticket = await service.SubmitReportAsync(
            new ReportTicketCreateRequest(
                1,
                "reporter",
                10,
                "Reporter",
                "harassment",
                10990100,
                1,
                "Akihabara",
                [],
                []
            ),
            ct
        );

        Assert.True(ticket.Id > 0);
        Assert.NotNull(handler.RequestUri);
    }

    [Fact]
    public async Task SubmitReportAsync_WebhookTimeoutDoesNotThrow()
    {
        var (connection, options) = TestDb.CreateInMemoryMainContext();
        await using var _ = connection;
        var ct = TestContext.Current.CancellationToken;

        await using (var db = new MainContext(options))
        {
            var user = new User { Id = 1, Username = "reporter" };
            user.SetPassword("pw");
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
        }

        var handler = new ThrowingHandler(new TaskCanceledException("webhook timed out"));
        var service = CreateService(
            options,
            handler,
            new ReportWebhookOptions { Url = "https://example.test/hook" }
        );

        var ticket = await service.SubmitReportAsync(
            new ReportTicketCreateRequest(
                1,
                "reporter",
                10,
                "Reporter",
                "harassment",
                10990100,
                1,
                "Akihabara",
                [],
                []
            ),
            ct
        );

        Assert.True(ticket.Id > 0);
        await using var verify = new MainContext(options);
        Assert.Equal(ticket.Id, Assert.Single(verify.ReportTickets).Id);
    }

    private static ModerationService CreateService(
        Microsoft.EntityFrameworkCore.DbContextOptions<MainContext> options,
        HttpMessageHandler handler,
        ReportWebhookOptions webhookOptions
    )
    {
        var factory = new Mock<IHttpClientFactory>();
        factory
            .Setup(f => f.CreateClient(ModerationService.ReportWebhookHttpClientName))
            .Returns(new HttpClient(handler));
        return new ModerationService(
            new UserRepository(new MainContext(options)),
            new CharacterRepository(
                new MainContext(options),
                NullLogger<CharacterRepository>.Instance
            ),
            new CircleRepository(new MainContext(options)),
            new MainContext(options),
            new SharedState(),
            NullLogger<ModerationService>.Instance,
            new ReportTicketRepository(new MainContext(options)),
            factory.Object,
            Options.Create(webhookOptions)
        );
    }

    private sealed class CaptureHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            RequestUri = request.RequestUri;
            Body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }

    private sealed class ThrowingHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromException<HttpResponseMessage>(exception);
    }
}
