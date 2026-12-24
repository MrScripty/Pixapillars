using Godot;
using Pixapillars.Grading;
using Pixapillars.Library;
using Pixapillars.Scenes;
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
    private const float NewSize = 1;
    private readonly List<string> _selected = [];
    private SceneDraft? _draft;
    private Scene? _kept;
    private Scene? _seen;
    private Viewpoint? _near;
    private bool _isStale;
    private bool _brushes;
    private string? _rule;

    /// <summary>The scene, or how it is worked on, changed.</summary>
    public event Action? Changed;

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

    /// <summary>The rule whose look is being worked on: the picked one, or else the first.</summary>
    public LookRule? Rule => Scene?.Rules is { Count: > 0 } rules ? rules.FirstOrDefault(rule => rule.Id == _rule) ?? rules[0] : null;

    public bool CanUndo => _draft?.CanUndo == true;

    public bool CanRedo => _draft?.CanRedo == true;

    public SceneTool Tool { get; private set; }

    /// <summary>Whether only the selected objects are shown.</summary>
    public bool IsAlone { get; private set; }

    /// <summary>Whether a single image is shown alone, whose mask can be painted.</summary>
    public bool CanBrush => IsAlone && _selected.Count == 1 && _draft?.Scene.Find(_selected[0]) is { Kind: PieceKind.Picture, Hidden: false };

    /// <summary>Whether a drag paints instead of moving the image.</summary>
    public bool IsBrushing => _brushes && CanBrush;

    public BrushSettings Brush { get; private set; } = new();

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
        _selected.Clear();
        Changed?.Invoke();
    }

    public GalleryImage? Find(PictureName name) =>
        studio.Walls.FirstOrDefault(wall => wall.Id == name.Wall)?.Find(name.Image);

    public IReadOnlyList<Project> Projects => studio.Book.Projects;

    public PieceText TextOf(Piece piece)
    {
        var image = piece.Picture is { } name ? Find(name) : null;
        return new PieceText(piece.Name, GroupName(piece.Group), image?.Prompt, image?.Labels.Select(label => label.Label).ToArray());
    }

    /// <summary>Changes the scene. Changes of the same kind in quick succession are undone together.</summary>
    public void Change(Func<Scene, Scene> change, string? kind = null)
    {
        if (_draft?.Change(scene => scene.Edit(change), kind) == true)
        {
            Keep();
        }
    }

    /// <summary>Changes the list of shots, which isn't part of any shot.</summary>
    private void ChangeShots(Func<Scene, Scene> change)
    {
        if (_draft?.Change(change) == true)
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
        else if (_draft is { } draft && change(draft.Scene.View) is { IsValid: true } view && draft.Look(view))
        {
            Keep();
        }
    }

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
        _brushes = true;
        Changed?.Invoke();
    }

    /// <summary>Takes the brush in hand, or changes it.</summary>
    public void UseBrush(Func<BrushSettings, BrushSettings> change)
    {
        (Brush, _brushes) = (change(Brush), true);
        Changed?.Invoke();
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
            LampKind.Panel => (target + new Triple(-1.3f, 1.4f, 1), 1f),
            _ => (target + new Triple(0.8f, 0.9f, 0.8f), 0.1f),
        };
        AddPieces([new Piece(NewId(), NameOf(kind), PieceKind.Lamp, new Placement(place, kind == LampKind.Bulb ? default : Aim.From(place, target), size)) { Lamp = Lamp.Of(kind) }]);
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

    /// <summary>The objects a rule is about.</summary>
    public IReadOnlyList<Piece> Matches(LookRule rule) =>
        Scene?.Pieces.Where(piece => piece.Kind != PieceKind.Lamp && rule.Matches(TextOf(piece))).ToArray() ?? [];

    public void ChangeLight(Func<Lighting, Lighting> change, string? kind = null) =>
        Change(scene => scene with { Light = change(scene.Light) }, kind is null ? null : $"light {kind}");

    public void ChangeGrade(Func<Grade, Grade> change, string? kind = null) =>
        Change(scene => scene with { Grade = change(scene.Grade) }, kind is null ? null : $"grade {kind}");

    /// <summary>Makes a shot of the view and goes into it. It starts with the light, looks and color the open shot has for itself.</summary>
    public void KeepShot(string name)
    {
        var shot = (OpenShot ?? new Shot(string.Empty, name, Viewpoint.Default)) with { Id = NewId(), Name = name, View = Whole!.View };
        ChangeShots(scene => scene with { Shots = [.. scene.Shots, shot] });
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
            Keep();
        }
    }

    public void ChangeShot(Func<Shot, Scene, Shot> change)
    {
        if (OpenShot is { Id: var id } && Whole?.Seen is { } seen)
        {
            ChangeShots(scene => scene with { Shots = scene.Shots.Select(shot => shot.Id == id ? change(shot, seen) : shot).ToArray() });
        }
    }

    public void ForgetShot(string id)
    {
        if (OpenShot?.Id == id)
        {
            Enter(null);
        }

        ChangeShots(scene => scene with { Shots = scene.Shots.Where(shot => shot.Id != id).ToArray() });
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

    public string? GroupName(string? id) => Project?.Groups.FirstOrDefault(group => group.Id == id)?.Name;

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
        studio.Book.ChangeScene(Project!, _draft!.Scene);
        Changed?.Invoke();
    }
}
