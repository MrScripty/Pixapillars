using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What is particular to the selected objects: where they stand, how large they are, and how an image or a lamp behaves.</summary>
public sealed partial class ObjectPanel : VBoxContainer
{
    private readonly SceneDesk _desk;
    private readonly Label _hint = Layouts.Paragraph(
        "Click an object to work on it, or Shift-click to pick several.\n\nDrag it to move it, spin and tilt it, or change its size, depending on the tool at the top. "
        + "Or press G to move, R to turn and S to size it, as in Blender.\n\nThe middle or right mouse button turns the camera, and with Shift moves it.");

    private readonly VBoxContainer _controls = new VBoxContainer().Gap(22);
    private readonly LineEdit _name = new() { AccessibilityName = "Name", MaxLength = 80, CustomMinimumSize = new Vector2(0, 36) };
    private readonly Label _several = Layouts.Text(string.Empty, 15, font: Fonts.Strong);
    private readonly NumberField[] _position = Fields("Position", 2);
    private readonly NumberField[] _turn = Fields("Turn", 0);
    private readonly NumberField[] _stretch = Fields("Stretch", 2);
    private readonly SliderSet<Placement> _sizes;
    private readonly Control _image;
    private readonly Control _lamp;
    private readonly SwitchRow _asImage = new("Show as image", "Shows the image instead of its 3D model.");
    private readonly SwitchRow _unlit = new("Exact image colors", "The light of the scene doesn't fall on it.");
    private readonly ValueSlider _cutout = new("Cut out", "Takes away the plain background of the image. Higher takes more.", 0, 1, 0.01, 2);
    private readonly BrushFields _brush;
    private readonly ImageFields _models;
    private readonly ColorField _lampColor;
    private readonly SliderSet<Lamp> _lampSet;
    private readonly Segmented _lampKind = new("Kind of lamp", ("Bulb", "Shines in all directions"), ("Spot", "A cone of light"), ("Panel", "A lit rectangle with soft shadows. Its size and stretch are those of the panel."), ("Disc", "A lit circle with soft shadows"), ("Tube", "A lit tube, such as a neon lamp"));
    private readonly Control _spot;
    private readonly UiButton _aim = new("Aim at the middle of the view", "target") { TooltipText = "Turns it to what the camera looks at" };
    private readonly LinkField _link;
    private readonly UiButton _lampPicture = new("Choose image", "image");
    private readonly UiButton _noPicture = new("Without image", null, ButtonKind.Quiet);
    private readonly Label _aboutPicture = Layouts.Paragraph(string.Empty, 13);

