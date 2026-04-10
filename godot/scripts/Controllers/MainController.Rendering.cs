using Godot;
using Pixapillars.Infrastructure;
using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private void HandleSnapshotChanged(AppSnapshot snapshot)
    {
        SyncPageList(snapshot);
        SyncCurrentPage(snapshot);
        SyncSeedControls(snapshot);
        SyncJobList(snapshot);
        SyncGroupList(snapshot);
        SyncImageList(snapshot);
        SyncSelectedImageDetails(snapshot);

        if (_statusLabel == null)
        {
            return;
        }

        _statusLabel.Text = BuildStatusText(snapshot, _statusMessage);
    }

    private void SyncPageList(AppSnapshot snapshot)
    {
        if (_pageList == null)
        {
            return;
        }

        _isUpdatingPageList = true;
        _pageList.Clear();

        var selectedIndex = -1;
        for (var index = 0; index < snapshot.Pages.Count; index++)
        {
            var page = snapshot.Pages[index];
            _pageList.AddItem(page.Prompt);
            _pageList.SetItemMetadata(index, page.Id);
            if (string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal))
            {
                selectedIndex = index;
            }
        }

        if (selectedIndex >= 0)
        {
            _pageList.Select(selectedIndex);
        }

        _isUpdatingPageList = false;
    }

    private void SyncCurrentPage(AppSnapshot snapshot)
    {
        if (_currentPageLabel == null)
        {
            return;
        }

        var currentPage = snapshot.Pages.FirstOrDefault(
            page => string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal));

        _currentPageLabel.Text = currentPage == null
            ? "Current Page: none"
            : $"Current Page: {BuildPreviewText(currentPage.Prompt, StatusPromptPreviewLength)}";
    }

    private void SyncJobList(AppSnapshot snapshot)
    {
        if (_jobList == null)
        {
            return;
        }

        _jobList.Clear();

        var jobs = snapshot.Jobs
            .Where(job => string.Equals(job.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
            .ToArray();

        if (jobs.Length == 0)
        {
            _jobList.AddItem("No generation jobs for this page.");
            return;
        }

        foreach (var job in jobs)
        {
            var statusMessage = string.IsNullOrWhiteSpace(job.StatusMessage)
                ? string.Empty
                : $" - {BuildPreviewText(job.StatusMessage, 56)}";
            _jobList.AddItem($"{job.State}: {BuildPreviewText(job.Prompt, 44)}{statusMessage}");
        }
    }

    private void SyncGroupList(AppSnapshot snapshot)
    {
        if (_groupList == null)
        {
            return;
        }

        _isUpdatingGroupList = true;
        _groupList.Clear();

        _groupList.AddItem("All Images");
        _groupList.SetItemMetadata(0, string.Empty);

        var selectedIndex = string.IsNullOrWhiteSpace(snapshot.CurrentGroupFilterId) ? 0 : -1;
        for (var index = 0; index < snapshot.Groups.Count; index++)
        {
            var group = snapshot.Groups[index];
            var itemIndex = index + 1;
            _groupList.AddItem(group.Name);
            _groupList.SetItemMetadata(itemIndex, group.Id);

            if (string.Equals(group.Id, snapshot.CurrentGroupFilterId, StringComparison.Ordinal))
            {
                selectedIndex = itemIndex;
            }
        }

        if (selectedIndex >= 0)
        {
            _groupList.Select(selectedIndex);
        }

        _isUpdatingGroupList = false;
    }

    private void SyncImageList(AppSnapshot snapshot)
    {
        if (_imageGrid == null)
        {
            return;
        }

        foreach (var child in _imageGrid.GetChildren())
        {
            if (child is Node node)
            {
                node.QueueFree();
            }
        }

        var images = snapshot.Images
            .Where(image => string.Equals(image.PageId, snapshot.CurrentPageId, StringComparison.Ordinal))
            .Where(image => MatchesCurrentGroupFilter(image, snapshot.CurrentGroupFilterId))
            .ToArray();

        if (_emptyImageLabel != null)
        {
            _emptyImageLabel.Visible = images.Length == 0;
        }

        if (images.Length == 0)
        {
            return;
        }

        foreach (var image in images)
        {
            var tile = BuildImageTileControl(image);
            if (tile != null)
            {
                _imageGrid.AddChild(tile);
            }
        }
    }

}
