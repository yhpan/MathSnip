using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MathSnip.Models;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MathSnip.Services;

/// <summary>
/// Pure C# offline formula recognizer compatible with RapidLaTeXOCR ONNX models
/// (image_resizer.onnx, encoder.onnx, decoder.onnx, tokenizer.json).
/// </summary>
public sealed partial class LocalOnnxRecognizer : IFormulaRecognizer, IDisposable
{
    private const int MaxWidth = 672;
    private const int MaxHeight = 192;
    private const int MinWidth = 32;
    private const int MinHeight = 32;
    private const int BosToken = 1;
    private const int EosToken = 2;
    private const int MaxSeqLen = 512;
    private const float NormMean = 0.7931f * 255.0f;
    private const float NormStdInv = 1.0f / (0.1738f * 255.0f);

    public static readonly string[] RequiredFiles =
    [
        "image_resizer.onnx",
        "encoder.onnx",
        "decoder.onnx",
        "tokenizer.json"
    ];

    private readonly AppConfig _config;
    private readonly object _lock = new();
    private string? _loadedDir;
    private InferenceSession? _resizerSession;
    private InferenceSession? _encoderSession;
    private InferenceSession? _decoderSession;
    private Dictionary<int, string>? _idToToken;

    public LocalOnnxRecognizer(AppConfig config)
    {
        _config = config;
    }

    public string Name => "Local ONNX (离线)";

    public static bool AreModelsPresent(string modelDir)
    {
        if (!Directory.Exists(modelDir)) return false;
        return RequiredFiles.All(f => File.Exists(Path.Combine(modelDir, f)));
    }

