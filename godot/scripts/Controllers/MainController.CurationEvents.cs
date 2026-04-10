using Godot;
using Pixapillars.Infrastructure;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private void HandleCreateGroupPressed()
    {
        if (_appStateService == null || _groupNameInput == null)
        {
            return;
        }

        var groupName = _groupNameInput.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            _statusMessage = "Enter a group name before creating a group.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var group = _appStateService.CreateGroup(groupName);
        _appStateService.SelectGroupFilter(group.Id);
        _groupNameInput.Clear();
        _statusMessage = $"Created group: {group.Name}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleGroupSelected(long index)
    {
        if (_isUpdatingGroupList || _appStateService == null || _groupList == null)
        {
            return;
        }

        if (index < 0 || index >= _groupList.ItemCount)
        {
            return;
        }

        var groupId = _groupList.GetItemMetadata((int)index).AsString();
        if (_appStateService.SelectGroupFilter(string.IsNullOrWhiteSpace(groupId) ? null : groupId))
        {
            if (string.IsNullOrWhiteSpace(groupId))
            {
                _statusMessage = "Showing all images for the current page.";
            }
            else
            {
                var group = _appStateService.GetGroup(groupId);
                _statusMessage = group == null
                    ? "Updated image filter."
                    : $"Filtering images by group: {group.Name}.";
            }

            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
    }

    private void HandleHeartImagePressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var image = GetSelectedImage();
        if (image == null)
        {
            _statusMessage = "Select an image before toggling its heart.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var nextHeartedState = !image.IsHearted;
        _appStateService.SetHearted(image.Id, nextHeartedState);
        _statusMessage = nextHeartedState
            ? $"Hearted image {Path.GetFileName(image.LocalPath)}."
            : $"Removed heart from image {Path.GetFileName(image.LocalPath)}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleAssignGroupPressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var selectedImage = GetSelectedImage();
        if (selectedImage == null)
        {
            _statusMessage = "Select an image before assigning it to a group.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var groupId = _appStateService.CurrentSnapshot.CurrentGroupFilterId;
        if (string.IsNullOrWhiteSpace(groupId))
        {
            _statusMessage = "Select a group filter before toggling group membership.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var group = _appStateService.GetGroup(groupId);
        if (group == null)
        {
            _statusMessage = "Selected group filter is no longer available.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var wasAssigned = selectedImage.GroupIds.Contains(groupId, StringComparer.Ordinal);
        if (!_appStateService.ToggleImageGroupMembership(selectedImage.Id, groupId))
        {
            _statusMessage = "Failed to update group membership.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        _statusMessage = wasAssigned
            ? $"Removed {Path.GetFileName(selectedImage.LocalPath)} from group {group.Name}."
            : $"Added {Path.GetFileName(selectedImage.LocalPath)} to group {group.Name}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }

    private void HandleImageSelected(string imageId)
    {
        _selectedImageId = string.IsNullOrWhiteSpace(imageId) ? null : imageId;
        if (!string.Equals(_selectedImageId, _loadedPreviewImageId, StringComparison.Ordinal))
        {
            ClearLoadedPreview();
        }

        if (_appStateService != null)
        {
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
        }
    }

    private void HandleLoadPreviewPressed()
    {
        if (_appStateService == null)
        {
            return;
        }

        var image = GetSelectedImage();
        if (image == null)
        {
            _statusMessage = "Select an image before loading a full-resolution preview.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var resolvedLocalPath = PathValidator.ResolveExistingFile(image.LocalPath);
        if (resolvedLocalPath == null)
        {
            _statusMessage = "The selected image file is missing from app storage.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        var previewImage = Image.LoadFromFile(resolvedLocalPath);
        if (previewImage == null || previewImage.IsEmpty())
        {
            _statusMessage = "Failed to load the selected full-resolution image.";
            HandleSnapshotChanged(_appStateService.CurrentSnapshot);
            return;
        }

        if (_imagePreview != null)
        {
            _imagePreview.Texture = ImageTexture.CreateFromImage(previewImage);
        }

        _loadedPreviewImageId = image.Id;
        _statusMessage = $"Loaded full-resolution preview for {Path.GetFileName(image.LocalPath)}.";
        HandleSnapshotChanged(_appStateService.CurrentSnapshot);
    }
}
