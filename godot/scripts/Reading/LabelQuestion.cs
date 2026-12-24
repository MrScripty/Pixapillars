using System.Security.Cryptography;
using System.Text;
using Pixapillars.Pumas;

namespace Pixapillars.Reading;

/// <summary>
/// A question the user wants answered about every picture. The labels are kept
/// as typed: one per line, or separated by commas, each with an optional
/// description after a colon.
/// </summary>
public sealed record LabelQuestion(string Id, string Text, string Labels)
{
    public const int MaxLabels = 24;
    private const int MaxLabelLength = 60;

    public static readonly LabelQuestion Starter = new(
        "starter", "What does the image show?", "Person\nAnimal\nPlant\nObject\nBuilding\nLandscape\nVehicle");

    /// <summary>The question as a model is asked it, or null while it has no text or fewer than two labels.</summary>
    public ChoiceQuestion? Parse()
    {
        var text = Text.Trim();
        var typed = Labels.Trim();
        var separators = typed.Contains('\n') || typed.Contains(':') ? new[] { '\n' } : ['\n', ','];
        var labels = new List<(string Label, string? Description)>();
        foreach (var entry in typed.Split(separators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':', 2, StringSplitOptions.TrimEntries);
            var label = parts[0].Length > MaxLabelLength ? parts[0][..MaxLabelLength].TrimEnd() : parts[0];
            if (label.Length > 0
                && labels.Count < MaxLabels
                && !labels.Any(item => item.Label.Equals(label, StringComparison.OrdinalIgnoreCase)))
            {
                labels.Add((label, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null));
            }
        }

        return text.Length > 0 && labels.Count >= 2 ? new ChoiceQuestion(text, labels) : null;
    }

    /// <summary>
    /// Names exactly this wording. Answers are kept under it, so changing a
    /// question never shows answers to another one, and changing it back finds them again.
    /// </summary>
    public static string KeyOf(ChoiceQuestion question)
    {
        var content = new StringBuilder(question.Text);
        foreach (var (label, description) in question.Labels)
        {
            content.Append('\n').Append(label).Append('\t').Append(description);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString())))[..16].ToLowerInvariant();
    }
}
