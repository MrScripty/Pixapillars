using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private string BuildStatusText(AppSnapshot snapshot, string statusMessage)
    {
        var currentPage = string.IsNullOrWhiteSpace(snapshot.CurrentPageId)
            ? null
            : snapshot.Pages.FirstOrDefault(page => string.Equals(page.Id, snapshot.CurrentPageId, StringComparison.Ordinal));
        var currentPageSuffix = currentPage == null
            ? "Current page: none."
            : $"Current page: {BuildPreviewText(currentPage.Prompt, StatusPromptPreviewLength)}.";
        var groupFilterName = string.IsNullOrWhiteSpace(snapshot.CurrentGroupFilterId)
            ? "all"
            : _appStateService?.GetGroup(snapshot.CurrentGroupFilterId)?.Name ?? snapshot.CurrentGroupFilterId;
        var groupFilterSuffix = $"Group filter: {BuildPreviewText(groupFilterName, StatusNamePreviewLength)}.";
        var countsLine = $"Pages: {snapshot.Pages.Count}  Groups: {snapshot.Groups.Count}  Images: {snapshot.Images.Count}  Jobs: {snapshot.Jobs.Count}";
        return string.Join(
            "\n",
            BuildPreviewText(statusMessage, 120),
            countsLine,
            $"{currentPageSuffix} {groupFilterSuffix}");
    }

    private static string BuildPreviewText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = value.Trim().ReplaceLineEndings(" ");
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        return $"{normalized[..(maxLength - 1)]}...";
    }
}
