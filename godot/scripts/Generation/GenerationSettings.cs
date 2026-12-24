using Pixapillars.Pumas;

namespace Pixapillars.Generation;

/// <summary>The settings one image is made with. Null means the model doesn't offer the setting.</summary>
public sealed record GenerationSettings(
    int Width,
    int Height,
    int? Steps,
    double? Guidance,
    string? Sampler,
    string? Scheduler)
{
    public static GenerationSettings DefaultsFor(ImageModel model) => new(
        (int)model.Width.Clamp(model.Width.Default ?? 1024),
        (int)model.Height.Clamp(model.Height.Default ?? 1024),
        model.Steps is { } steps ? (int)steps.Clamp(steps.Default ?? 20) : null,
        model.Guidance is { } guidance ? guidance.Clamp(guidance.Default ?? 1) : null,
        model.Sampler?.Default,
        model.Scheduler?.Default);

    /// <summary>
    /// Keeps what the model accepts and replaces the rest with its defaults.
    /// Values are always sent explicitly: left out, Pumas would apply settings
    /// saved for the model, which can differ from the defaults shown here.
    /// </summary>
    public GenerationSettings FitTo(ImageModel model)
    {
        var defaults = DefaultsFor(model);
        return new GenerationSettings(
            (int)model.Width.Clamp(Width),
            (int)model.Height.Clamp(Height),
            model.Steps is { } steps ? (int)steps.Clamp(Steps ?? defaults.Steps ?? 20) : null,
            model.Guidance is { } guidance ? guidance.Clamp(Guidance ?? defaults.Guidance ?? 1) : null,
            model.Sampler.Allow(Sampler) ?? defaults.Sampler,
            model.Scheduler.Allow(Scheduler) ?? defaults.Scheduler);
    }
}

public static class ChoiceOptions
{
    /// <summary>The value when the model offers it, otherwise null.</summary>
    public static string? Allow(this ChoiceOption? option, string? value) =>
        value is not null && option?.Values.Contains(value) == true ? value : null;
}
