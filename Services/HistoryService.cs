using System.IO;
using System.Text;
using System.Text.Json;
using MathSnip.Models;

namespace MathSnip.Services;

public sealed class HistoryService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly List<SnipHistoryItem> _items = [];

    public IReadOnlyList<SnipHistoryItem> Items => _items;

    public void Load()
    {
        _items.Clear();
        try
        {
            if (!File.Exists(PortablePaths.HistoryIndexPath))
                return;

            string json = File.ReadAllText(PortablePaths.HistoryIndexPath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<List<SnipHistoryItem>>(json, JsonOptions);
            if (loaded is not null)
                _items.AddRange(loaded);
        }
        catch
        {
            // Ignore corrupted history file gracefully
        }
    }

    public SnipHistoryItem Add(byte[] pngBytes, string rawLatex, string engineLabel, long elapsedMs, int maxItems)
    {
        Directory.CreateDirectory(PortablePaths.ImagesDir);
        var item = new SnipHistoryItem
        {
            RawLatex = rawLatex,
            EngineLabel = engineLabel,
            ElapsedMs = elapsedMs,
            CreatedAt = DateTime.Now
        };

        string fileName = $"{item.CreatedAt:yyyyMMdd_HHmmss}_{item.Id}.png";
        item.ImageFileName = fileName;
        File.WriteAllBytes(Path.Combine(PortablePaths.ImagesDir, fileName), pngBytes);

        _items.Add(item);

        while (_items.Count > Math.Max(1, maxItems))
        {
            var oldest = _items[0];
            _items.RemoveAt(0);
            DeleteImageFile(oldest);
        }

        Save();
        return item;
    }

    public void UpdateLatex(int index, string newLatex)
    {
        if (index < 0 || index >= _items.Count) return;
        _items[index].RawLatex = newLatex;
        Save();
    }

    public void RemoveAt(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        var item = _items[index];
        _items.RemoveAt(index);
        DeleteImageFile(item);
        Save();
    }

    public string? GetImagePath(SnipHistoryItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.ImageFileName))
            return null;

        string path = Path.Combine(PortablePaths.ImagesDir, item.ImageFileName);
        return File.Exists(path) ? path : null;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(PortablePaths.DataDir);
            string json = JsonSerializer.Serialize(_items, JsonOptions);
            File.WriteAllText(PortablePaths.HistoryIndexPath, json, Encoding.UTF8);
        }
        catch
        {
            // Ignore write errors
        }
    }

    private static void DeleteImageFile(SnipHistoryItem item)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(item.ImageFileName))
            {
                string path = Path.Combine(PortablePaths.ImagesDir, item.ImageFileName);
                if (File.Exists(path))
                    File.Delete(path);
            }
        }
        catch
        {
            // Ignore file lock / cleanup errors
        }
    }
}