    public ObjectPanel(Studio studio, SceneCanvas canvas, PopoverLayer popovers, ImageFields models, RedrawField redraw)
    {
        var desk = studio.Desk;
        (_desk, _models) = (desk, models);
        _sizes = new SliderSet<Placement>((change, kind) => desk.ChangeSelected(piece => piece with { Placement = change(piece.Placement) }, kind), desk.Settle);
        _lampSet = new SliderSet<Lamp>((change, kind) => desk.ChangeSelected(piece => piece.Lamp is { } lamp ? piece with { Lamp = change(lamp) } : piece, kind), desk.Settle);
        _lampColor = new ColorField(popovers, "Color");

        var stand = new UiButton("Stand on floor");
        stand.Pressed += canvas.StandOnFloor;
        var straighten = new UiButton("Set upright");
        straighten.Pressed += () => desk.ChangeSelected(piece => piece with { Placement = piece.Placement with { Turn = default } });
        var face = new UiButton("Face the camera") { TooltipText = "Turns its front to where you look from" };
        face.Pressed += canvas.FaceCamera;
        var copy = new UiButton("Duplicate");
        copy.Pressed += () => desk.Duplicate();
        var delete = new UiButton("Take out", null, ButtonKind.Danger) { TooltipText = "Takes it out of the scene. The image and its 3D model stay." };
        delete.Pressed += desk.Delete;

        _brush = new BrushFields(desk);
        _image = new VBoxContainer().Gap(8).With(_asImage, _unlit, _cutout, _brush, _models);
        _link = new LinkField(desk, popovers, isMain: false);
        _aim.Pressed += desk.AimLamps;
        _lampKind.Chosen += index => desk.ChangeSelected(piece => piece.Lamp is { } lamp && (int)lamp.Kind != index ? OfKind(piece, lamp, (LampKind)index) : piece);
        _spot = new VBoxContainer().Gap(10).With(
            _lampSet.Add("Cone", "How wide it shines, in degrees from side to side.", (Lamp.NarrowestCone, Lamp.WidestCone), 1, 0, lamp => lamp.Cone, (lamp, value) => lamp with { Cone = value }),
            _lampSet.Add("Edge", "A hard edge or one that fades.", (0, 1), 0.01, 2, lamp => lamp.Edge, (lamp, value) => lamp with { Edge = value }));
        _lamp = new VBoxContainer().Gap(10).With(
            _lampKind,
            _lampColor,
            _lampSet.Add("Strength", "How bright the lamp is.", (0, Lamp.Strongest), 0.1, 1, lamp => lamp.Strength, (lamp, value) => lamp with { Strength = value }),
            _lampSet.Add("Reach", "How far its light goes.", (0.1, 20), 0.1, 1, lamp => lamp.Reach, (lamp, value) => lamp with { Reach = value }),
            _lampSet.Add("Falloff", "How fast it fades with distance. Real light has 2; at 0 it is as bright everywhere up to its reach.", (0, Lamp.MostFalloff), 0.05, 2, lamp => lamp.Falloff ?? Lamp.UsualFalloff, (lamp, value) => lamp with { Falloff = Lamp.Unless(value, Lamp.UsualFalloff) }),
            _spot,
            _lampSet.Add("Diffuse light", "How much of it surfaces scatter. At 0 it only shows in what shines.", (0, Lamp.MostShare), 0.01, 2, lamp => lamp.Diffuse ?? 1, (lamp, value) => lamp with { Diffuse = Lamp.Unless(value, 1) }),
            _lampSet.Add("Shine", "How strong it shows in what shines.", (0, Lamp.MostShare), 0.01, 2, lamp => lamp.Shine ?? 1, (lamp, value) => lamp with { Shine = Lamp.Unless(value, 1) }),
            _lampSet.Add("Shadows", "How dark its shadows are. At 0 it throws none.", (0, 1), 0.01, 2, lamp => lamp.Shadow ?? 1, (lamp, value) => lamp with { Shadow = Lamp.Unless(value, 1) }),
            _aboutPicture,
            Sections.Rows(2, _lampPicture, _noPicture),
            _link,
            _aim);
        _lampPicture.Pressed += () => PictureMenu.Open(studio, popovers, _lampPicture, picture => ChangeLamp(lamp => lamp with { Picture = picture }));
        _noPicture.Pressed += () => ChangeLamp(lamp => lamp with { Picture = null });
        _controls.With(
            new VBoxContainer().Gap(10).With(_several, _name),
            _image,
            _lamp,
            redraw,
            Sections.Section(
                "Place",
                Header(_position),
                Row("Position", _position),
                Row("Turn", _turn),
                Row("Stretch", _stretch),
                _sizes.Add("Size", "Its longest edge. The scene has no unit; think of meters.", (Placement.Smallest, 10), 0.01, 2, place => place.Size, (place, value) => place with { Size = value }),
                Sections.Rows(2, stand, straighten, face)),
            Sections.Rows(2, copy, delete));
        this.With(_hint, _controls);

        _name.TextSubmitted += _ => _name.ReleaseFocus();
        _name.FocusExited += () =>
        {
            if (_name.Text.Trim() is { Length: > 0 } name && desk.Current is { } piece && name != piece.Name)
            {
                desk.Change(scene => scene.With(other => other.Id == piece.Id, other => other with { Name = name }));
            }
        };
        Connect(_position, place => Axes.Shown(place.Position), (place, shown) => place with { Position = Axes.Stored(shown) });
        Connect(_turn, place => Axes.Shown(place.Turn), (place, shown) => place with { Turn = Axes.Stored(shown) });
        Connect(_stretch, place => Axes.Factors(place.Stretch), (place, shown) => place with { Stretch = Axes.Factors(shown) });
        foreach (var field in _stretch)
        {
            field.DragRange = (Placement.LeastStretch, Placement.MostStretch);
        }

        _asImage.Pressed += () => desk.ChangeSelected(piece => piece.Picture is { } name && desk.Find(name)?.Shape is not null
            ? piece with { Kind = _asImage.ButtonPressed ? PieceKind.Picture : PieceKind.Shape }
            : piece);
        _unlit.Pressed += () => desk.ChangeSelected(piece => piece with { Unlit = _unlit.ButtonPressed });
        _cutout.Changed += value => desk.ChangeSelected(piece => piece with { Cutout = (float)Math.Clamp(value, 0, 1) }, "cutout");
        _cutout.Settled += desk.Settle;
        _lampColor.Changed += color => desk.ChangeSelected(piece => piece.Lamp is { } lamp ? piece with { Lamp = lamp with { Color = color } } : piece, "lamp color");
        desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private void Refresh()
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        var selected = _desk.Selected;
        _hint.Visible = selected.Count == 0;
        _controls.Visible = selected.Count > 0;
        if (_desk.Current is not { } piece)
        {
            return;
        }

        _several.Visible = selected.Count > 1;
        _several.Text = $"{selected.Count} objects";
        _name.Visible = selected.Count == 1;
        if (!_name.HasFocus())
        {
            _name.Text = piece.Name;
        }

        var place = piece.Placement;
        Show(_position, Axes.Shown(place.Position));
        Show(_turn, Axes.Shown(place.Turn));
        Show(_stretch, Axes.Factors(place.Stretch));
        _sizes.Show(place, place);
        _lamp.Visible = piece.Lamp is not null;
        _image.Visible = piece.Lamp is null;
        if (piece.Lamp is { } lamp)
        {
            _lampColor.Value = lamp.Color;
            _lampSet.Show(lamp, Lamp.Of(lamp.Kind));
            _lampKind.Selected = (int)lamp.Kind;
            _spot.Visible = lamp.Kind == LampKind.Spot;
            _aim.Visible = !lamp.ShinesAround;
            _noPicture.Visible = lamp.Picture is not null;
            _lampPicture.Show(lamp.Picture is null ? "Choose image" : "Other image", "image", ButtonKind.Filled);
            _aboutPicture.Text = lamp switch
            {
                { Picture: { } gone } when _desk.Find(gone) is null => "Its image is gone, so it shines without.",
                { IsWide: true } => lamp.Picture is null ? "It can shine with the colors of an image." : "It shines with the colors of an image.",
                { Kind: LampKind.Bulb } => lamp.Picture is null ? "It can throw a panorama around itself." : "It throws an image around itself.",
                _ => lamp.Picture is null ? "It can throw an image, like a projector." : "It throws an image, like a projector.",
            };
            _link.Show(lamp.Link);
        }

        var isPicture = piece.Kind == PieceKind.Picture;
        _asImage.Visible = piece.Picture is { } name && _desk.Find(name)?.Shape is not null;
        _asImage.SetPressedNoSignal(isPicture);
        _unlit.Visible = _cutout.Visible = isPicture && piece.Picture is not null;
        _unlit.SetPressedNoSignal(piece.Unlit);
        _cutout.Value = piece.Cutout;
        _brush.Visible = isPicture && selected.Count == 1 && !piece.Hidden && piece.Picture is not null;
        _brush.Show(piece);
        _models.Visible = _brush.Visible;
    }

