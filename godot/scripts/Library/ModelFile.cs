using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Library;

/// <summary>Checks a 3D model from elsewhere before anything reads it.</summary>
public static class ModelFile
{
    public const long Largest = 1_000_000_000;

    /// <summary>What can be read, for the window that asks for files.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".glb", ".gltf", ".fbx"];

    public static bool CanBe(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>Whether everything the model needs is in this one file.</summary>
    /// <exception cref="InvalidDataException">The file can't be used, with the reason for the user.</exception>
    public static bool Check(string path)
    {
        if (!CanBe(path))
        {
            throw new InvalidDataException("Only GLB, glTF and FBX files can be imported.");
        }

        if (new FileInfo(path) is not { Exists: true, Length: > 0 } file)
        {
            throw new InvalidDataException("The file is gone or empty.");
        }

        if (file.Length > Largest)
        {
            throw new InvalidDataException($"The file is too large. Up to {Largest / 1_000_000_000} GB can be imported.");
        }

        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".glb":
                return CheckLinks(Glb.Describe(File.ReadAllBytes(path)), path);
            case ".gltf":
                try
                {
                    CheckLinks(JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject ?? throw new InvalidDataException("This isn't a glTF file."), path);
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException("This isn't a glTF file.", error);
                }

                return false;
            default:
                return false;
        }
    }

    /// <summary>The files it names must lie beside it: a model has no business reading anything else.</summary>
    private static bool CheckLinks(JsonObject document, string path)
    {
        var folder = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(path))!) + Path.DirectorySeparatorChar;
        var isWhole = true;
        foreach (var item in new[] { "buffers", "images" }.SelectMany(name => (document[name] as JsonArray ?? []).OfType<JsonObject>()))
        {
            if (item["uri"] is not JsonValue value || !value.TryGetValue<string>(out var link) || link.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            isWhole = false;
            var target = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(link)));
            if (link.Contains("://", StringComparison.Ordinal) || !target.StartsWith(folder, StringComparison.Ordinal))
            {
                throw new InvalidDataException("The model refers to files outside its folder.");
            }

            if (!File.Exists(target))
            {
                throw new InvalidDataException($"{Path.GetFileName(target)}, which belongs to the model, is missing. It must be in the same folder.");
            }
        }

        return isWhole;
    }
}
