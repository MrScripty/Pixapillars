using System.Text;
using Pixapillars.Library;

namespace Pixapillars.Shading;

/// <summary>
/// Materials that were kept to use again, each in a file of its own. A scene has copies of them, so it stays as it is when one is
/// changed or deleted here.
/// </summary>
public sealed class MaterialShelf(string folder)
{
    public const int Most = 1000;

    /// <summary>What can be read, by name. Files that can't be read are left alone.</summary>
    public IReadOnlyList<ShaderNetwork> List()
    {
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var found = new List<ShaderNetwork>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal).Take(Most))
        {
            if (Read(path) is { } network && Path.GetFileNameWithoutExtension(path) == network.Id)
            {
                found.Add(network);
            }
        }

        return [.. found.OrderBy(network => network.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public ShaderNetwork? Find(string id) => IsId(id) ? Read(PathOf(id)) : null;

    /// <summary>Keeps a material, in place of the one with the same identifier.</summary>
    /// <exception cref="IOException">It can't be written, or what is there can't be read and may be from another version of the app.</exception>
    public async Task KeepAsync(ShaderNetwork network, CancellationToken cancellationToken = default)
    {
        if (!IsId(network.Id) || !network.IsValid)
        {
            throw new ArgumentException("This isn't a material that can be kept.", nameof(network));
        }

        Directory.CreateDirectory(folder);
        if (File.Exists(PathOf(network.Id)) && Read(PathOf(network.Id)) is null)
        {
            throw new IOException($"{PathOf(network.Id)} can't be read, so it isn't replaced.");
        }

        await AtomicFile.WriteAsync(PathOf(network.Id), Encoding.UTF8.GetBytes(network.Write()), cancellationToken).ConfigureAwait(false);
    }

    public void Forget(string id)
    {
        if (IsId(id) && Read(PathOf(id)) is not null)
        {
            File.Delete(PathOf(id));
        }
    }

    private static bool IsId(string id) => NodeInput.IsName(id) && !id.Contains(':', StringComparison.Ordinal);

    private static ShaderNetwork? Read(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= ShaderNetwork.LongestFile } ? ShaderNetwork.Read(File.ReadAllText(path)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string PathOf(string id) => Path.Combine(folder, $"{id}.json");
}
