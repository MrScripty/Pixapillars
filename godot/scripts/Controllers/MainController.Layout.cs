using Godot;
using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    public override void _Notification(int what)
    {
        if (what == NotificationResized)
        {
            ApplyResponsiveLayout();
        }
    }

    private static bool MatchesCurrentGroupFilter(ImageRecord image, string? currentGroupFilterId)
    {
        return string.IsNullOrWhiteSpace(currentGroupFilterId)
            || image.GroupIds.Contains(currentGroupFilterId, StringComparer.Ordinal);
    }

    private void ApplyResponsiveLayout()
    {
        var viewportSize = GetViewportRect().Size;
        if (viewportSize == _lastResponsiveLayoutSize)
        {
            return;
        }

        _lastResponsiveLayoutSize = viewportSize;

        var availableWidth = Math.Max(
            CenterColumnMinWidth,
            viewportSize.X - LayoutMarginWidth - (ColumnGapWidth * 2.0f));

        var leftWidth = availableWidth * LeftColumnWidthRatio;
        var rightWidth = availableWidth * RightColumnWidthRatio;
        var centerWidth = availableWidth - leftWidth - rightWidth;

        if (centerWidth < CenterColumnMinWidth)
        {
            var overflow = CenterColumnMinWidth - centerWidth;
            var leftReducible = Math.Max(0.0f, leftWidth - LeftColumnMinWidth);
            var rightReducible = Math.Max(0.0f, rightWidth - RightColumnMinWidth);
            var reducibleTotal = leftReducible + rightReducible;

            if (reducibleTotal > 0.0f)
            {
                var leftReduction = overflow * (leftReducible / reducibleTotal);
                var rightReduction = overflow * (rightReducible / reducibleTotal);
                leftWidth = Math.Max(LeftColumnMinWidth, leftWidth - leftReduction);
                rightWidth = Math.Max(RightColumnMinWidth, rightWidth - rightReduction);
                centerWidth = availableWidth - leftWidth - rightWidth;
            }
        }

        if (_leftPanel != null)
        {
            _leftPanel.CustomMinimumSize = new Vector2(leftWidth, 0.0f);
        }

        if (_rightPanel != null)
        {
            _rightPanel.CustomMinimumSize = new Vector2(rightWidth, 0.0f);
        }

        if (_imageGrid != null)
        {
            var imageFeedWidth = Math.Max(
                FeedLayout.TileWidth,
                centerWidth - 24.0f);
            var columns = Math.Max(
                1,
                (int)Math.Floor((imageFeedWidth + FeedLayout.GridGap) / (FeedLayout.TileWidth + FeedLayout.GridGap)));
            _imageGrid.Columns = columns;
        }
    }
}
