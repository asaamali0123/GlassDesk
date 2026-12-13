namespace GlassDesk.Web.Data;

public class IdsAnalyticsClientSettings
{
    public const string SectionName = "IdsAnalyticsClientSettings";

    /// <summary>
    /// Base URL of the Python FastAPI IDS service (e.g. http://127.0.0.1:8001).
    /// </summary>
    public string BaseUrl { get; set; } = "http://127.0.0.1:8001";

    /// <summary>
    /// Shared service-to-service API key passed in header X-Ids-Api-Key to Python IDS.
    /// In local development, configure this via .NET User Secrets or environment variable.
    /// In committed appsettings.json, it remains an empty placeholder.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Request timeout in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 15;
}