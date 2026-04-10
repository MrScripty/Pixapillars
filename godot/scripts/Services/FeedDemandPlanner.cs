namespace Pixapillars.Services;

public sealed class FeedDemandPlanner
{
    private readonly FeedLayoutOptions _options;

    public FeedDemandPlanner(FeedLayoutOptions options)
    {
        _options = options;
    }

    public FeedDemandPlan Plan(
        FeedViewportMeasurement measurement,
        int existingImageCount,
        bool requestAdditionalRows)
    {
        var columns = CalculateColumns(measurement.Width);
        var visibleRows = CalculateVisibleRows(measurement.Height);
        var baselineRows = visibleRows + _options.BufferRows;
        var baselineTarget = columns * baselineRows;
        var scrollTarget = requestAdditionalRows
            ? existingImageCount + (columns * _options.ScrollAppendRows)
            : baselineTarget;
        var targetImageCount = Math.Max(baselineTarget, scrollTarget);

        return new FeedDemandPlan(
            columns,
            visibleRows,
            targetImageCount);
    }

    private int CalculateColumns(float width)
    {
        var usableWidth = Math.Max(_options.TileWidth, width);
        return Math.Max(
            1,
            (int)Math.Floor((usableWidth + _options.GridGap) / (_options.TileWidth + _options.GridGap)));
    }

    private int CalculateVisibleRows(float height)
    {
        var usableHeight = Math.Max(_options.TileHeight, height);
        return Math.Max(
            1,
            (int)Math.Ceiling((usableHeight + _options.GridGap) / (_options.TileHeight + _options.GridGap)));
    }
}

public sealed record FeedViewportMeasurement(
    float Width,
    float Height);

public sealed record FeedDemandPlan(
    int Columns,
    int VisibleRows,
    int TargetImageCount);

public sealed record FeedLayoutOptions(
    float TileWidth,
    float TileHeight,
    float ThumbnailHeight,
    float GridGap,
    int BufferRows,
    int ScrollAppendRows,
    float ScrollThreshold)
{
    public static FeedLayoutOptions Default { get; } = new(
        TileWidth: 168.0f,
        TileHeight: 188.0f,
        ThumbnailHeight: 128.0f,
        GridGap: 12.0f,
        BufferRows: 1,
        ScrollAppendRows: 2,
        ScrollThreshold: 320.0f);
}
