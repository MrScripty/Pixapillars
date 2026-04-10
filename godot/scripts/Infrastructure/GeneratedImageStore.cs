using Godot;

namespace Pixapillars.Infrastructure;

public sealed class GeneratedImageStore
{
    private const int ThumbnailMaxEdge = 256;
    private readonly AppPaths _appPaths;

    public GeneratedImageStore(AppPaths appPaths)
    {
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
    }

    public async Task<IReadOnlyList<ImportedImageAsset>> ImportFilesAsync(
        string pageId,
        IReadOnlyList<string> sourcePaths,
        string allowedSourceRoot,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(allowedSourceRoot);

        var imported = new List<ImportedImageAsset>();
        if (sourcePaths.Count == 0)
        {
            return imported;
        }

        var pageImageDirectory = Path.Combine(_appPaths.ImageRoot, pageId);
        var pageThumbnailDirectory = Path.Combine(_appPaths.ThumbnailRoot, pageId);
        Directory.CreateDirectory(pageImageDirectory);
        Directory.CreateDirectory(pageThumbnailDirectory);

        foreach (var sourcePath in sourcePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedSourcePath = ResolveImportSourcePath(sourcePath, allowedSourceRoot);
            if (resolvedSourcePath == null)
            {
                continue;
            }

            var extension = Path.GetExtension(resolvedSourcePath);
            var assetId = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";
            var targetFileName = $"{assetId}{extension}";
            var targetPath = Path.Combine(pageImageDirectory, targetFileName);
            var thumbnailPath = Path.Combine(pageThumbnailDirectory, $"{assetId}.png");

            await using var sourceStream = File.OpenRead(resolvedSourcePath);
            await using var targetStream = File.Create(targetPath);
            await sourceStream.CopyToAsync(targetStream, cancellationToken);

            var thumbnailGenerated = await CreateThumbnailAsync(
                targetPath,
                thumbnailPath,
                cancellationToken);

            imported.Add(new ImportedImageAsset(
                targetPath,
                thumbnailGenerated ? thumbnailPath : targetPath,
                DateTimeOffset.UtcNow));
        }

        return imported;
    }

    public async Task<IReadOnlyList<ImportedImageAsset>> ImportBase64PngsAsync(
        string pageId,
        IReadOnlyList<string> imagePayloads,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pageId);
        ArgumentNullException.ThrowIfNull(imagePayloads);

        var imported = new List<ImportedImageAsset>();
        if (imagePayloads.Count == 0)
        {
            return imported;
        }

        var pageImageDirectory = Path.Combine(_appPaths.ImageRoot, pageId);
        var pageThumbnailDirectory = Path.Combine(_appPaths.ThumbnailRoot, pageId);
        Directory.CreateDirectory(pageImageDirectory);
        Directory.CreateDirectory(pageThumbnailDirectory);

        foreach (var payload in imagePayloads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryDecodeBase64Image(payload, out var imageBytes))
            {
                continue;
            }

            var assetId = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";
            var targetPath = Path.Combine(pageImageDirectory, $"{assetId}.png");
            var thumbnailPath = Path.Combine(pageThumbnailDirectory, $"{assetId}.png");

            await File.WriteAllBytesAsync(targetPath, imageBytes, cancellationToken);
            var thumbnailGenerated = await CreateThumbnailAsync(
                targetPath,
                thumbnailPath,
                cancellationToken);

            imported.Add(new ImportedImageAsset(
                targetPath,
                thumbnailGenerated ? thumbnailPath : targetPath,
                DateTimeOffset.UtcNow));
        }

        return imported;
    }

    public static string? ResolveImportSourcePath(string sourcePath, string allowedSourceRoot)
    {
        return PathValidator.ValidateExistingFileWithinRoot(sourcePath, allowedSourceRoot);
    }

    public static bool TryDecodeBase64Image(string? payload, out byte[] imageBytes)
    {
        imageBytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(payload))
        {
            return false;
        }

        var normalized = payload.Trim();
        var commaIndex = normalized.IndexOf(',');
        if (normalized.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) && commaIndex >= 0)
        {
            normalized = normalized[(commaIndex + 1)..];
        }

        try
        {
            imageBytes = Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            return false;
        }

        return IsKnownImageHeader(imageBytes);
    }

    private static bool IsKnownImageHeader(byte[] bytes)
    {
        return bytes.Length >= 8
            && bytes[0] == 0x89
            && bytes[1] == 0x50
            && bytes[2] == 0x4E
            && bytes[3] == 0x47
            && bytes[4] == 0x0D
            && bytes[5] == 0x0A
            && bytes[6] == 0x1A
            && bytes[7] == 0x0A;
    }

    private static Task<bool> CreateThumbnailAsync(
        string sourcePath,
        string thumbnailPath,
        CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var image = Image.LoadFromFile(sourcePath);
            if (image == null || image.IsEmpty())
            {
                return false;
            }

            var originalWidth = image.GetWidth();
            var originalHeight = image.GetHeight();
            if (originalWidth <= 0 || originalHeight <= 0)
            {
                return false;
            }

            var scale = Math.Min(
                1.0f,
                Math.Min(
                    (float)ThumbnailMaxEdge / originalWidth,
                    (float)ThumbnailMaxEdge / originalHeight));

            var thumbnailWidth = Math.Max(1, (int)Math.Round(originalWidth * scale));
            var thumbnailHeight = Math.Max(1, (int)Math.Round(originalHeight * scale));

            if (thumbnailWidth != originalWidth || thumbnailHeight != originalHeight)
            {
                image.Resize(thumbnailWidth, thumbnailHeight, Image.Interpolation.Trilinear);
            }

            return image.SavePng(thumbnailPath) == Error.Ok;
        }, cancellationToken);
    }
}

public sealed record ImportedImageAsset(
    string LocalPath,
    string ThumbnailPath,
    DateTimeOffset ImportedAt);
