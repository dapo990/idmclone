namespace IdmClone.Core.Models;

public sealed class CaptureRequest
{
    public string Url { get; set; } = string.Empty;
    public string? FileName { get; set; }
    public string? Referrer { get; set; }
    public string? UserAgent { get; set; }
    public string? Cookies { get; set; }
    public string MediaType { get; set; } = "Direct";
    public string? PageTitle { get; set; }
    public bool AutoStart { get; set; }
    public string? SaveDirectory { get; set; }
    public int? MaxConnections { get; set; }
    public string? OnCompleteAction { get; set; }
}
