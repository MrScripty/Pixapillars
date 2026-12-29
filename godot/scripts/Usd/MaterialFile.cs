using System.Text.Json;
using Pixapillars.Shading;

namespace Pixapillars.Usd;

/// <summary>What the helper found in a MaterialX file. The images of the materials are in the same folder.</summary>
/// <param name="Materials">Its materials. Their identifiers are all the same, so they need new ones.</param>
/// <param name="Images">What its images are called in the folder, and what they were called before.</param>
/// <param name="Notes">What can't be shown as it is in the file.</param>
public sealed record MaterialFile(IReadOnlyList<ShaderNetwork> Materials, IReadOnlyDictionary<string, string> Images, IReadOnlyList<UsdNote> Notes)
{
    public const string FileName = "materials.json";
    private const long LargestFile = 64L << 20;

    public static async Task<MaterialFile> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, FileName);
        if (new FileInfo(path) is not { Exists: true, Length: <= LargestFile })
        {
            throw new UsdException("What was found in the file can't be read.");
        }

        return Read(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
    }

    /// <exception cref="UsdException">It isn't what the helper writes.</exception>
    public static MaterialFile Read(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var notes = document.RootElement.GetProperty("missing").EnumerateArray()
                .Select(note => new UsdNote(note.GetProperty("path").GetString() ?? string.Empty, note.GetProperty("words").GetString() ?? string.Empty, note.GetProperty("kind").GetString() ?? string.Empty)).ToList();
            var materials = new List<ShaderNetwork>();
            foreach (var entry in document.RootElement.GetProperty("materials").EnumerateArray())
            {
                if (ShaderNetwork.Read(entry.GetRawText()) is not { } network)
                {
                    notes.Add(new UsdNote(entry.GetProperty("name").GetString() ?? string.Empty, "This material can't be read", "gone"));
                    continue;
                }

                materials.Add(entry.TryGetProperty("arranged", out var isArranged) && isArranged.ValueKind == JsonValueKind.True ? network : NodeLayout.Arrange(network));
            }

            var images = document.RootElement.GetProperty("images").EnumerateObject().ToDictionary(image => image.Name, image => image.Value.GetString() ?? image.Name, StringComparer.Ordinal);
            return new MaterialFile(materials, images, notes);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UsdException("What was found in the file can't be read.", error);
        }
    }

    /// <summary>What has to be known about it, in a few words.</summary>
    public string Summary(int most = 3)
    {
        var words = Notes.GroupBy(note => note.Words).Select(group => $"{group.First().Path}: {group.Key}.").ToArray();
        return string.Join(' ', words.Take(most)) + (words.Length > most ? $" And {words.Length - most} more." : string.Empty);
    }
}
