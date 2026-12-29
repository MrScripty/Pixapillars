using Godot;
using Pixapillars.Library;
using Pixapillars.Shading;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>Opens materials from MaterialX files and writes them as such.</summary>
public sealed class MaterialFiles(Studio studio)
{
    public const string Extension = ".mtlx";
    private const string ImageFolder = "textures";

    public static bool CanBe(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads the materials of a file and says what can't be shown of them.</summary>
    /// <param name="path">The file.</param>
    /// <param name="give">Gets the material when there is only one, and says whether it has a use for it. Otherwise they are kept to choose from.</param>
    public async Task OpenAsync(string path, Func<ShaderNetwork, bool>? give = null)
    {
        if (studio.Usd.Step is not null)
        {
            studio.Say("Wait until the other file is done.");
            return;
        }

        if (UsdDesk.FindPython() is not { } python)
        {
            studio.Usd.WaitFor(path, () => OpenAsync(path, give));
            return;
        }

        var name = Path.GetFileName(path);
        MaterialFile? found = null;
        await studio.Usd.WorkAsync($"Opening {name}", async cancellationToken =>
        {
            var folder = Directory.CreateTempSubdirectory("pixapillars-material-").FullName;
            try
            {
                var (kinds, made) = (Path.Combine(folder, "kinds.json"), Path.Combine(folder, "made"));
                Directory.CreateDirectory(made);
                await File.WriteAllTextAsync(kinds, NodeKinds.Describe(), cancellationToken);
                await UsdDesk.Helper(python).RunAsync(["material", path, made, kinds], null, cancellationToken);
                found = await BringAsync(await MaterialFile.ReadAsync(made, cancellationToken), made, cancellationToken);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }, name);
        if (found is null)
        {
            return;
        }

        if (!(found.Materials.Count == 1 && give?.Invoke(found.Materials[0]) == true) && !await KeepAsync(found.Materials))
        {
            return;
        }

        if (found.Notes.Count > 0 || found.Materials.Count == 0)
        {
            studio.Say($"{name}: {(found.Notes.Count > 0 ? found.Summary() : "There is no material in it.")}");
        }
    }

    private async Task<bool> KeepAsync(IReadOnlyList<ShaderNetwork> materials)
    {
        foreach (var network in materials)
        {
            if (!await studio.Desk.KeepMaterialAsync(network))
            {
                return false;
            }
        }

        if (materials.Count > 0)
        {
            studio.Say(materials.Count == 1 ? $"{materials[0].Name} is kept. Choose it for an object of a scene under Look." : $"{materials.Count} materials are kept. Choose them for objects of a scene under Look.");
        }

        return true;
    }

    /// <summary>Copies the images of materials to those that all scenes use.</summary>
    private async Task<MaterialFile> BringAsync(MaterialFile file, string folder, CancellationToken cancellationToken)
    {
        var kept = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = file.Notes.ToList();
        foreach (var (network, image) in file.Materials.SelectMany(network => network.Images.Select(image => (network, image))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (kept.ContainsKey(image))
            {
                continue;
            }

            try
            {
                kept[image] = await studio.Textures.AddAsync(Path.Combine(folder, image), file.Images.GetValueOrDefault(image));
            }
            catch (InvalidDataException)
            {
                kept[image] = null;
                notes.Add(new UsdNote(network.Name, "An image of it can't be read", "gone"));
            }
        }

        return file with { Materials = [.. file.Materials.Select(network => network with { Id = Guid.NewGuid().ToString("N"), Nodes = [.. network.Nodes.Select(node => WithImages(node, kept))] })], Notes = notes };
    }

    private static ShaderNode WithImages(ShaderNode node, IReadOnlyDictionary<string, string?> kept) => node.Inputs.All(input => input.Image is null)
        ? node
        : node with { Inputs = [.. node.Inputs.Select(input => input.Image is { } image ? input with { Image = kept[image] } : input).Where(input => input is not { Image: null, From: null, Value: null })] };

    /// <summary>Writes a material with its images into a folder of its own, and shows it.</summary>
    public async Task WriteAsync(ShaderNetwork network)
    {
        var name = AssetExport.SafeName(network.Name);
        var folder = Free(Path.Combine(studio.Exports, "Materials", name));
        var unfinished = $"{folder}.unfinished";
        try
        {
            var lost = await Task.Run(() => Write(network, name, unfinished, studio.Textures.PathOf));
            Directory.Move(unfinished, folder);
            studio.Say($"{network.Name} was saved as a MaterialX file.{string.Concat(lost.Select(words => $" {words}"))}");
            OS.ShellOpen(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The material couldn't be saved. {error.Message}");
        }
        finally
        {
            if (Directory.Exists(unfinished))
            {
                Directory.Delete(unfinished, recursive: true);
            }
        }
    }

    private static IReadOnlyList<string> Write(ShaderNetwork network, string name, string folder, Func<string, string> pathOf)
    {
        Directory.CreateDirectory(folder);
        var graph = FileGraphs.Of(network, new FileObject());
        var notes = graph.Notes.ToList();
        foreach (var image in graph.Images)
        {
            if (!File.Exists(pathOf(image)))
            {
                notes.Add($"The image {image} is gone.");
                continue;
            }

            Directory.CreateDirectory(Path.Combine(folder, ImageFolder));
            File.Copy(pathOf(image), Path.Combine(folder, ImageFolder, image));
        }

        using var to = File.Create(Path.Combine(folder, $"{name}{Extension}"));
        MaterialXWriter.Write(to, graph, network.Name, image => $"{ImageFolder}/{image}");
        return notes;
    }

    private static string Free(string folder) => Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? folder : $"{folder} {number}").First(path => !Directory.Exists(path));
}
