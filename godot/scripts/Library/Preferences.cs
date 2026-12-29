using System.Text.Json;
using System.Text.Json.Serialization;
using Pixapillars.Generation;
using Pixapillars.Passes;
using Pixapillars.Pumas;
using Pixapillars.Reading;

namespace Pixapillars.Library;

public enum MakeMode
{
    Pictures,
    Shapes,
}

/// <summary>What the app remembers between launches.</summary>
public sealed record Preferences
{
    public int SchemaVersion { get; init; } = 1;

    public string Prompt { get; init; } = string.Empty;

    public MakeMode Making { get; init; }

    /// <summary>Whether 3D models are made from the pictures on the wall instead of new ones.</summary>
    public bool ShapesFromWall { get; init; }

    /// <summary>Whether making pictures means changing the ones shown instead of making new ones from the prompt.</summary>
    public bool ChangesShown { get; init; }

    /// <summary>How to change them.</summary>
    public string ChangePrompt { get; init; } = string.Empty;

    /// <summary>The library identifier of the chosen picture model; aliases can change.</summary>
    public string? ModelId { get; init; }

    public string? ShapeModelId { get; init; }

    public string? LabelModelId { get; init; }

    public string? SearchModelId { get; init; }

    public string? VideoModelId { get; init; }

    public Dictionary<string, GenerationSettings> SettingsByModel { get; init; } = [];

    public Dictionary<string, ShapeSettings> ShapeSettingsByModel { get; init; } = [];

    public IReadOnlyList<LabelQuestion> Questions { get; init; } = [LabelQuestion.Starter];

    /// <summary>Whether new pictures are labelled as they are made.</summary>
    public bool LabelsNewPictures { get; init; }

    /// <summary>Whether new pictures are made searchable as they are made, instead of at the first search.</summary>
    public bool IndexesNewPictures { get; init; }

    public SeedMode SeedMode { get; init; } = SeedMode.Random;

    public uint FirstSeed { get; init; } = 1;

    public int? Limit { get; init; }

    /// <summary>The long edge of pictures rendered from scenes.</summary>
    public int RenderEdge { get; init; } = 1920;

    /// <summary>Whether all shots of a scene are rendered in one go.</summary>
    public bool RendersAllShots { get; init; }

    /// <summary>What is saved beside rendered pictures for other programs.</summary>
    public PassChoice Passes { get; init; } = new();

    /// <summary>Whether an image model finishes rendered pictures.</summary>
    public bool FinishesRenders { get; init; }

    /// <summary>How many versions it makes of each.</summary>
    public int FinishVersions { get; init; } = 1;

    /// <summary>How many versions are made of each asset in one go, or null to go on until stopped.</summary>
    public int? AssetVersions { get; init; } = 4;

    /// <summary>How large the pictures on a board are, from 0 to 2.</summary>
    public int BoardSize { get; init; } = 1;

    /// <summary>Whether a scene shows its timeline below instead of the images.</summary>
    public bool ShowsTimeline { get; init; }

    /// <summary>What others see as the author of versions and notes.</summary>
    public string AuthorName { get; init; } = string.Empty;

    /// <summary>Tells the user's own notes from those of others. It is made up once and says nothing about them.</summary>
    public string? AuthorId { get; init; }

    /// <summary>Whether programs can read the projects and work on them. The user decides, so at first they can't.</summary>
    public bool LetsAgentsIn { get; init; }

    public double TileHeight { get; init; } = 260;

    /// <summary>Interface zoom chosen with Ctrl and + or -; null follows the screen.</summary>
    public double? Zoom { get; init; }

    public string? PumasAddress { get; init; }

    public string? ModelIdFor(ModelJob job) => job switch
    {
        ModelJob.Pictures => ModelId,
        ModelJob.Shapes => ShapeModelId,
        ModelJob.Labels => LabelModelId,
        ModelJob.Videos => VideoModelId,
        _ => SearchModelId,
    };

    public Preferences WithModel(ModelJob job, string modelId) => job switch
    {
        ModelJob.Pictures => this with { ModelId = modelId },
        ModelJob.Shapes => this with { ShapeModelId = modelId },
        ModelJob.Labels => this with { LabelModelId = modelId },
        ModelJob.Videos => this with { VideoModelId = modelId },
        _ => this with { SearchModelId = modelId },
    };
}

public sealed class PreferencesStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly SemaphoreSlim _writes = new(1, 1);

    /// <summary>Returns the saved preferences. An unreadable file is set aside, not overwritten.</summary>
    public (Preferences Value, bool SetAside) Load()
    {
        if (!File.Exists(path))
        {
            return (new Preferences(), false);
        }

        try
        {
            if (JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(path), Json) is
                {
                    SchemaVersion: 1, SettingsByModel: not null, ShapeSettingsByModel: not null, Questions: not null,
                } saved
                && saved.Questions.All(question => question is { Id: not null, Text: not null, Labels: not null }))
            {
                return (saved with { Passes = saved.Passes ?? new(), Prompt = saved.Prompt ?? string.Empty, AuthorName = saved.AuthorName ?? string.Empty, ChangePrompt = saved.ChangePrompt ?? string.Empty }, false);
            }
        }
        catch (JsonException)
        {
            // Set aside below.
        }

        File.Move(path, $"{path}.unreadable-{DateTimeOffset.Now:yyyyMMddHHmmss}");
        return (new Preferences(), true);
    }

    public async Task SaveAsync(Preferences preferences)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try
        {
            await AtomicFile.WriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(preferences, Json), CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            _writes.Release();
        }
    }
}
