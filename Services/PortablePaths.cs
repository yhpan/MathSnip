using System.IO;

namespace MathSnip.Services;

/// <summary>
/// Resolves portable storage directories next to the executable (true green software),
/// falling back to LocalApplicationData only if the executable folder is read-only.
/// </summary>
public static class PortablePaths
{
    private static readonly Lazy<string> _baseDataDir = new(ResolveBaseDataDir);

    public static string AppDir => AppContext.BaseDirectory;
    public static string DataDir => _baseDataDir.Value;
    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string HistoryIndexPath => Path.Combine(DataDir, "history.json");
    public static string ImagesDir => Path.Combine(DataDir, "images");
    public static string WebView2Dir => Path.Combine(DataDir, "webview2");

    public static string ResolveModelDir(string configuredDir)
    {
        if (Path.IsPathRooted(configuredDir))
            return configuredDir;

        return Path.Combine(AppDir, configuredDir);
    }

    private static string ResolveBaseDataDir()
    {
        string portableDir = Path.Combine(AppDir, "data");
        if (CanWriteDirectory(portableDir))
            return portableDir;

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MathSnip",
            "data");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static bool CanWriteDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".write_test_{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
