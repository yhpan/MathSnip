using System.IO;
using System.Net.Http;

namespace MathSnip.Services;

public sealed record DownloadProgressInfo(string FileName, int FileIndex, int TotalFiles, long BytesRead, long? TotalBytes);

public static class ModelDownloader
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    public static async Task DownloadRapidLatexOcrAsync(
        string targetDir,
        bool useChinaMirror,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);

        string[] files = LocalOnnxRecognizer.RequiredFiles;
        for (int i = 0; i < files.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            string file = files[i];
            string destPath = Path.Combine(targetDir, file);
            if (File.Exists(destPath) && new FileInfo(destPath).Length > 0)
            {
                long len = new FileInfo(destPath).Length;
                progress.Report(new DownloadProgressInfo(file, i + 1, files.Length, len, len));
                continue;
            }

            string primaryUrl = useChinaMirror
                ? $"https://www.modelscope.cn/api/v1/models/Memect/rapid_latex_ocr/repo?Revision=master&FilePath={file}"
                : $"https://github.com/RapidAI/RapidLaTeXOCR/releases/download/v0.0.0/{file}";

            string fallbackUrl = useChinaMirror
                ? $"https://github.com/RapidAI/RapidLaTeXOCR/releases/download/v0.0.0/{file}"
                : $"https://www.modelscope.cn/api/v1/models/Memect/rapid_latex_ocr/repo?Revision=master&FilePath={file}";

            try
            {
                await DownloadSingleFileAsync(primaryUrl, destPath, file, i + 1, files.Length, progress, ct);
            }
            catch when (!ct.IsCancellationRequested)
            {
                await DownloadSingleFileAsync(fallbackUrl, destPath, file, i + 1, files.Length, progress, ct);
            }
        }
    }

    private static async Task DownloadSingleFileAsync(
        string url,
        string destPath,
        string fileName,
        int fileIndex,
        int totalFiles,
        IProgress<DownloadProgressInfo> progress,
        CancellationToken ct)
    {
        string tmpPath = destPath + ".downloading";
        if (File.Exists(tmpPath))
            File.Delete(tmpPath);

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("MathSnip/1.0");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long? totalBytes = resp.Content.Headers.ContentLength;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
        {
            byte[] buffer = new byte[65536];
            long totalRead = 0;
            long lastReport = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                totalRead += read;
                if (totalRead - lastReport >= 131072 || (totalBytes.HasValue && totalRead == totalBytes.Value))
                {
                    lastReport = totalRead;
                    progress.Report(new DownloadProgressInfo(fileName, fileIndex, totalFiles, totalRead, totalBytes));
                }
            }
        }

        File.Move(tmpPath, destPath, overwrite: true);
    }
}
