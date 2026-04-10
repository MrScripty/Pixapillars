using Godot;
using Pixapillars.Models;
using Pixapillars.Services;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private void ConfigureSeedControls()
    {
        if (_seedModeOption == null)
        {
            return;
        }

        _isUpdatingSeedControls = true;
        _seedModeOption.Clear();
        _seedModeOption.AddItem("Auto Advance", (int)SeedMode.Auto);
        _seedModeOption.AddItem("Fixed", (int)SeedMode.Fixed);
        _seedModeOption.AddItem("Randomize", (int)SeedMode.Randomize);
        _seedModeOption.Select(GetSeedModeIndex(SeedMode.Randomize));
        _isUpdatingSeedControls = false;
    }

    private void SyncSeedControls(AppSnapshot snapshot)
    {
        if (_seedModeOption == null || _seedInput == null)
        {
            return;
        }

        var settings = string.IsNullOrWhiteSpace(snapshot.CurrentPageId)
            ? null
            : snapshot.PageGenerationSettings.FirstOrDefault(
                candidate => string.Equals(candidate.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
                ?? _appStateService?.GetGenerationSettingsForPage(snapshot.CurrentPageId);

        _isUpdatingSeedControls = true;
        _seedModeOption.Disabled = settings == null;
        if (settings != null)
        {
            _seedModeOption.Select(GetSeedModeIndex(settings.SeedMode));
            _seedInput.Value = settings.BaseSeed;
        }
        _isUpdatingSeedControls = false;
    }

    private void HandleSeedModeSelected(long index)
    {
        if (_isUpdatingSeedControls)
        {
            return;
        }

        ApplySeedControlSettings((int)index);
    }

    private void HandleSeedInputValueChanged(double _)
    {
        if (_isUpdatingSeedControls)
        {
            return;
        }

        ApplySeedControlSettings(_seedModeOption?.Selected ?? 0);
    }

    private void ApplySeedControlSettings(int selectedModeIndex)
    {
        if (_appStateService == null || _generationSeedService == null || _seedInput == null)
        {
            return;
        }

        var currentPage = _appStateService.GetCurrentPage();
        if (currentPage == null)
        {
            return;
        }

        var seedMode = GetSeedModeForIndex(selectedModeIndex);
        var baseSeed = (int)Math.Clamp(
            Math.Round(_seedInput.Value),
            0.0,
            GenerationSeedService.MaxSeed);
        _generationSeedService.ConfigureSeedMode(currentPage.Id, seedMode, baseSeed);
        _statusMessage = seedMode switch
        {
            SeedMode.Fixed => $"Seed fixed at {baseSeed}.",
            SeedMode.Randomize => "Seed will randomize for each generated image.",
            _ => $"Seed will auto-advance from {baseSeed}.",
        };
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private static int GetSeedModeIndex(SeedMode seedMode)
    {
        return seedMode switch
        {
            SeedMode.Fixed => 1,
            SeedMode.Randomize => 2,
            _ => 0,
        };
    }

    private static SeedMode GetSeedModeForIndex(int index)
    {
        return index switch
        {
            1 => SeedMode.Fixed,
            2 => SeedMode.Randomize,
            _ => SeedMode.Auto,
        };
    }
}
