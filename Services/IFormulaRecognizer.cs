namespace MathSnip.Services;

public sealed record RecognitionResult(
    string RawLatex,
    string EngineLabel,
    long ElapsedMs);

public interface IFormulaRecognizer
{
    string Name { get; }
    Task<RecognitionResult> RecognizeAsync(byte[] pngBytes, CancellationToken ct = default);
}
