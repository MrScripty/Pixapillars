namespace Pixapillars.Library;

public readonly record struct TileRect(float X, float Y, float Width, float Height)
{
    public float Bottom => Y + Height;
}

/// <summary>
/// Lays images out in full-width rows at their own shape, newest at the top
/// left. Rows fill from the oldest image, so finished rows never change when a
/// new image arrives: they only move down when a new row opens.
/// </summary>
public sealed class WallLayout
{
    private readonly List<Row> _rows = [];
    private TileRect[] _tiles = [];

    public float Height { get; private set; }

    public int Count => _tiles.Length;

    /// <summary>The place of an image, counted from the oldest.</summary>
    public TileRect this[int index] => _tiles[index];

    public void Arrange(IReadOnlyList<double> aspects, float width, float rowHeight, float gap)
    {
        _rows.Clear();
        _tiles = new TileRect[aspects.Count];
        Height = 0;
        if (width <= 0)
        {
            return;
        }

        var first = 0;
        var aspectSum = 0d;
        for (var index = 0; index < aspects.Count; index++)
        {
            aspectSum += aspects[index];
            var gaps = gap * (index - first);
            if ((aspectSum * rowHeight) + gaps >= width)
            {
                AddRow(first, index, (float)((width - gaps) / aspectSum));
                first = index + 1;
                aspectSum = 0;
            }
        }

        if (first < aspects.Count)
        {
            AddRow(first, aspects.Count - 1, rowHeight);
        }

        Height = _rows.Sum(row => row.Height) + (gap * Math.Max(0, _rows.Count - 1));
        var y = 0f;
        _rows.Reverse();
        for (var rowIndex = 0; rowIndex < _rows.Count; rowIndex++)
        {
            var row = _rows[rowIndex] with { Y = y };
            _rows[rowIndex] = row;
            var x = 0f;
            for (var index = row.Last; index >= row.First; index--)
            {
                var tileWidth = (float)(aspects[index] * row.Height);
                _tiles[index] = new TileRect(x, y, tileWidth, row.Height);
                x += tileWidth + gap;
            }

            y += row.Height + gap;
        }
    }

    /// <summary>The images whose rows touch the given vertical span, as an inclusive range; empty when Last is below First.</summary>
    public (int First, int Last) Between(float top, float bottom)
    {
        var low = 0;
        var high = _rows.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_rows[middle].Y + _rows[middle].Height < top)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        if (low == _rows.Count || _rows[low].Y > bottom)
        {
            return (0, -1);
        }

        var end = low;
        while (end + 1 < _rows.Count && _rows[end + 1].Y <= bottom)
        {
            end++;
        }

        return (_rows[end].First, _rows[low].Last);
    }

    /// <summary>The image nearest above or below another one, for arrow-key movement.</summary>
    public int Vertical(int index, int direction)
    {
        var row = _rows.FindIndex(item => index >= item.First && index <= item.Last);
        var target = row + direction;
        if (row < 0 || target < 0 || target >= _rows.Count)
        {
            return index;
        }

        var center = _tiles[index].X + (_tiles[index].Width / 2);
        return Enumerable.Range(_rows[target].First, _rows[target].Last - _rows[target].First + 1)
            .MinBy(item => Math.Abs(_tiles[item].X + (_tiles[item].Width / 2) - center));
    }

    private void AddRow(int first, int last, float height) => _rows.Add(new Row(first, last, height, 0));

    private readonly record struct Row(int First, int Last, float Height, float Y);
}
