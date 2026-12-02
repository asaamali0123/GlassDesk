namespace GlassDesk.Web.Data;

public class EvidenceStorageSettings
{
    public const string SectionName = "EvidenceStorageSettings";

    /// <summary>
    /// Protected directory path outside wwwroot. Relative paths resolve against ContentRootPath.
    /// Default "../../evidence" maps to &lt;RepoRoot&gt;/evidence.
    /// </summary>
    public string RootPath { get; set; } = "../../evidence";

    public long MaxFileSizeBytes { get; set; } = 10 * 1024 * 1024; // 10 MB
    public int MaxFilesPerRequest { get; set; } = 5;
    public int MaxFilesPerComplaint { get; set; } = 20;
}