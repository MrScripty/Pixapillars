using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>
/// Turns the stages Pumas reports into one steadily growing share and words a
/// person understands. Shares are the time each stage took in measured runs.
/// </summary>
public sealed record ShapeProgress(double Fraction, string Stage)
{
    private static readonly (string Phase, string Words, double From, double To)[] Stages =
    [
        ("preprocess", "Reading the image", 0, 0.12),
        ("DINO", "Reading the image", 0.12, 0.14),
        ("sparse", "Blocking out the form", 0.14, 0.24),
        ("shape SLAT", "Sculpting", 0.24, 0.5),
        ("FlexiDualGrid", "Building the surface", 0.5, 0.6),
        ("texture SLAT", "Painting", 0.6, 0.82),
        ("write", "Finishing the file", 0.82, 0.98),
    ];

    public static readonly ShapeProgress None = new(0, "Starting");

    public ShapeProgress Advance(JobProgress report)
    {
        var within = report.Phase.EndsWith("sampling", StringComparison.OrdinalIgnoreCase)
            ? Math.Clamp((double)report.Step / report.TotalSteps, 0, 1)
            : 0;
        foreach (var (phase, words, from, to) in Stages)
        {
            if (report.Phase.StartsWith(phase, StringComparison.OrdinalIgnoreCase))
            {
                return new ShapeProgress(Math.Max(Fraction, from + ((to - from) * within)), words);
            }
        }

        // A stage this app doesn't know yet: its own name and its place in the list still say something.
        var share = (double)(report.Step - 1) / report.TotalSteps;
        return new ShapeProgress(Math.Max(Fraction, Math.Clamp(share, 0, 0.98)), report.Phase);
    }
}
