namespace MathSnip.Models;

public sealed class SnipHistoryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string RawLatex { get; set; } = string.Empty;
    public string EngineLabel { get; set; } = string.Empty;
    public long ElapsedMs { get; set; }

    /// <summary>
    /// Relative path (under portable data/images) or full path to the captured PNG.
    /// </summary>
    public string ImageFileName { get; set; } = string.Empty;
}
