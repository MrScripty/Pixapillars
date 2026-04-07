namespace Pixapillars.Infrastructure;

public sealed class GeneratedImageStore
{
    private readonly AppPaths _appPaths;

    public GeneratedImageStore(AppPaths appPaths)
    {
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
    }

    public async Task<IReadOnlyList<ImportedImageAsset>> ImportFilesAsync(
        string pageId,
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        ArgumentNullException.ThrowIfNull(sourcePaths);

        var imported = new List<ImportedImageAsset>();
        if (sourcePaths.Count == 0)
        {
            return imported;
        }

        var pageImageDirectory = Path.Combine(_appPaths.ImageRoot, pageId);
        Directory.CreateDirectory(pageImageDirectory);

        foreach (var sourcePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedSourcePath = PathValidator.ResolveExistingFile(sourcePath);
            if (resolvedSourcePath == null)
            {
                continue;
            }

            var extension = Path.GetExtension(resolvedSourcePath);
            var targetFileName = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}{extension}";
            var targetPath = Path.Combine(pageImageDirectory, targetFileName);

            await using var sourceStream = File.OpenRead(resolvedSourcePath);
            await using var targetStream = File.Create(targetPath);
            await sourceStream.CopyToAsync(targetStream, cancellationToken);

            imported.Add(new ImportedImageAsset(
                targetPath,
                targetPath,
                DateTimeOffset.UtcNow));
        }

        return imported;
    }
}

public sealed record ImportedImageAsset(
    string LocalPath,
    string ThumbnailPath,
    DateTimeOffset ImportedAt);
