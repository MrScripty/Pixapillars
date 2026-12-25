using Godot;
using Pixapillars.Crawl;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Lets the caterpillar out of the logo and onto the wall while images are being made.</summary>
public partial class CaterpillarLayer : Control
{
    private readonly Studio _studio;
    private readonly WallView _wall;
    private readonly Brand _brand;
    private readonly Control _panel;
    private readonly Wanderer _wanderer = new(new Random());
    private readonly Dictionary<string, TileRect> _tiles = new(StringComparer.Ordinal);

    public CaterpillarLayer(Studio studio, WallView wall, Brand brand, Control panel)
    {
        (_studio, _wall, _brand, _panel) = (studio, wall, brand, panel);
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public override void _Process(double delta)
    {
        var run = _studio.Run;
        var active = run is { Stopping: false } && !Motion.Reduced;
        if (!active && _wanderer.State == WandererState.Home)
        {
            return;
        }

        _wall.CopyTiles(_tiles);
        var home = _brand.CaterpillarHome;
        var area = _wall.GetGlobalRect();
        _wanderer.Advance((float)delta, active, run?.WaitingFor is not null, new Scene(
            new System.Numerics.Vector2(home.X, home.Y),
            _panel.GlobalPosition.X + _panel.Size.X,
            new TileRect(area.Position.X, area.Position.Y, area.Size.X, area.Size.Y),
            _tiles,
            Size.Y));
        _brand.CaterpillarAway = _wanderer.State != WandererState.Home;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_wanderer.State != WandererState.Home)
        {
            Caterpillar.Free(this, _wanderer);
        }
    }
}