    public Task<RecognitionResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default)
    {
        return Task.Run(() => RecognizeInternal(pngBytes, ct), ct);
    }

    private RecognitionResult RecognizeInternal(byte[] pngBytes, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string modelDir = PortablePaths.ResolveModelDir(_config.LocalModelDir);

        if (!AreModelsPresent(modelDir))
        {
            throw new FileNotFoundException(
                $"本地离线模型未就绪，请先在「设置 -> 本地离线模型」中点击一键下载，" +
                $"或将 RapidLaTeXOCR 模型文件放入：{modelDir}");
        }

        EnsureLoaded(modelDir);

        using var ms = new MemoryStream(pngBytes);
        using var rawBmp = new Bitmap(ms);

        // Step 1: Composite onto white background & tight-crop + pad to multiple of 32
        using var initialPad = PadAndCrop(rawBmp);
        using var minMaxInit = MinMaxSize(initialPad);

        // Step 2: Iterative image_resizer loop
        var (finalTensor, _) = LoopImageResizer(minMaxInit, ct);

        // Step 3: Encoder
        string encInputName = _encoderSession!.InputMetadata.Keys.First();
        using var encResults = _encoderSession.Run([NamedOnnxValue.CreateFromTensor(encInputName, finalTensor)]);
        var contextTensor = encResults.First().AsTensor<float>().ToArray();
        var contextDims = encResults.First().AsTensor<float>().Dimensions.ToArray();

        // Step 4: Autoregressive Decoder
        var tokens = RunDecoder(contextTensor, contextDims, ct);

        // Step 5: Decode tokens + post-process
        string decoded = DecodeTokens(tokens);
        string post = PostProcess(decoded);
        string cleaned = LatexCleaner.CleanInnerLatex(post);

        sw.Stop();
        return new RecognitionResult(cleaned, Name, sw.ElapsedMilliseconds);
    }

    private void EnsureLoaded(string modelDir)
    {
        lock (_lock)
        {
            if (_loadedDir == modelDir &&
                _resizerSession is not null &&
                _encoderSession is not null &&
                _decoderSession is not null &&
                _idToToken is not null)
            {
                return;
            }

            DisposeSessions();

            var opts = new SessionOptions
            {
                LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL,
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                EnableCpuMemArena = false
            };

            _resizerSession = new InferenceSession(Path.Combine(modelDir, "image_resizer.onnx"), opts);
            _encoderSession = new InferenceSession(Path.Combine(modelDir, "encoder.onnx"), opts);
            _decoderSession = new InferenceSession(Path.Combine(modelDir, "decoder.onnx"), opts);
            _idToToken = LoadTokenizer(Path.Combine(modelDir, "tokenizer.json"));
            _loadedDir = modelDir;
        }
    }

    private (DenseTensor<float> Tensor, int Width) LoopImageResizer(Bitmap inputBmp, CancellationToken ct)
    {
        double r = 1.0;
        int w = inputBmp.Width;
        int h = inputBmp.Height;

        DenseTensor<float>? finalTensor = null;
        int finalPadWidth = w;

        string resizerInputName = _resizerSession!.InputMetadata.Keys.First();

        for (int iter = 0; iter < 10; iter++)
        {
            ct.ThrowIfCancellationRequested();
            int targetH = Math.Max(1, (int)(h * r));
            int targetW = Math.Max(1, w);

            using var resized = ResizeBitmap(inputBmp, targetW, targetH, r > 1.0);
            using var minMax = MinMaxSize(resized);
            using var padded = PadDivable(minMax, 32);

            finalTensor = ToNormalizedTensor(padded);
            finalPadWidth = padded.Width;

            using var res = _resizerSession.Run([NamedOnnxValue.CreateFromTensor(resizerInputName, finalTensor)]);
            var logits = res.First().AsTensor<float>().ToArray();

            int argmax = 0;
            float best = float.NegativeInfinity;
            for (int i = 0; i < logits.Length; i++)
            {
                if (logits[i] > best)
                {
                    best = logits[i];
                    argmax = i;
                }
            }

            int nextW = (argmax + 1) * 32;
            if (nextW == finalPadWidth)
                break;

            w = nextW;
            h = targetH;
            r = (double)nextW / finalPadWidth;
        }

        return (finalTensor!, finalPadWidth);
    }

    private List<int> RunDecoder(float[] contextData, int[] contextDims, CancellationToken ct)
    {
        var inputNames = _decoderSession!.InputMetadata.Keys.ToList();
        // RapidLaTeXOCR decoder inputs: [x (int64), mask (bool), context (float32)]
        string xName = inputNames[0];
        string maskName = inputNames[1];
        string ctxName = inputNames[2];

        var contextTensor = new DenseTensor<float>(contextData, contextDims);
        var generated = new List<int> { BosToken };

        for (int step = 0; step < MaxSeqLen; step++)
        {
            ct.ThrowIfCancellationRequested();

            int seqLen = Math.Min(generated.Count, MaxSeqLen);
            int offset = generated.Count - seqLen;

            var xArr = new long[seqLen];
            var maskArr = new bool[seqLen];
            for (int i = 0; i < seqLen; i++)
            {
                xArr[i] = generated[offset + i];
                maskArr[i] = true;
            }

            var xTensor = new DenseTensor<long>(xArr, [1, seqLen]);
            var maskTensor = new DenseTensor<bool>(maskArr, [1, seqLen]);

            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(xName, xTensor),
                NamedOnnxValue.CreateFromTensor(maskName, maskTensor),
                NamedOnnxValue.CreateFromTensor(ctxName, contextTensor)
            };

            using var outputs = _decoderSession.Run(inputs);
            var outTensor = outputs.First().AsTensor<float>();
            var dims = outTensor.Dimensions; // [1, seqLen, vocabSize]
            int vocabSize = dims[2];
            int lastStepOffset = (seqLen - 1) * vocabSize;
            var rawLogits = outTensor.ToArray();

            int bestId = 0;
            float bestVal = float.NegativeInfinity;
            for (int v = 0; v < vocabSize; v++)
            {
                float val = rawLogits[lastStepOffset + v];
                if (val > bestVal)
                {
                    bestVal = val;
                    bestId = v;
                }
            }

            generated.Add(bestId);
            if (bestId == EosToken)
                break;
        }

        // Skip leading BOS token
        return generated.Skip(1).ToList();
    }

    private string DecodeTokens(List<int> tokens)
    {
        if (_idToToken is null) return string.Empty;

        var sb = new StringBuilder();
        foreach (int id in tokens)
        {
            if (id == BosToken || id == EosToken || id == 0)
                continue;
            if (_idToToken.TryGetValue(id, out string? tok))
                sb.Append(tok);
        }

        return sb.ToString()
            .Replace("Ġ", " ")
            .Replace("[EOS]", "")
            .Replace("[BOS]", "")
            .Replace("[PAD]", "")
            .Trim();
    }

    private static Dictionary<int, string> LoadTokenizer(string jsonPath)
    {
        string json = File.ReadAllText(jsonPath, Encoding.UTF8);
        var root = JsonNode.Parse(json) ?? throw new InvalidDataException("tokenizer.json 格式无效");
        var map = new Dictionary<int, string>();

        var vocab = root["model"]?["vocab"]?.AsObject();
        if (vocab is not null)
        {
            foreach (var kv in vocab)
            {
                if (kv.Value is not null)
                    map[kv.Value.GetValue<int>()] = kv.Key;
            }
        }

        var added = root["added_tokens"]?.AsArray();
        if (added is not null)
        {
            foreach (var item in added)
            {
                int? id = item?["id"]?.GetValue<int>();
                string? content = item?["content"]?.GetValue<string>();
                if (id.HasValue && content is not null)
                    map[id.Value] = content;
            }
        }

        return map;
    }

    private static Bitmap PadAndCrop(Bitmap src)
    {
        int w = src.Width;
        int h = src.Height;

        byte[] gray = new byte[w * h];
        byte minVal = 255, maxVal = 0;
        double sum = 0;

        using var bmp32 = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp32))
        {
            g.Clear(Color.White);
            g.DrawImage(src, 0, 0, w, h);
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp32.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride;
            byte[] buf = new byte[stride * h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);

            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                for (int x = 0; x < w; x++)
                {
                    byte b = buf[row + x * 4];
                    byte gr = buf[row + x * 4 + 1];
                    byte r = buf[row + x * 4 + 2];
                    byte lum = (byte)Math.Clamp((int)(0.299 * r + 0.587 * gr + 0.114 * b), 0, 255);
                    gray[y * w + x] = lum;
                    if (lum < minVal) minVal = lum;
                    if (lum > maxVal) maxVal = lum;
                }
            }
        }
        finally
        {
            bmp32.UnlockBits(data);
        }

        int range = Math.Max(1, maxVal - minVal);
        for (int i = 0; i < gray.Length; i++)
        {
            byte norm = (byte)((gray[i] - minVal) * 255 / range);
            gray[i] = norm;
            sum += norm;
        }

        double mean = sum / gray.Length;
        bool darkBg = mean <= 128.0;
        if (darkBg)
        {
            for (int i = 0; i < gray.Length; i++)
                gray[i] = (byte)(255 - gray[i]);
        }

        // Find tight bounding box of dark foreground pixels (< 128)
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (gray[y * w + x] < 128)
                {
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxX < minX || maxY < minY)
        {
            minX = 0; minY = 0; maxX = w - 1; maxY = h - 1;
        }

        int cw = maxX - minX + 1;
        int ch = maxY - minY + 1;
        int pw = ((cw + 31) / 32) * 32;
        int ph = ((ch + 31) / 32) * 32;

        return CreateGrayBitmap(gray, w, minX, minY, cw, ch, pw, ph);
    }

    private static Bitmap CreateGrayBitmap(byte[] srcGray, int srcW, int ox, int oy, int cw, int ch, int pw, int ph)
    {
        var outBmp = new Bitmap(pw, ph, PixelFormat.Format24bppRgb);
        var rect = new Rectangle(0, 0, pw, ph);
        var data = outBmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            byte[] buf = new byte[stride * ph];
            Array.Fill(buf, (byte)255);

            for (int y = 0; y < ch; y++)
            {
                int dstRow = y * stride;
                int srcRow = (oy + y) * srcW + ox;
                for (int x = 0; x < cw; x++)
                {
                    byte v = srcGray[srcRow + x];
                    buf[dstRow + x * 3] = v;
                    buf[dstRow + x * 3 + 1] = v;
                    buf[dstRow + x * 3 + 2] = v;
                }
            }

            System.Runtime.InteropServices.Marshal.Copy(buf, 0, data.Scan0, buf.Length);
        }
        finally
        {
            outBmp.UnlockBits(data);
        }
        return outBmp;
    }

    private static Bitmap MinMaxSize(Bitmap img)
    {
        Bitmap current = (Bitmap)img.Clone();

        double ratioW = (double)current.Width / MaxWidth;
        double ratioH = (double)current.Height / MaxHeight;
        double maxRatio = Math.Max(ratioW, ratioH);
        if (maxRatio > 1.0)
        {
            int nw = Math.Max(1, (int)(current.Width / maxRatio));
            int nh = Math.Max(1, (int)(current.Height / maxRatio));
            var scaled = ResizeBitmap(current, nw, nh, false);
            current.Dispose();
            current = scaled;
        }

        int pw = Math.Max(current.Width, MinWidth);
        int ph = Math.Max(current.Height, MinHeight);
        if (pw != current.Width || ph != current.Height)
        {
            var padded = new Bitmap(pw, ph, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(padded))
            {
                g.Clear(Color.White);
                g.DrawImage(current, 0, 0, current.Width, current.Height);
            }
            current.Dispose();
            current = padded;
        }

        return current;
    }

    private static Bitmap PadDivable(Bitmap img, int divable)
    {
        int pw = ((img.Width + divable - 1) / divable) * divable;
        int ph = ((img.Height + divable - 1) / divable) * divable;
        if (pw == img.Width && ph == img.Height)
            return (Bitmap)img.Clone();

        var padded = new Bitmap(pw, ph, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(padded);
        g.Clear(Color.White);
        g.DrawImage(img, 0, 0, img.Width, img.Height);
        return padded;
    }

    private static Bitmap ResizeBitmap(Bitmap src, int width, int height, bool bilinear)
    {
        var dst = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(dst);
        g.Clear(Color.White);
        g.InterpolationMode = bilinear ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(src, 0, 0, width, height);
        return dst;
    }

    private static DenseTensor<float> ToNormalizedTensor(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        var tensor = new DenseTensor<float>([1, 1, h, w]);
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = data.Stride;
            byte[] buf = new byte[stride * h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);

            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                for (int x = 0; x < w; x++)
                {
                    byte b = buf[row + x * 3];
                    byte gr = buf[row + x * 3 + 1];
                    byte r = buf[row + x * 3 + 2];
                    float gray = 0.299f * r + 0.587f * gr + 0.114f * b;
                    tensor[0, 0, y, x] = (gray - NormMean) * NormStdInv;
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return tensor;
    }

    [GeneratedRegex(@"(\\(?:operatorname|mathrm|text|mathbf)\s?\*?\s*\{.*?\})")]
    private static partial Regex TextCommandRegex();

    private static string PostProcess(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;

        // Collapse spaces inside \text{ ... }, \mathrm{ ... } etc.
        s = TextCommandRegex().Replace(s, m => m.Value.Replace(" ", ""));

        const string letter = "[a-zA-Z]";
        const string noLetter = @"[\W_^\d]";

        while (true)
        {
            string prev = s;
            s = Regex.Replace(s, $@"(?!\\ )({noLetter})\s+?({noLetter})", "$1$2");
            s = Regex.Replace(s, $@"(?!\\ )({noLetter})\s+?({letter})", "$1$2");
            s = Regex.Replace(s, $@"({letter})\s+?({noLetter})", "$1$2");
            if (s == prev) break;
        }
        return s;
    }

    private void DisposeSessions()
    {
        _resizerSession?.Dispose();
        _encoderSession?.Dispose();
        _decoderSession?.Dispose();
        _resizerSession = null;
        _encoderSession = null;
        _decoderSession = null;
        _idToToken = null;
        _loadedDir = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            DisposeSessions();
        }
    }
}
