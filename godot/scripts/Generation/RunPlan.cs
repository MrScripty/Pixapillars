using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>Pictures from a prompt: new ones, or changed versions of the run's sources.</summary>
public sealed record PicturePlan(
    ImageModel Model,
    string Prompt,
    GenerationSettings Settings,
    SeedMode SeedMode,
    uint FirstSeed);

/// <summary>3D models from pictures: the run's sources, or each picture the run makes.</summary>
public sealed record ShapePlan(ShapeModel Model, ShapeSettings Settings);

/// <summary>What a run makes. At least one of the two plans is set; with both, every new picture becomes a 3D model.</summary>
public sealed record RunPlan(PicturePlan? Pictures, ShapePlan? Shapes)
{
    /// <summary>How many to make from the prompt alone; null goes on until stopped.</summary>
    public int? Limit { get; init; }

    /// <summary>The pictures to work through, one after another. Null makes new ones from the prompt.</summary>
    public IReadOnlyList<string>? Sources { get; init; }

    /// <summary>How many the run will make, or null when it goes on until stopped.</summary>
    public int? Expected => Sources?.Count ?? Limit;
}
