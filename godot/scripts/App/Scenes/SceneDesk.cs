using Godot;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>What dragging an object does.</summary>
public enum SceneTool
{
    Move,
    Turn,
    Size,
}

/// <summary>The brush that cuts parts of an image away or brings them back.</summary>
/// <param name="Size">Its radius in pixels of the interface.</param>
/// <param name="Keeps">Whether it brings back.</param>
/// <param name="MatchesColor">Whether it takes only what has about the color a stroke begins on.</param>
/// <param name="ShowsCut">Whether what is cut away can be seen meanwhile.</param>
public sealed record BrushSettings(float Size = 24, bool Keeps = false, bool MatchesColor = false, bool ShowsCut = true)
{
    public const float Smallest = 1;
    public const float Largest = 200;

    public BrushSettings Sized(float size) => this with { Size = Math.Clamp(size, Smallest, Largest) };
}

/// <summary>The pen that draws on the picture of a shot.</summary>
/// <param name="Color">Six hexadecimal digits.</param>
/// <param name="Size">Its width, as a part of the height of the frame.</param>
/// <param name="Erases">Whether it takes strokes away instead.</param>
public sealed record PenSettings(string Color = "e8402a", float Size = 0.008f, bool Erases = false)
{
    public PenSettings Sized(float size) => this with { Size = Math.Clamp(size, 0.002f, 0.1f) };
}

/// <summary>What the pointer does while assets are painted and chosen.</summary>
public enum GuideTool
{
    Paint,
    Erase,

    /// <summary>The wheel goes through the versions of what is under the pointer, and the rest is as in the scene.</summary>
    Choose,
}

/// <summary>How much a look or a grade is meant for.</summary>
public enum Reach
{
    Everything,
    Group,
    Object,

    /// <summary>All objects that a rule is about.</summary>
    Rule,
}

/// <summary>
/// The scene the user works on and everything they can do with it. The
/// project owns the scene; each change goes there at once and is saved soon
/// after. Runs on the main thread like <see cref="Studio"/>, which owns it.
/// </summary>
public sealed class SceneDesk(Studio studio) : ISceneSource
{
    private IReadOnlyList<ShaderNetwork>? _materials;
    private const float NewSize = 1;
    private readonly List<string> _selected = [];
    private SceneSource? _source;
    private SceneDraft? _draft;
    private Scene? _kept;
    private Scene? _seen;
    private Viewpoint? _near;
    private bool _isStale;
    private bool _brushes;
    private bool _marks;
    private bool _draws;
    private string? _rule;
    private Timeline? _timeline;
    private Scene? _timed;
    private readonly Dictionary<string, IReadOnlyList<GalleryImage>> _versions = new(StringComparer.Ordinal);
    private int _versionsOf;

    /// <summary>The scene, or how it is worked on, changed.</summary>
    public event Action? Changed;

    /// <summary>The scene plays and is at another frame. Only what shows the moment has to follow.</summary>
    public event Action? Moved;

    public Project? Project { get; private set; }

    /// <summary>The scene as the open shot has it and as the camera sees it now.</summary>
    public Scene? Scene
    {
        get
        {
            // The same scene until something changes, so that views can tell.
            if (_isStale || !ReferenceEquals(_kept, _draft?.Scene))
            {
                _kept = _draft?.Scene;
                _seen = _kept?.Seen is { } seen && _near is { } near ? seen with { View = near } : _kept?.Seen;
                _isStale = false;
            }

            return _seen;
        }
    }

    /// <summary>The scene with all its shots, not as the open one has it. Its view is the one to render, also while an image is looked at from near.</summary>
    public Scene? Whole => _draft?.Scene;

    /// <summary>The shot that is being worked on, or null.</summary>
    public Shot? OpenShot => _draft?.Scene is { OpenShot: { } id } scene ? scene.FindShot(id) : null;

    /// <summary>The shots one after another.</summary>
    public Timeline Timeline
    {
        get
        {
            var scene = _draft!.Scene;
            if (_timeline is null || !ReferenceEquals(_timed?.Shots, scene.Shots) || !ReferenceEquals(_timed.Sounds, scene.Sounds) || _timed.FrameRate != scene.FrameRate)
            {
                (_timed, _timeline) = (scene, new Timeline(scene));
            }

            return _timeline;
        }
    }

    /// <summary>The frame of the open shot that is seen.</summary>
    public int Playhead => _draft?.Scene.Playhead ?? 0;

    /// <summary>The same frame, counted from the start of the first shot.</summary>
    public int Moment => OpenShot is { Id: var id } ? Timeline.Find(id)!.Start + Playhead : 0;

    /// <summary>Whether placing objects and the camera in a shot sets keys, so that they start to move.</summary>
    public bool Records { get; private set; }

    /// <summary>The keys that are picked in the open shot.</summary>
    public IReadOnlySet<KeyName> PickedKeys { get; private set; } = new HashSet<KeyName>();

    /// <summary>Whether the shots are playing.</summary>
    public bool IsPlaying { get; private set; }

    /// <summary>The pen that draws on the picture of a shot.</summary>
    public PenSettings Pen { get; private set; } = new();

    /// <summary>Whether a drag draws on the open shot.</summary>
    public bool IsDrawing => _draws && OpenShot is not null && OpenShot?.HidesSketch == false;

