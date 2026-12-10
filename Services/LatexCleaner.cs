using System.Text.RegularExpressions;

namespace MathSnip.Services;

public static partial class LatexCleaner
{
    [GeneratedRegex(@"^```(?:latex|tex|math)?\s*\r?\n?(.*?)\r?\n?```$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex CodeFenceRegex();

    [GeneratedRegex(@"^\\begin\{(?:equation\*?|align\*?|gather\*?)\}\s*(.*?)\s*\\end\{(?:equation\*?|align\*?|gather\*?)\}$", RegexOptions.Singleline)]
    private static partial Regex OuterEnvRegex();

    /// <summary>
    /// Normalizes model output into clean inner LaTeX suitable for display and wrapping into all 4 copy formats.
    /// </summary>
    public static string CleanInnerLatex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string s = raw.Trim();

        // Strip markdown fences if VLM returned ```latex ... ```
        var fence = CodeFenceRegex().Match(s);
        if (fence.Success)
            s = fence.Groups[1].Value.Trim();

        // Strip outer display/inline math delimiters if present
        if (s.StartsWith("$$") && s.EndsWith("$$") && s.Length > 4)
            s = s[2..^2].Trim();
        else if (s.StartsWith("$") && s.EndsWith("$") && s.Length > 2 && !s[1..^1].Contains('$'))
            s = s[1..^1].Trim();
        else if (s.StartsWith(@"\[") && s.EndsWith(@"\]") && s.Length > 4)
            s = s[2..^2].Trim();
        else if (s.StartsWith(@"\(") && s.EndsWith(@"\)") && s.Length > 4)
            s = s[2..^2].Trim();

        var envMatch = OuterEnvRegex().Match(s);
        if (envMatch.Success)
            s = envMatch.Groups[1].Value.Trim();

        // Collapse excessive multi-line breaks into single spaces unless user used \\ for multi-line equations
        if (!s.Contains(@"\\"))
            s = Regex.Replace(s, @"\s*\r?\n\s*", " ").Trim();

        return s;
    }

    /// <summary>
    /// Extracts clean inner LaTeX when the user edits any of the 4 format rows.
    /// </summary>
    public static string ExtractFromFormattedRow(string text, int rowIndex)
    {
        string t = text.Trim();
        return rowIndex switch
        {
            0 => t,
            1 => (t.StartsWith('$') && t.EndsWith('$') && t.Length >= 2) ? t[1..^1].Trim() : t,
            2 => (t.StartsWith("$$") && t.EndsWith("$$") && t.Length >= 4) ? t[2..^2].Trim() : t,
            3 => CleanInnerLatex(t),
            _ => t
        };
    }

    public static string FormatRow(string innerLatex, int rowIndex)
    {
        if (string.IsNullOrWhiteSpace(innerLatex))
            return string.Empty;

        return rowIndex switch
        {
            0 => innerLatex,
            1 => $"${innerLatex}$",
            2 => $"$$ {innerLatex} $$",
            3 => $"\\begin{{equation}} {innerLatex} \\end{{equation}}",
            _ => innerLatex
        };
    }
}
