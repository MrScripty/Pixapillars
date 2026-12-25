using Godot;
using Pixapillars.Pumas;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Chooses the model for one job from everything Pumas has for it, and loads it.</summary>
public partial class ModelPicker : VBoxContainer
{
    private const string LoadPrefix = "load:";
    private readonly Studio _studio;
    private readonly ModelJob _job;
    private readonly Dropdown _models;
    private readonly UiButton _load = new("Load");
    private readonly Label _note = Layouts.Paragraph(string.Empty, 13);

    public ModelPicker(Studio studio, PopoverLayer popovers, ModelJob job, string meaning)
    {
        (_studio, _job) = (studio, job);
        this.Gap(8);
        _models = new Dropdown(popovers, meaning);
        this.With(_models, _load, _note);
        _models.Chosen += Choose;
        _load.Pressed += () =>
        {
            if (_studio.Models.ToLoad(_job) is { } model)
            {
                _ = _studio.Models.LoadAsync(model);
            }
        };
        studio.Changed += Refresh;
    }

    private void Choose(string value)
    {
        var models = _studio.Models;
        if (value.StartsWith(LoadPrefix, StringComparison.Ordinal))
        {
            if (models.Installed(_job).FirstOrDefault(model => model.ModelId == value[LoadPrefix.Length..]) is { } installed)
            {
                _ = models.LoadAsync(installed);
            }
        }
        else if (models.Served(_job).FirstOrDefault(model => model.ModelId == value) is { } served)
        {
            models.Choose(served);
        }
    }

    private void Refresh()
    {
        var models = _studio.Models;
        var isLoading = models.Loading is not null;
        var installed = models.Installed(_job).ToArray();
        var choices = models.Served(_job)
            .Select(model => new Choice(
                model.ModelId,
                model.DisplayName,
                model.Available ? null : model.UnavailableReason,
                model.Available,
                installed.Length > 0 ? "Loaded" : null))
            .Concat(installed.Select(model => new Choice(
                LoadPrefix + model.ModelId,
                model.DisplayName,
                $"Load, {model.SizeBytes / 1e9:0.#} GB",
                !isLoading,
                "Installed in Pumas")))
            .ToArray();
        var waiting = models.ToLoad(_job);
        var loadingHere = models.LoadingFor == _job;
        _models.Disabled = choices.Length == 0 || loadingHere;
        _models.Show(
            choices,
            loadingHere ? null : models.Current(_job)?.ModelId ?? (waiting is null ? null : LoadPrefix + waiting.ModelId),
            loadingHere ? models.Loading! : models.Missing(_job) ?? "Choose a model");

        // The other two are loaded by the first job that needs them.
        _load.Visible = waiting is not null && !loadingHere && _job is ModelJob.Pictures or ModelJob.Shapes or ModelJob.Videos;
        _load.Disabled = isLoading;
        _load.Show($"Load {waiting?.DisplayName}", null, ButtonKind.Filled);
        _load.TooltipText = waiting?.NeedsFlux3Setup == true
            ? "Also registers the text encoder and VAE that FLUX.3 needs in your Pumas library"
            : string.Empty;

        var textOnly = models.TextOnly(_job);
        var problem = models.Problem(_job);
        _note.Text = problem
            ?? (textOnly > 0 && _job is ModelJob.Labels or ModelJob.Search
                ? $"{Words.Count(textOnly, "other model", "other models")} in Pumas can only read text."
                : string.Empty);
        _note.Visible = _note.Text.Length > 0;
        _note.AddThemeColorOverride("font_color", problem is null ? Palette.Muted : Palette.Danger);
    }
}