    /// <summary>Whether the open shot is seen as its camera sees it.</summary>
    public bool IsThroughCamera => OpenShot is not { } shot || shot.ViewAt(Playhead) == Whole!.View;

    /// <summary>The rule whose look is being worked on: the picked one, or else the first.</summary>
    public LookRule? Rule => Scene?.Rules is { Count: > 0 } rules ? rules.FirstOrDefault(rule => rule.Id == _rule) ?? rules[0] : null;

    /// <summary>Whether the user is just dragging something.</summary>
    public bool IsHeld => _draft?.IsHeld == true;

    public bool CanUndo => _draft?.CanUndo == true;

    public bool CanRedo => _draft?.CanRedo == true;

    public SceneTool Tool { get; private set; }

    /// <summary>Whether only the selected objects are shown.</summary>
    public bool IsAlone { get; private set; }

    /// <summary>Whether a single image is shown alone, whose mask can be painted.</summary>
    public bool CanBrush => IsAlone && _selected.Count == 1 && _draft?.Scene.Find(_selected[0]) is { Kind: PieceKind.Picture, Picture: not null, Hidden: false };

    /// <summary>Whether a drag paints instead of moving the image.</summary>
    public bool IsBrushing => _brushes && CanBrush;

    public BrushSettings Brush { get; private set; } = new();

    /// <summary>Whether only a painted area of the image is to be changed.</summary>
    public bool UsesArea { get; private set; }

    /// <summary>Whether a drag paints that area instead of the mask.</summary>
    public bool IsMarking => UsesArea && _marks && IsBrushing;

    /// <summary>Whether that area is shown. After a change it isn't, so that the result can be seen, until it is painted again.</summary>
    public bool ShowsArea { get; private set; }

    /// <summary>The strokes of that area. It is only kept while the image is shown alone.</summary>
    public IReadOnlyList<BrushStroke> Area { get; private set; } = [];

    /// <summary>Whether assets are painted and chosen.</summary>
    public bool IsGuiding { get; private set; }

    public GuideTool GuideTool { get; private set; }

    /// <summary>Whether a drag paints an asset.</summary>
    public bool IsPainting => IsGuiding && GuideTool != GuideTool.Choose && !IsAlone && !IsPlaying;

    /// <summary>The radius of the brush that paints assets, in pixels of the interface.</summary>
    public float PaintSize { get; private set; } = 28;

    /// <summary>The asset that is worked on, or null.</summary>
    public Piece? Asset => Current is { Block: not null } piece ? piece : null;

    public IReadOnlyList<Piece> Assets => Scene?.Pieces.Where(piece => piece.Block is not null).ToArray() ?? [];

    /// <summary>Whether looks and color corrections are left out for the moment, to compare.</summary>
    public bool IsPlain { get; private set; }

    /// <summary>In the order they were picked; the last one is what single-object controls show.</summary>
    public IReadOnlyList<Piece> Selected => Scene is { } scene ? _selected.Select(scene.Find).OfType<Piece>().ToArray() : [];

    public Piece? Current => Selected.LastOrDefault();

    public void Open(Project project, Scene scene)
    {
        Close();
        Project = project;
        _draft = new SceneDraft(scene);
        Changed?.Invoke();
    }

    public void Close()
    {
        (Project, _draft, IsAlone, IsPlain, _near) = (null, null, false, false, null);
        (IsGuiding, IsPlaying, _draws, Records, _timeline, _timed, PickedKeys) = (false, false, false, false, null, null, new HashSet<KeyName>());
        _selected.Clear();
        Changed?.Invoke();
    }

    public GalleryImage? Find(PictureName name) => Source.Find(name);

    public IReadOnlyList<Project> Projects => studio.Book.Projects;

    public PieceText TextOf(Piece piece) => Source.TextOf(piece);

    private SceneSource Source => _source ??= new SceneSource(studio, () => Project);

    /// <summary>Changes the scene. Changes of the same kind in quick succession are undone together.</summary>
    public void Change(Func<Scene, Scene> change, string? kind = null)
    {
        if (_draft?.Change(scene => scene.Edit(change, Records), kind) == true)
        {
            Keep();
        }
    }

    /// <summary>Changes the list of shots, which isn't part of any shot.</summary>
    public void ChangeShots(Func<Scene, Scene> change, string? kind = null)
    {
        if (_draft?.Change(change, kind) == true)
        {
            Keep();
        }
    }

    public void ChangeSelected(Func<Piece, Piece> change, string? kind = null) =>
        Change(scene => scene.With(piece => _selected.Contains(piece.Id), change), kind);

    /// <summary>Begins something that is undone as a whole and can be taken back while it lasts.</summary>
    public void Begin() => _draft?.Begin();

    /// <summary>Ends a drag, so the next one is undone by itself.</summary>
    public void Settle()
    {
        _draft?.Settle();
        Changed?.Invoke();
    }

    /// <summary>Takes back everything since <see cref="Begin"/>.</summary>
    public void Cancel()
    {
        if (_draft?.Cancel() == true)
        {
            Keep();
        }
    }

