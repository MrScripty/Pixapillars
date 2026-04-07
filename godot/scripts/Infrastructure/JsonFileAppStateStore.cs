using System.Text.Json;
using Pixapillars.Models;

namespace Pixapillars.Infrastructure;

public sealed class JsonFileAppStateStore : IAppStateStore
{
    private readonly string _stateFilePath;

    public JsonFileAppStateStore(string stateFilePath)
    {
        _stateFilePath = stateFilePath ?? throw new ArgumentNullException(nameof(stateFilePath));
    }

    public async Task<AppStateDocument?> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_stateFilePath))
        {
            return null;
        }

        await using var stream = File.OpenRead(_stateFilePath);
        var document = await JsonSerializer.DeserializeAsync<AppStateDocument>(
            stream,
            AppJson.Default,
            cancellationToken);

        return document;
    }

    public async Task SaveAsync(AppStateDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        var directory = Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempFilePath = $"{_stateFilePath}.tmp";
        await using (var stream = File.Create(tempFilePath))
        {
            await JsonSerializer.SerializeAsync(
                stream,
                document,
                AppJson.Default,
                cancellationToken);
        }

        File.Move(tempFilePath, _stateFilePath, overwrite: true);
    }
}