    /// <summary>Another kind of lamp in the same place. Some are real things with a size; the others are small.</summary>
    private static Piece OfKind(Piece piece, Lamp lamp, LampKind kind) => piece with
    {
        Name = piece.Name == SceneDesk.NameOf(lamp.Kind) ? SceneDesk.NameOf(kind) : piece.Name,
        Lamp = lamp with { Kind = kind },
        Placement = (lamp with { Kind = kind }).IsWide == lamp.IsWide ? piece.Placement
            : lamp.IsWide ? piece.Placement with { Size = 0.16f, Stretch = new Triple(1, 1, 1) }
            : piece.Placement with { Size = 1 },
    };

    private void ChangeLamp(Func<Lamp, Lamp> change) => _desk.ChangeSelected(piece => piece.Lamp is { } lamp ? piece with { Lamp = change(lamp) } : piece);

    /// <summary>
    /// Lets three fields change one part of the placement. A typed number is the
    /// same for all selected objects; a drag changes each from where it was.
    /// </summary>
    private void Connect(NumberField[] fields, Func<Placement, Triple> get, Func<Placement, Triple, Placement> set)
    {
        foreach (var axis in Enum.GetValues<Axis>())
        {
            var field = fields[(int)axis];
            var before = new Dictionary<string, Placement>();
            var from = 0f;
            field.DragStarted += () =>
            {
                before = _desk.Selected.ToDictionary(piece => piece.Id, piece => piece.Placement);
                from = get(_desk.Current!.Placement).Get(axis);
                _desk.Begin();
            };
            field.Entered += value =>
            {
                if (!field.IsDragging)
                {
                    Place(piece => set(piece.Placement, get(piece.Placement).With(axis, (float)value)));
                    return;
                }

                Place(piece => before.TryGetValue(piece.Id, out var start)
                    ? set(start, get(start).With(axis, get(start).Get(axis) + (float)value - from))
                    : piece.Placement);
            };
            field.DragEnded += isCancelled =>
            {
                if (isCancelled)
                {
                    _desk.Cancel();
                }
                else
                {
                    _desk.Settle();
                }
            };
        }
    }

    private void Place(Func<Piece, Placement> change) => _desk.ChangeSelected(
        piece => change(piece) is { IsValid: true } next ? piece with { Placement = next } : piece);

    private static void Show(NumberField[] fields, Triple value) =>
        (fields[0].Value, fields[1].Value, fields[2].Value) = (value.X, value.Y, value.Z);

    private static NumberField[] Fields(string meaning, int decimals) => Enum.GetValues<Axis>()
        .Select(axis => new NumberField($"{meaning} {axis}", decimals, 62) { TooltipText = $"{meaning} {axis}. Drag to change it, click to type." }).ToArray();

    /// <summary>Which column is which axis, in the colors of the handles.</summary>
    private static Control Header(NumberField[] fields) => new HBoxContainer().Gap(4).With(new Control().Grow()).With(Enum.GetValues<Axis>().Select(axis =>
    {
        var letter = Layouts.Text(axis.ToString(), 13, SceneHandles.ColorOf(axis), Fonts.Strong);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        var field = fields[(int)axis];
        field.Resized += () => letter.CustomMinimumSize = new Vector2(field.Size.X, 0);
        return letter;
    }).ToArray());

    private static Control Row(string label, NumberField[] fields) =>
        new HBoxContainer().Gap(4).With(Layouts.Text(label, 14, Palette.Muted).Grow()).With(fields);
}