    public void Look(Func<Viewpoint, Viewpoint> change)
    {
        if (_near is { } near)
        {
            if (change(near) is { IsValid: true } nearer)
            {
                LookFromNear(nearer);
            }
        }
        else if (_draft is { } draft && change(draft.Scene.View) is { IsValid: true } view)
        {
            var isChanged = Records && OpenShot is { Id: var id }
                ? view != draft.Scene.View && draft.Change(scene => WithShot(scene, id, shot => shot.WithView(scene.Playhead, view)) with { View = view }, "camera")
                : draft.Look(view);
            if (isChanged)
            {
                Keep();
            }
        }
    }

    /// <summary>Goes to a frame of the open shot.</summary>
    public void Seek(int frame)
    {
        if (_draft?.Seek(frame) == true)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Goes to a frame of all shots together, and so into the shot that is there.</summary>
    public void SeekAll(int frame)
    {
        if (GoTo(frame))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Shows a frame while the shots play. When they stop, <see cref="Rest"/> tells everyone.</summary>
    public void Play(int frame)
    {
        var isMoved = GoTo(frame);
        if (isMoved || !IsPlaying)
        {
            IsPlaying = true;
            Moved?.Invoke();
        }
    }

    public void Rest()
    {
        IsPlaying = false;
        Changed?.Invoke();
    }

    /// <summary>Takes the pen in hand to draw on the open shot, or puts it away.</summary>
    public void Draw(bool draws)
    {
        _draws = draws;
        Changed?.Invoke();
    }

    public void UsePen(Func<PenSettings, PenSettings> change)
    {
        Pen = change(Pen);
        Changed?.Invoke();
    }

    private bool GoTo(int frame)
    {
        if (_draft is not { } draft || Timeline.At(frame) is not { } placed)
        {
            return false;
        }

        if (CanBrush)
        {
            // The shot is what the user wants to see now.
            (IsAlone, _near, _isStale) = (false, null, true);
        }

        var isEntered = draft.Scene.OpenShot != placed.Shot.Id && draft.Enter(placed.Shot);
        if (isEntered)
        {
            PickedKeys = new HashSet<KeyName>();
        }

        return draft.Seek(frame - placed.Start) || isEntered;
    }

    /// <summary>Starts or ends setting keys for everything that is placed.</summary>
    public void Record(bool records)
    {
        Records = records && OpenShot is not null;
        Changed?.Invoke();
    }

    /// <summary>Looks through the camera of the open shot again.</summary>
    public void LookThroughCamera()
    {
        if (OpenShot is { } shot && _draft!.Look(shot.ViewAt(Playhead)))
        {
            Keep();
        }
    }

    /// <summary>Makes what is seen now the view of the open shot, or that of its camera at this frame when that moves.</summary>
    public void UseView() => ChangeShot((shot, seen) => shot.Camera.Count == 0 ? shot with { View = seen.View } : shot.WithView(seen.Playhead, seen.View));

    /// <summary>Sets a key for the camera at this frame.</summary>
    public void KeyCamera() => ChangeShot((shot, seen) => shot.WithView(seen.Playhead, seen.View));

    /// <summary>Sets a key for where each selected object is at this frame.</summary>
    public void KeySelected()
    {
        var selected = Selected;
        ChangeShot((shot, seen) => selected.Aggregate(shot, (all, piece) => all.WithPlace(piece.Id, seen.Playhead, piece.Placement, piece.Hidden)));
    }

    public void PickKeys(IEnumerable<KeyName> keys)
    {
        PickedKeys = keys.ToHashSet();
        Changed?.Invoke();
    }

    /// <summary>Moves the picked keys of a shot as it was before the drag began.</summary>
    public void MoveKeys(Shot before, IReadOnlySet<KeyName> picked, int by)
    {
        by = Math.Max(by, -picked.Min(key => key.Frame));
        ChangeShot((_, _) => before.Move(picked, by));
        PickKeys(picked.Select(key => key with { Frame = key.Frame + by }));
    }

    public void DeleteKeys()
    {
        var picked = PickedKeys;
        ChangeShot((shot, _) => shot.Remove(picked));
        PickKeys([]);
    }

    public void PaceKeys(Pace pace) => ChangeShot((shot, _) => shot.WithPace(PickedKeys, pace));

    /// <summary>Goes to the next key of the open shot in a direction.</summary>
    public void SeekKey(bool forward)
    {
        if (OpenShot?.NextKey(Playhead, forward) is { } frame)
        {
            Seek(frame);
        }
    }

    private static Scene WithShot(Scene scene, string id, Func<Shot, Shot> change) =>
        scene with { Shots = scene.Shots.Select(shot => shot.Id == id ? change(shot) : shot).ToArray() };

    /// <summary>Looks at something from elsewhere for a while. The view of the scene stays, and null returns to it.</summary>
    public void LookFromNear(Viewpoint? view)
    {
        if (_near != view)
        {
            (_near, _isStale) = (view, true);
            Changed?.Invoke();
        }
    }

    public void Undo()
    {
        if (_draft?.Undo() == true)
        {
            Keep();
        }
    }

    public void Redo()
    {
        if (_draft?.Redo() == true)
        {
            Keep();
        }
    }

    public void Use(SceneTool tool)
    {
        (Tool, _brushes) = (tool, false);
        Changed?.Invoke();
    }

    public void ShowAlone(bool alone)
    {
        IsAlone = alone && _selected.Count > 0;
        IsGuiding &= !IsAlone;
        _brushes = true;
        (UsesArea, _marks, Area) = (false, false, []);
        Changed?.Invoke();
    }

    /// <summary>Takes the brush in hand, or changes it.</summary>
    public void UseBrush(Func<BrushSettings, BrushSettings> change)
    {
        // The size is that of both brushes; anything else is about the mask.
        var next = change(Brush);
        _marks &= next with { Size = Brush.Size } == Brush;
        (Brush, _brushes) = (next, true);
        Changed?.Invoke();
    }

    /// <summary>Begins to paint the area that is to be changed, or takes all of the image again.</summary>
    public void UseArea(bool uses)
    {
        (UsesArea, _marks, _brushes, ShowsArea, Area) = (uses, uses, true, uses, uses ? Area : []);
        Changed?.Invoke();
    }

    public void MarkArea(IReadOnlyList<BrushStroke> strokes)
    {
        (Area, ShowsArea) = (strokes, true);
        Changed?.Invoke();
    }

    /// <summary>Shows another version of the image of an object.</summary>
    public void ShowVersion(string id, GalleryImage version)
    {
        ShowsArea = false;
        var name = new PictureName(version.Wall.Id, version.Id);
        if (version.Guide is { } guide && Whole?.Find(id)?.Block?.Key == guide.Asset)
        {
            ChangeShots(scene => Guiding.Show(scene, id, name, guide), $"version {id}");
        }
        else
        {
            Change(scene => scene.With(piece => piece.Id == id, piece => piece with { Picture = name }));
        }
    }

    /// <summary>Starts or ends painting and choosing assets.</summary>
    public void Guide(bool guides)
    {
        (IsGuiding, _draws) = (guides, false);
        IsAlone &= !guides;
        Changed?.Invoke();
    }

    public void Use(GuideTool tool)
    {
        (GuideTool, IsGuiding, IsAlone) = (tool, true, false);
        Changed?.Invoke();
    }

    public void SizePaint(float size)
    {
        PaintSize = Math.Clamp(size, BrushSettings.Smallest, BrushSettings.Largest);
        Changed?.Invoke();
    }

    /// <summary>Everything that was made for an asset, from the oldest to the newest.</summary>
    public IReadOnlyList<GalleryImage> VersionsOf(Piece piece)
    {
        if (piece.Block is not { Key: var key })
        {
            return [];
        }

        if (_versionsOf != studio.WallEdition)
        {
            _versionsOf = studio.WallEdition;
            _versions.Clear();
        }

        if (!_versions.TryGetValue(key, out var versions))
        {
            _versions[key] = versions = studio.Walls.SelectMany(wall => wall.Images).Where(image => image.Guide?.Asset == key).OrderBy(image => image.MadeAt).ToArray();
        }

        return versions;
    }

    /// <summary>Which of its versions an object shows, counted from 0, or -1.</summary>
    public int VersionAt(Piece piece) => VersionsOf(piece) is var versions && piece.Picture is { } name
        ? versions.Select((image, index) => (image, index)).FirstOrDefault(pair => pair.image.Id == name.Image, (null!, -1)).index
        : -1;

    /// <summary>Shows the next version of an asset, or with a negative number one before. After the last comes the first.</summary>
    public void StepVersion(string id, int by)
    {
        if (Scene?.Find(id) is { } piece && VersionsOf(piece) is { Count: > 0 } versions)
        {
            ShowVersion(id, versions[Mathf.PosMod(Math.Max(VersionAt(piece), by < 0 ? 0 : -1) + by, versions.Count)]);
        }
    }

    /// <summary>Shows any version of each asset whose version isn't kept. Those with favorites show one of them.</summary>
    public void Shuffle()
    {
        var picks = new List<(string Id, GalleryImage Image)>();
        foreach (var piece in Assets.Where(piece => !piece.Hidden && piece.Block!.IsKept == false))
        {
            var versions = VersionsOf(piece);
            var choices = versions.Any(image => image.Favorite) ? versions.Where(image => image.Favorite).ToArray() : versions;
            if (choices.Count > 0)
            {
                picks.Add((piece.Id, choices[Random.Shared.Next(choices.Count)]));
            }
        }

        ChangeShots(scene => picks.Aggregate(scene, (all, pick) => Guiding.Show(all, pick.Id, new PictureName(pick.Image.Wall.Id, pick.Image.Id), pick.Image.Guide)));
    }

    /// <summary>
    /// Shows a new picture where its asset has none yet. Undo doesn't take it
    /// away again, since it only fills what the user asked for.
    /// </summary>
    public void Arrive(GalleryImage image)
    {
        var name = new PictureName(image.Wall.Id, image.Id);
        if (image.Guide is { } guide && _draft?.Amend(scene => scene.Pieces.Where(piece => piece.Block?.Key == guide.Asset && piece.Picture is null)
            .Aggregate(scene, (all, piece) => Guiding.Show(all, piece.Id, name, guide))) == true)
        {
            Keep();
        }
    }

    /// <summary>Moves a version to the trash, after another one took its place.</summary>
    public async Task DropVersionAsync(GalleryImage image)
    {
        foreach (var piece in Assets.Where(piece => piece.Picture?.Image == image.Id))
        {
            if (VersionsOf(piece) is { Count: > 1 })
            {
                StepVersion(piece.Id, 1);
            }
            else
            {
                ChangeShots(scene => Guiding.Show(scene, piece.Id, null, null));
            }
        }

        await studio.TrashAsync([image]);
    }

    /// <summary>Adds an asset that has just been painted, and returns its name in the scene, or null when there is no room.</summary>
    public string? AddAsset(Block block, Placement placement, string? title = null)
    {
        if (Scene is not { } scene || scene.Pieces.Count >= Pixapillars.Scenes.Scene.MostPieces)
        {
            studio.Say($"A scene can hold {Pixapillars.Scenes.Scene.MostPieces} objects.");
            return null;
        }

        var id = NewId();
        AddPieces([new Piece(id, title ?? NextAssetName, PieceKind.Picture, placement) { Block = block }]);
        return id;
    }

    /// <summary>What an asset is called before it has words.</summary>
    private string NextAssetName => $"Asset {Assets.Select(piece => piece.Name.StartsWith("Asset ", StringComparison.Ordinal) && int.TryParse(piece.Name.AsSpan(6), out var number) ? number : 0).Append(0).Max() + 1}";

    /// <summary>Replaces what is painted for an asset.</summary>
    /// <param name="id">The asset.</param>
    /// <param name="strokes">Everything painted for it.</param>
    /// <param name="stand">Where it stands for the part of its sheet that it shows, or null to leave it.</param>
    public void PaintAsset(string id, IReadOnlyList<BrushStroke> strokes, Func<Bounds, Placement>? stand) =>
        ChangeShots(scene => Guiding.Paint(scene, id, strokes, stand));

    /// <summary>Changes what is said about the selected assets.</summary>
    public void ChangeAssets(Func<Block, Block> change, string? kind = null) =>
        ChangeSelected(piece => piece.Block is { } block ? piece with { Block = change(block) } : piece, kind);

    /// <summary>Says what an asset is to be. It is called by that until the user names it.</summary>
    public void DescribeAsset(string id, string prompt) => Change(
        scene => scene.With(piece => piece.Id == id && piece.Block is not null, piece => piece with
        {
            Block = piece.Block! with { Prompt = prompt },
            Name = prompt.Trim().Length > 0 && (piece.Name.StartsWith("Asset ", StringComparison.Ordinal) || piece.Name == Guiding.TitleOf(piece.Block!.Prompt)) ? Guiding.TitleOf(prompt) : piece.Name,
        }),
        $"words {id}");

    /// <summary>Puts an asset in the place of an object, which is hidden.</summary>
    public void Redraw(Piece piece, Block block, Placement placement, GalleryImage image)
    {
        Begin();
        Change(scene => scene.With(other => other.Id == piece.Id, other => other with { Hidden = true }));
        if (AddAsset(block, placement, piece.Name) is { } id)
        {
            ChangeShots(scene => Guiding.Show(scene, id, new PictureName(image.Wall.Id, image.Id), image.Guide));
        }

        Settle();
    }

    /// <summary>Replaces the strokes on an image.</summary>
    public void Paint(string id, IReadOnlyList<BrushStroke> strokes) =>
        Change(scene => scene.With(piece => piece.Id == id, piece => piece with { Strokes = strokes }));

    public void ShowPlain(bool plain)
    {
        if (IsPlain != plain)
        {
            IsPlain = plain;
            Changed?.Invoke();
        }
    }

    public bool IsSelected(string id) => _selected.Contains(id);

    /// <summary>Selects one object, or with <paramref name="more"/> adds or removes it. Null selects nothing.</summary>
    public void Select(string? id, bool more = false)
    {
        if (!more)
        {
            _selected.Clear();
        }

        if (id is not null && !(more && _selected.Remove(id)))
        {
            _selected.Add(id);
        }

        IsAlone &= _selected.Count > 0;
        Changed?.Invoke();
    }

    /// <summary>Selects several, or adds them to what is selected or takes them out of it.</summary>
    public void Select(IReadOnlyCollection<string> ids, bool add, bool remove)
    {
        var next = remove ? _selected.Except(ids) : add ? _selected.Union(ids) : ids;
        var selected = next.ToArray();
        _selected.Clear();
        _selected.AddRange(selected);
        IsAlone &= _selected.Count > 0;
        Changed?.Invoke();
    }

    /// <summary>Selects what isn't selected, and lets go of what is.</summary>
    public void SelectOthers() =>
        Select(Scene?.Pieces.Where(piece => !piece.Hidden && !_selected.Contains(piece.Id)).Select(piece => piece.Id).ToArray() ?? [], add: false, remove: false);

    /// <summary>Hides what is selected, or with <paramref name="others"/> everything else that isn't a lamp.</summary>
    public void Hide(bool others)
    {
        if (_selected.Count == 0)
        {
            return;
        }

        var selected = _selected.ToHashSet(StringComparer.Ordinal);
        if (!others)
        {
            _selected.Clear();
            IsAlone = false;
        }

        Change(scene => scene.With(
            piece => !piece.Hidden && (others ? piece.Kind != PieceKind.Lamp && !selected.Contains(piece.Id) : selected.Contains(piece.Id)),
            piece => piece with { Hidden = true }));
    }

    public void ShowHidden() => Change(scene => scene.Pieces.Any(piece => piece.Hidden)
        ? scene.With(piece => piece.Hidden, piece => piece with { Hidden = false })
        : scene);

    public void SelectAll()
    {
        _selected.Clear();
        _selected.AddRange(Scene?.Pieces.Where(piece => !piece.Hidden).Select(piece => piece.Id) ?? []);
        Changed?.Invoke();
    }

    /// <summary>
    /// Puts images in the scene, as their 3D models where they have one. A
    /// single one goes to the given place or the nearest free one.
    /// </summary>
    public void Add(IReadOnlyList<(GalleryImage Image, PictureGroup? Group)> images, Vector3? place = null, bool asPictures = false)
    {
        if (Scene is not { } scene || images.Count == 0)
        {
            return;
        }

        if (scene.Pieces.Count + images.Count > Pixapillars.Scenes.Scene.MostPieces)
        {
            studio.Say($"A scene can hold {Pixapillars.Scenes.Scene.MostPieces} objects.");
            return;
        }

        var pieces = scene.Pieces.ToList();
        var rows = scene.Pieces.Count == 0 && images.Count > 1 ? Arrangement.Rows(images.Count, NewSize) : null;
        for (var index = 0; index < images.Count; index++)
        {
            var (image, group) = images[index];
            var kind = image.Shape is null || asPictures ? PieceKind.Picture : PieceKind.Shape;
            var position = rows?[index] ?? (index == 0 && place is { } point ? new Triple(point.X, 0, point.Z) : Arrangement.Free(pieces, NewSize));
            pieces.Add(new Piece(NewId(), image.Name ?? $"{group?.Name ?? "Image"} {image.Number}", kind, new Placement(position, default, NewSize))
            {
                Picture = new PictureName(image.Wall.Id, image.Id),
                Group = group?.Id,
            });
        }

        AddPieces(pieces.Skip(scene.Pieces.Count).ToArray());
    }

    /// <summary>Adds a lamp beside the selected object, or what the camera looks at, and aims it there.</summary>
    public void AddLamp(LampKind kind)
    {
        if (Scene is not { } scene)
        {
            return;
        }

        if (scene.Pieces.Count >= Pixapillars.Scenes.Scene.MostPieces)
        {
            studio.Say($"A scene can hold {Pixapillars.Scenes.Scene.MostPieces} objects.");
            return;
        }

        var target = Current is { Kind: not PieceKind.Lamp } piece
            ? piece.Placement.Position + new Triple(0, piece.Placement.Size / 2, 0)
            : scene.View.Target;
        var (place, size) = kind switch
        {
            LampKind.Spot => (target + new Triple(1.4f, 1.8f, 1.2f), 0.16f),
            LampKind.Panel or LampKind.Disc => (target + new Triple(-1.3f, 1.4f, 1), 1f),
            LampKind.Tube => (target + new Triple(0, 1.3f, 0.6f), 1f),
            _ => (target + new Triple(0.8f, 0.9f, 0.8f), 0.1f),
        };
        AddPieces([new Piece(NewId(), NameOf(kind), PieceKind.Lamp, new Placement(place, Lamp.Of(kind).ShinesAround ? default : Aim.From(place, target), size)) { Lamp = Lamp.Of(kind) }]);
    }

    /// <summary>What a lamp is called until the user names it.</summary>
    internal static string NameOf(LampKind kind) => kind == LampKind.Bulb ? "Lamp" : kind.ToString();

    /// <summary>Turns the selected lamps to what the camera looks at.</summary>
    public void AimLamps() => ChangeSelected(piece => piece.Lamp is not null && Scene is { } scene
        ? piece with { Placement = piece.Placement with { Turn = Aim.From(piece.Placement.Position, scene.View.Target) } }
        : piece);

    /// <summary>Says which objects a light falls on: the main light, or that of the selected lamps.</summary>
    public void ChangeLink(bool isMain, Func<LightLink, LightLink> change)
    {
        Scene Next(Scene scene) => isMain
            ? scene with { Light = scene.Light with { Link = change(scene.Light.Link) } }
            : scene.With(piece => piece.Lamp is not null && _selected.Contains(piece.Id), piece => piece with { Lamp = piece.Lamp! with { Link = change(piece.Lamp.Link) } });
        if (Scene is { } scene && LightLayers.AreTooMany(Next(scene)))
        {
            studio.Say($"A scene can have {LightLayers.MostLinks} lights that each light other objects.");
            Changed?.Invoke();
            return;
        }

        Change(Next);
    }

    /// <summary>Copies what is selected and selects the copies. They stand beside the originals or, to be moved from there, in the same place.</summary>
    public bool Duplicate(bool inPlace = false)
    {
        var copies = Selected.Select(piece => piece with
        {
            Id = NewId(),

            // Only one of them is what the USD file has there.
            Prim = null,
            Placement = inPlace ? piece.Placement : piece.Placement with { Position = piece.Placement.Position + new Triple(piece.Placement.Size * 0.6f, 0, piece.Placement.Size * 0.3f) },
        }).ToArray();
        if (copies.Length == 0 || Scene!.Pieces.Count + copies.Length > Pixapillars.Scenes.Scene.MostPieces)
        {
            return false;
        }

        AddPieces(copies);
        Select(copies.Select(piece => piece.Id).ToArray(), add: false, remove: false);
        return true;
    }

    /// <summary>Takes the selected objects out of the scene. Their images and 3D models stay.</summary>
    public void Delete()
    {
        var gone = _selected.ToHashSet(StringComparer.Ordinal);
        _selected.Clear();
        IsAlone = false;
        Change(scene => scene with { Pieces = scene.Pieces.Where(piece => !gone.Contains(piece.Id)).ToArray() });
    }

    /// <summary>What is set at one reach alone, without what is inherited.</summary>
    public Look OwnLook(Reach reach) => reach switch
    {
        Reach.Everything => Scene?.Look ?? Pixapillars.Scenes.Look.Unset,
        Reach.Rule => Rule?.Look ?? Pixapillars.Scenes.Look.Unset,
        Reach.Group => Current?.Group is { } group && Scene!.GroupLooks.TryGetValue(group, out var look) ? look : Pixapillars.Scenes.Look.Unset,
        _ => Current?.Look ?? Pixapillars.Scenes.Look.Unset,
    };

    /// <summary>What applies where nothing is set at this reach.</summary>
    public Look WiderLook(Reach reach) => reach switch
    {
        Reach.Everything => Pixapillars.Scenes.Look.Unset,
        Reach.Group or Reach.Rule => Scene?.Look ?? Pixapillars.Scenes.Look.Unset,
        _ => Current is { } piece ? Scene!.WiderLook(piece, TextOf) : Pixapillars.Scenes.Look.Unset,
    };

    public void ChangeLook(Reach reach, Func<Look, Look> change, string? kind = null)
    {
        kind = kind is null ? null : $"{reach} {kind}";
        switch (reach)
        {
            case Reach.Everything:
                Change(scene => scene with { Look = change(scene.Look) }, kind);
                break;
            case Reach.Group when Current?.Group is { } group:
                Change(scene => scene.WithGroupLook(group, change(scene.GroupLooks.GetValueOrDefault(group) ?? Pixapillars.Scenes.Look.Unset)), kind);
                break;
            case Reach.Rule when Rule is { Id: var id }:
                ChangeRule(id, rule => rule with { Look = change(rule.Look) }, kind);
                break;
            case Reach.Object:
                ChangeSelected(piece => piece with { Look = change(piece.Look) }, kind);
                break;
        }
    }

    /// <summary>Starts a rule and works on it. It is the first to be asked.</summary>
    public void AddRule(string words)
    {
        if (Scene is { Rules.Count: >= Pixapillars.Scenes.Scene.MostRules })
        {
            studio.Say($"A scene can have {Pixapillars.Scenes.Scene.MostRules} rules.");
            return;
        }

        _rule = NewId();
        Change(scene => scene with { Rules = [new LookRule(_rule, words, Pixapillars.Scenes.Look.Unset), .. scene.Rules] });
    }

    public void PickRule(string id)
    {
        _rule = id;
        Changed?.Invoke();
    }

    public void ChangeRule(string id, Func<LookRule, LookRule> change, string? kind = null) =>
        Change(scene => scene with { Rules = scene.Rules.Select(rule => rule.Id == id ? change(rule) : rule).ToArray() }, kind);

    /// <summary>Puts a rule before all others, so that it wins where two set the same.</summary>
    public void PutRuleFirst(string id) =>
        Change(scene => scene with { Rules = scene.Rules.OrderByDescending(rule => rule.Id == id).ToArray() });

    public void RemoveRule(string id) => Change(scene => scene with { Rules = scene.Rules.Where(rule => rule.Id != id).ToArray() });

    /// <summary>Takes over the rules of another scene, after those that are here.</summary>
    public void CopyRules(Scene from) => Change(scene => scene with
    {
        Rules = [.. scene.Rules, .. from.Rules.Where(rule => scene.Rules.All(other => other with { Id = rule.Id } != rule)).Select(rule => rule with { Id = NewId() })
            .Take(Pixapillars.Scenes.Scene.MostRules - scene.Rules.Count)],
    });

    /// <summary>The objects a rule is about, or the lamps.</summary>
    public IReadOnlyList<Piece> Matches(LookRule rule) => Scene?.About(rule, TextOf) ?? [];

    public void ChangeRuleLight(Func<LightChange, LightChange> change, string? kind = null)
    {
        if (Rule is { Id: var id })
        {
            ChangeRule(id, rule => rule with { Light = change(rule.Light ?? LightChange.None) }, kind is null ? null : $"rule light {kind}");
        }
    }

    public void ChangeLight(Func<Lighting, Lighting> change, string? kind = null) =>
        Change(scene => scene with { Light = change(scene.Light) }, kind is null ? null : $"light {kind}");

    public void ChangeGrade(Func<Grade, Grade> change, string? kind = null) =>
        Change(scene => scene with { Grade = change(scene.Grade) }, kind is null ? null : $"grade {kind}");

    /// <summary>Makes a shot of the view and goes into it. It starts with the light, looks and color the open shot has for itself.</summary>
    public void KeepShot(string name)
    {
        var shot = new Shot(NewId(), name, Whole!.View) { Light = OpenShot?.Light, Looks = OpenShot?.Looks, Grade = OpenShot?.Grade };
        ChangeShots(scene => Cutting.Insert(scene, shot, scene.OpenShot));
        Enter(shot.Id);
    }

    /// <summary>Goes into a shot and looks from there. Null leaves the open one and keeps the view.</summary>
    public void Enter(string? id)
    {
        if (CanBrush)
        {
            // The view of the shot is what the user wants to see now.
            ShowAlone(false);
        }

        if (_draft is { } draft && draft.Enter(id is null ? null : draft.Scene.FindShot(id)))
        {
            PickedKeys = new HashSet<KeyName>();
            Records &= id is not null;
            Keep();
        }
    }

    public void ChangeShot(Func<Shot, Scene, Shot> change, string? kind = null)
    {
        if (OpenShot is { Id: var id } && Whole?.Seen is { } seen)
        {
            ChangeShots(scene => WithShot(scene, id, shot => change(shot, seen)), kind);
        }
    }

    /// <summary>Changes any shot, also one that isn't open.</summary>
    public void ChangeShot(string id, Func<Shot, Shot> change, string? kind = null) =>
        ChangeShots(scene => WithShot(scene, id, change), kind is null ? null : $"{id} {kind}");

    /// <summary>Divides the open shot at the playhead.</summary>
    public void SplitShot()
    {
        if (OpenShot is { } shot && Playhead > 0)
        {
            var id = NewId();
            ChangeShots(scene => Cutting.Split(scene, shot.Id, scene.Playhead, id, FreeName(shot.Name)));
            Enter(id);
        }
    }

    public void DuplicateShot(string id)
    {
        if (Whole?.FindShot(id) is { } shot)
        {
            var copy = NewId();
            ChangeShots(scene => Cutting.Duplicate(scene, id, copy, FreeName(shot.Name)));
            Enter(copy);
        }
    }

    /// <summary>What the next shot is called: a number after all others.</summary>
    public string NextName
    {
        get
        {
            var shots = Whole?.Shots ?? [];
            var numbers = shots.Select(shot => shot.Name.StartsWith("Shot ", StringComparison.Ordinal) && int.TryParse(shot.Name.AsSpan(5), out var number) ? number : 0);
            return $"Shot {numbers.Append(shots.Count).Max() + 1}";
        }
    }

    private string FreeName(string name)
    {
        var taken = Whole!.Shots.Select(shot => shot.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var stem = System.Text.RegularExpressions.Regex.Replace(name, " ?[b-z]$", string.Empty);
        return Enumerable.Range('b', 25).Select(letter => $"{stem}{(char)letter}").FirstOrDefault(next => !taken.Contains(next)) ?? NextName;
    }

    public void ForgetShot(string id)
    {
        if (OpenShot?.Id == id)
        {
            Enter(null);
        }

        ChangeShots(scene => Cutting.Remove(scene, id));
    }

    /// <summary>Keeps a look in the project under a name; one with the same name is replaced.</summary>
    public void KeepLook(string name, Look look)
    {
        if (Project is { } project)
        {
            var kept = project.Looks.Where(saved => !string.Equals(saved.Name, name, StringComparison.CurrentCultureIgnoreCase));
            studio.Book.ChangeLooks(project, [.. kept, new SavedLook(NewId(), name, look)]);
            Changed?.Invoke();
        }
    }

    public void ForgetLook(SavedLook look)
    {
        if (Project is { } project)
        {
            studio.Book.ChangeLooks(project, project.Looks.Where(saved => saved.Id != look.Id).ToArray());
            Changed?.Invoke();
        }
    }

    /// <summary>Materials made of nodes that were kept to use in any project.</summary>
    public IReadOnlyList<ShaderNetwork> KeptMaterials => _materials ??= studio.Materials.List();

    public async Task<bool> KeepMaterialAsync(ShaderNetwork material)
    {
        try
        {
            await studio.Materials.KeepAsync(material);
            _materials = null;
            Changed?.Invoke();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The material couldn't be kept. {error.Message}");
            return false;
        }
    }

    public void ForgetMaterial(string id)
    {
        try
        {
            studio.Materials.Forget(id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The material couldn't be deleted. {error.Message}");
        }

        _materials = null;
        Changed?.Invoke();
    }

    /// <summary>A name that no other material in the scene or among those that were kept has.</summary>
    public string FreeMaterialName(string wanted)
    {
        var taken = Whole!.Materials.Concat(KeptMaterials).Select(material => material.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? wanted : $"{wanted} {number}").First(name => !taken.Contains(name));
    }

    public string? GroupName(string? id) => Source.GroupName(id);

    private static string NewId() => Guid.NewGuid().ToString("N");

    private void AddPieces(IReadOnlyList<Piece> pieces)
    {
        _selected.Clear();
        if (pieces.Count == 1)
        {
            _selected.Add(pieces[0].Id);
        }

        Change(scene => scene with { Pieces = [.. scene.Pieces, .. pieces] });
    }

    private void Keep()
    {
        if (OpenShot is { } shot && Playhead >= shot.Length)
        {
            _draft!.Seek(shot.Length - 1);
        }

        studio.Book.ChangeScene(Project!, _draft!.Scene);
        Changed?.Invoke();
    }
}
