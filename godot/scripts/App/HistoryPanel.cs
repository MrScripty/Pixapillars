using Godot;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Earlier prompts and their walls.</summary>
public partial class HistoryPanel : VBoxContainer
{
    private readonly Studio _studio;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(4);
    private readonly Label _empty = Layouts.Paragraph("Each prompt you run gets its own wall, and all of them are kept here.");

    public HistoryPanel(Studio studio)
    {
        _studio = studio;
        this.Gap(12).With(_empty, _rows);
        studio.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user opened a wall.</summary>
    public event Action? WallOpened;

    private void Refresh()
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        var walls = _studio.Walls;
        _empty.Visible = walls.Count == 0;
        while (_rows.GetChildCount() > walls.Count)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < walls.Count)
        {
            var row = new SetRow(_studio);
            row.Pressed += () =>
            {
                _studio.Show(row.Shown!);
                WallOpened?.Invoke();
            };
            _rows.AddChild(row);
        }

        for (var index = 0; index < walls.Count; index++)
        {
            ((SetRow)_rows.GetChild(index)).Show(walls[index], walls[index].Prompt, Words.When(walls[index].LastUsedAt).ToLowerInvariant());
        }
    }
}
