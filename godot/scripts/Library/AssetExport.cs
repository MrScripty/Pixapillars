namespace Pixapillars.Library;

/// <summary>What an export did: files copied now, and files that were already there unchanged.</summary>
public sealed record ExportSummary(string Folder, int Copied, int Unchanged);

/// <summary>
/// Copies a project's files into plain folders for other programs, one per
/// group. A file keeps its name in every export, so exporting again only adds
/// what is new. Nothing is ever deleted there.
/// </summary>
public static class AssetExport
{
    /// <summary>How the files of 3D models end whose materials are kept elsewhere, since many share them.</summary>
    public const string SharesMaterials = ".usd.glb";

    public static async Task<ExportSummary> CopyAsync(
        GalleryStore store, IReadOnlyList<PictureGroup> groups, string root, CancellationToken cancellationToken, Func<string, Task<byte[]>>? pack = null)
    {
        // Worked out first, because groups may change while files are copied.
        var files = groups.SelectMany(group => FilesOf(store, group, FolderOf(root, group))).ToArray();
        var folder = groups.Count == 1 ? FolderOf(root, groups[0]) : Path.Combine(root, SafeName(groups[0].Project.Name));
        Directory.CreateDirectory(folder);
        var copied = 0;
        foreach (var (source, target) in files)
        {
            // A file with its materials put in is never the same as the one it is made of.
            var isPacked = pack is not null && source.EndsWith(SharesMaterials, StringComparison.Ordinal);
            if (isPacked ? File.Exists(target) : IsSame(source, target))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (isPacked)
            {
                // The engine makes it, which it can only do where the caller is.
                await AtomicFile.WriteAsync(target, await pack!(source), cancellationToken);
                copied++;
                continue;
            }

            await AtomicFile.CopyAsync(source, target, cancellationToken);
            copied++;
        }

        return new ExportSummary(folder, copied, files.Length - copied);
    }

    private static IEnumerable<(string Source, string Target)> FilesOf(GalleryStore store, PictureGroup group, string folder)
    {
        foreach (var image in group.Images)
        {
            // Numbers repeat between walls; the end of the id doesn't.
            var name = $"{GalleryStore.Slug(image.Wall.Prompt)}-{image.Number:D5}-{image.Id[^Math.Min(6, image.Id.Length)..]}";
            yield return (store.ImagePath(image.Wall, image), Path.Combine(folder, $"{name}.png"));
            if (image.Shape is { } shape)
            {
                yield return (store.ShapePath(image.Wall, shape), Path.Combine(folder, $"{name}.glb"));
            }
        }
    }

    private static string FolderOf(string root, PictureGroup group) =>
        Path.Combine(root, SafeName(group.Project.Name), SafeName(group.Name));

    /// <summary>The name as typed, without what a folder can't be called on any desktop.</summary>
    public static string SafeName(string name)
    {
        var allowed = string.Concat(name.Select(letter => char.IsControl(letter) || "/\\:*?\"<>|".Contains(letter) ? '-' : letter)).Trim(' ', '.');
        return allowed.Length == 0 ? "unnamed" : allowed;
    }

    private static bool IsSame(string source, string target)
    {
        var (from, to) = (new FileInfo(source), new FileInfo(target));
        return to.Exists && to.Length == from.Length && to.LastWriteTimeUtc == from.LastWriteTimeUtc;
    }
}
