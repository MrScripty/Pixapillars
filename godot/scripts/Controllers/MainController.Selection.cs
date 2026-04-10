using Godot;
using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private void SyncSelectedImageDetails(AppSnapshot snapshot)
    {
        var selectedImage = GetSelectedImage();
        if (selectedImage == null
            || !string.Equals(selectedImage.PageId, snapshot.CurrentPageId, StringComparison.Ordinal)
            || !MatchesCurrentGroupFilter(selectedImage, snapshot.CurrentGroupFilterId))
        {
            _selectedImageId = null;
            ClearLoadedPreview();
            if (_selectedImageLabel != null)
            {
                _selectedImageLabel.Text = "Selected Image: none";
            }
            if (_loadPreviewButton != null)
            {
                _loadPreviewButton.Disabled = true;
            }
            return;
        }

        if (_selectedImageLabel != null)
        {
            var heartSuffix = selectedImage.IsHearted ? " [hearted]" : string.Empty;
            var previewSuffix = string.Equals(selectedImage.Id, _loadedPreviewImageId, StringComparison.Ordinal)
                ? " [preview loaded]"
                : string.Empty;
            var groupNames = selectedImage.GroupIds
                .Select(groupId => _appStateService?.GetGroup(groupId)?.Name)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Cast<string>()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            var groupSuffix = groupNames.Length == 0
                ? string.Empty
                : $" Groups: {string.Join(", ", groupNames)}.";
            _selectedImageLabel.Text = $"Selected Image: {Path.GetFileName(selectedImage.LocalPath)}{heartSuffix}{previewSuffix}{groupSuffix}";
        }

        if (_loadPreviewButton != null)
        {
            _loadPreviewButton.Disabled = string.Equals(
                selectedImage.Id,
                _loadedPreviewImageId,
                StringComparison.Ordinal);
        }
    }

    private ImageRecord? GetSelectedImage()
    {
        return _appStateService == null || string.IsNullOrWhiteSpace(_selectedImageId)
            ? null
            : _appStateService.GetImage(_selectedImageId);
    }

    private void ClearLoadedPreview()
    {
        if (_imagePreview != null)
        {
            _imagePreview.Texture = null;
        }

        _loadedPreviewImageId = null;
    }
}
