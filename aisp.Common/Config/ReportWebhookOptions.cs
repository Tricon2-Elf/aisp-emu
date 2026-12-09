namespace aisp.Common.Config;

public sealed class ReportWebhookOptions
{
    public const string SectionName = "ReportWebhook";

    /// <summary>Incoming webhook URL. Empty disables delivery.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Public portal origin used to build /admin/reports/{id} links, without a trailing path.</summary>
    public string PortalBaseUrl { get; set; } = string.Empty;
}
