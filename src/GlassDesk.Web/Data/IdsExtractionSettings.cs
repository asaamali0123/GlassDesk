namespace GlassDesk.Web.Data;

public class IdsExtractionSettings
{
    public const string SectionName = "IdsExtractionSettings";

    /// <summary>
    /// Shared service-to-service API key for the internal analytics extraction endpoint.
    /// In production and development, this must be supplied via environment variables
    /// or .NET User Secrets. Committed appsettings.json contains an empty placeholder.
    /// The extraction endpoint fails closed (HTTP 503) if this setting is null, empty, or whitespace.
    /// </summary>
    public string ServiceApiKey { get; set; } = string.Empty;
}