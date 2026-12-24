namespace Pixapillars.Generation;

/// <summary>
/// Estimates how long the next one takes from the last few. Pumas reports no
/// progress for pictures, so this is what their progress display is based on.
/// </summary>
public sealed class DurationEstimator
{
    private const int Window = 5;
    private readonly Dictionary<string, Queue<double>> _secondsPerUnit = new(StringComparer.Ordinal);

    public void Record(string modelId, GenerationSettings settings, double seconds) => Add(modelId, seconds / Work(settings));

    public void Record(string modelId, ShapeSettings settings, double seconds) => Add(Key(modelId, settings), seconds);

    public double? Estimate(string modelId, GenerationSettings settings) => Median(modelId) * Work(settings);

    public double? Estimate(string modelId, ShapeSettings settings) => Median(Key(modelId, settings));

    // The work behind a 3D model doesn't follow its resolution, so each resolution is its own record.
    private static string Key(string modelId, ShapeSettings settings) => $"{modelId}@{settings.Resolution}";

    private static double Work(GenerationSettings settings) =>
        (double)settings.Width * settings.Height * (settings.Steps ?? 20);

    private void Add(string key, double value)
    {
        if (!_secondsPerUnit.TryGetValue(key, out var recent))
        {
            _secondsPerUnit[key] = recent = new Queue<double>();
        }

        recent.Enqueue(value);
        if (recent.Count > Window)
        {
            recent.Dequeue();
        }
    }

    private double? Median(string key)
    {
        if (!_secondsPerUnit.TryGetValue(key, out var recent))
        {
            return null;
        }

        // The lower median: a first one that includes loading the model shouldn't skew the rest.
        var ordered = recent.Order().ToArray();
        return ordered[(ordered.Length - 1) / 2];
    }
}
