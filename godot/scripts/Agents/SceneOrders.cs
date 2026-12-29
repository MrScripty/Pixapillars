using System.Text.Json;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Tracking;

namespace Pixapillars.Agents;

/// <summary>An image or 3D model of the project that can be put in a scene.</summary>
public sealed record AssetPick(PictureName Picture, PieceKind Kind, string Name);

/// <summary>
/// The changes agents can make to a scene. Each is one of a fixed set, says
/// what it is to be and not by how much, and is checked before anything
/// changes. Either all of a list are made or none.
/// </summary>
public static class SceneOrders
{
    public const int Most = 200;
    private const string Everywhere = "scene";
    private const string InShot = "shot";
    private const string AtFrame = "frame";
    private const float NewSize = 1;
    private const string ObjectAbout = "Its id or name";

    /// <summary>What agents call the material that an object's file has.</summary>
    public const string OwnMaterial = "own";

    private const string NoMaterial = "none";

    private static readonly Field[] LookFields =
    [
        new("material", new Words(ShaderNetwork.LongestName, $"What it is made of, for 3D models: a material that get_shot names, or one of {string.Join(", ", ReadyMade.All.Select(material => material.Name))}. {OwnMaterial} is what its file has, and {NoMaterial} leaves it to a wider look. All else in a look comes on top")),
        new("paint", new Paint("A color to paint it with")),
        new("cover", new Amount(0, 1, "How much of the paint covers its own colors")),
        new("gloss", new Amount(-1, 1, "Smoother above 0, rougher below")),
        new("metal", new Amount(-1, 1, "More like metal above 0")),
        new("varnish", new Amount(0, 1, "A layer of clear varnish")),
        new("glow", new Amount(0, 8, "Light of its own")),
    ];

    private const string NoImage = "none";

    private static readonly Field[] ShareFields =
    [
        new("diffuse", new Amount(0, Lamp.MostShare, "How much of it surfaces scatter, where 1 is usual")),
        new("shine", new Amount(0, Lamp.MostShare, "How strong it shows in what shines, where 1 is usual")),
        new("shadow", new Amount(0, 1, "How dark its shadows are. 0 is none")),
    ];

    private static readonly Field[] LampFields =
    [
        new("color", new Paint()),
        new("strength", new Amount(0, Lamp.Strongest)),
        new("reach", new Amount(0.1, 100, "How far its light goes")),
        new("cone", new Amount(Lamp.NarrowestCone, Lamp.WidestCone, "For a spot: its angle in degrees")),
        new("edge", new Amount(0, 1, "For a spot: how gradually its light ends")),
        new("aimAt", new Three(-10_000, 10_000, "A place it is turned to")),
        new("falloff", new Amount(0, Lamp.MostFalloff, "How fast it fades with distance. Real light has 2, usual here is 1.4, and 0 is as bright everywhere up to its reach")),
        .. ShareFields,
        new("image", new Words(200, $"An asset whose image a bulb or a spot throws, and a panel, a disc or a tube shines with. {NoImage} takes it away")),
    ];

    private static readonly Form ObjectName = new Words(200, ObjectAbout);

    public static Form Form { get; } = new ListOf(
        new Fields(
        [
            new Field("place", new Fields(
            [
                new Field("object", ObjectName, IsNeeded: true),
                new Field("position", new Three(-10_000, 10_000, "The middle of its foot. X is to the right, Y away and Z up")),
                new Field("turn", new Three(-10_000, 10_000, "Degrees about X, Y and Z")),
                new Field("size", new Amount(Placement.Smallest, Placement.Largest, "Its longest edge before it is stretched")),
                new Field("stretch", new Three(Placement.LeastStretch, Placement.MostStretch, "How much longer it is along each of its own axes")),
                new Field("hidden", new Flag()),
                new Field("for", new Choice([Everywhere, InShot, AtFrame], "scene: in every shot where it doesn't move, which is usual. shot: only in this one. frame: sets a key at the frame, so that it moves there from its last key")),
            ], "Places an object or a lamp")),
            new Field("look", new Fields(
            [
                new Field("object", new Words(200, $"{ObjectAbout}. Leave it and the group out for the look of everything")),
                new Field("group", new Words(200, "The id of a group")),
                new Field("clear", new Flag("Forgets what was set before")),
                .. LookFields,
            ], "Changes how a surface looks. What isn't named stays")),
            new Field("lamp", new Fields([new Field("object", ObjectName, IsNeeded: true), .. LampFields], "Changes a lamp")),
            new Field("light", new Fields(
            [
                new Field("sun", new Amount(0, Lighting.StrongestSun, "Strength of the main light")),
                new Field("sunTurn", new Amount(-360, 360, "Where it comes from around the scene, in degrees. 0 is from the front")),
                new Field("sunHeight", new Amount(0, 90, "Degrees above the floor")),
                new Field("warmth", new Amount(1500, 15000, "Its color temperature in Kelvin")),
                new Field("sunColor", new Paint("A color its light goes through. ffffff is none")),
                new Field("softness", new Amount(0, 1, "Of its shadows")),
                .. ShareFields,
                new Field("fill", new Amount(0, Lighting.StrongestSurroundings, "Light from all around")),
                new Field("fillColor", new Paint("A color that light goes through. ffffff is none")),
                new Field("bounce", new Amount(0, 2, "Light that surfaces throw on each other")),
                new Field("exposure", new Amount(-4, 4, "In stops")),
                new Field("bloom", new Amount(0, 1, "Light spilling from bright places")),
                new Field("backdrop", new Paint("Color behind everything")),
                new Field("floor", new Flag("Whether there is a floor")),
                new Field("floorColor", new Paint()),
                new Field("floorShine", new Amount(0, 1, "How much the floor mirrors")),
            ], "Changes the main light and what is around the scene")),
            new Field("camera", new Fields(
            [
                new Field("target", new Three(-10_000, 10_000, "What it looks at and has in focus")),
                new Field("turn", new Amount(-360, 360, "Degrees around the target. 0 is from the front, 90 from the right")),
                new Field("tilt", new Amount(-89, 89, "Degrees above the target")),
                new Field("distance", new Amount(0.05, 2000)),
                new Field("lens", new Amount(Viewpoint.ShortestLens, Viewpoint.LongestLens, "In millimeters")),
                new Field("blur", new Amount(0, 1, "Of what is out of focus")),
                new Field("for", new Choice([InShot, AtFrame], "frame sets a key at the frame, so that the camera moves there")),
            ], "Changes the camera of the shot")),
            new Field("color", new Fields(
            [
                new Field("object", new Words(200, $"{ObjectAbout}. Leave it out for the finished picture")),
                new Field("temperature", new Amount(-4000, 4000, "Warmer above 0")),
                new Field("tint", new Amount(-100, 100, "Green below 0, magenta above")),
                new Field("contrast", new Amount(0, 2, "1 is neutral")),
                new Field("saturation", new Amount(0, 2, "1 is neutral")),
                new Field("hue", new Amount(-180, 180)),
                new Field("shadows", new Amount(-1, 1)),
                new Field("highlights", new Amount(-1, 1)),
            ], "Corrects colors")),
            new Field("add", new Fields(
            [
                new Field("asset", new Words(200, "The id of an asset"), IsNeeded: true),
                new Field("name", new Words(100)),
                new Field("position", new Three(-10_000, 10_000, "Left out, it goes to a free place")),
                new Field("turn", new Three(-10_000, 10_000)),
                new Field("size", new Amount(Placement.Smallest, Placement.Largest)),
                new Field("for", new Choice([Everywhere, InShot], "shot: the others don't show it")),
            ], "Puts an asset of the project in the scene")),
            new Field("addLamp", new Fields(
            [
                new Field("kind", new Choice(["bulb", "spot", "panel", "disc", "tube"], "A tube lies along its X axis"), IsNeeded: true),
                new Field("name", new Words(100)),
                new Field("position", new Three(-10_000, 10_000), IsNeeded: true),
                new Field("size", new Amount(Placement.Smallest, Placement.Largest, "Larger ones have softer shadows")),
                new Field("for", new Choice([Everywhere, InShot], "shot: it is off in the others")),
                .. LampFields,
            ], "Adds a lamp")),
            new Field("remove", new Fields([new Field("object", ObjectName, IsNeeded: true)], "Takes an object or a lamp out of the scene and all its shots. To leave it out of one shot, hide it there with place")),
            new Field("shot", new Fields(
            [
                new Field("name", new Words(100)),
                new Field("action", new Words(Shot.LongestText, "What happens in it")),
                new Field("dialogue", new Words(Shot.LongestText, "What is said in it")),
                new Field("length", new Amount(1, Shot.Longest, "In frames", IsWhole: true)),
                new Field("ownLight", new Flag("Whether its light and lamps are its own, so that changing them leaves other shots alone")),
                new Field("ownLooks", new Flag("The same for how surfaces look")),
                new Field("ownColor", new Flag("The same for the color correction of the picture")),
            ], "Changes the shot itself")),
        ], TakesOne: true),
        Most,
        "Made in this order as one step. Each entry has exactly one of the changes, such as {\"look\": {\"object\": \"Kettle\", \"gloss\": 0.4}}");

    /// <summary>
    /// Whether the kept versions of the shots that look different have everything a change took away.
    /// What is said about a shot isn't in them, nor is anything that none of these shots shows.
    /// </summary>
    public static bool CanBeBroughtBack(Scene before, Scene after, IReadOnlyCollection<Shot> changed)
    {
        var kept = changed.SelectMany(shot => ShotStill.Of(before, shot).Pieces).Select(piece => piece.Id).ToHashSet(StringComparer.Ordinal);
        return changed.Count > 0 && !before.Shots.Any(shot => HasOtherWords(shot, after))
            && before.Pieces.All(piece => kept.Contains(piece.Id) || piece.Equals(after.Find(piece.Id)));
    }

    /// <summary>Whether something else is said about a shot after a change.</summary>
    public static bool HasOtherWords(Shot before, Scene after) => after.FindShot(before.Id) is not { } shot
        || (shot.Name, shot.Action, shot.Dialogue) != (before.Name, before.Action, before.Dialogue);

    /// <summary>Makes the changes as a shot has the scene, or without one in the scene itself.</summary>
    /// <param name="scene">With all its shots.</param>
    /// <param name="shot">The shot, by its identifier.</param>
    /// <param name="frame">The frame of the shot where objects that move are placed.</param>
    /// <param name="changes">What was checked with <see cref="Form"/>.</param>
    /// <param name="assets">Finds an asset of the project.</param>
    /// <param name="newId">Makes identifiers.</param>
    /// <returns>The changed scene, and the names of what was added.</returns>
    public static (Scene Scene, IReadOnlyList<Piece> Added) Apply(
        Scene scene, string? shot, int frame, JsonElement changes, Func<string, AssetPick?> assets, Func<string> newId)
    {
        var added = new List<string>();
        var (view, open, playhead) = (scene.View, scene.OpenShot, scene.Playhead);
        scene = scene with { OpenShot = shot, Playhead = frame };
        var index = 0;
        foreach (var change in changes.EnumerateArray())
        {
            var order = change.EnumerateObject().Single();
            try
            {
                scene = new Work(scene, frame, assets, newId, added).Do(order.Name, order.Value);
            }
            catch (AgentException error)
            {
                throw new AgentException($"Nothing was changed. {order.Name} (change {index + 1}): {error.Message}");
            }

            index++;
        }

        scene = scene with { View = view, OpenShot = open, Playhead = playhead };
        return scene.IsValid
            ? (scene, added.Select(scene.Find).OfType<Piece>().ToArray())
            : throw new AgentException("Nothing was changed. Together the changes would make a scene that can't be.");
    }

    /// <summary>Finds an object by its identifier, or by its name when only one has it.</summary>
    public static Piece Find(Scene scene, string name)
    {
        if (scene.Find(name) is { } piece)
        {
            return piece;
        }

        var called = scene.Pieces.Where(piece => piece.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return called.Length switch
        {
            1 => called[0],
            0 => throw new AgentException($"There is no object \"{name}\". get_shot lists them."),
            _ => throw new AgentException($"{called.Length} objects are called \"{name}\". Use the id of one: {string.Join(", ", called.Take(10).Select(other => other.Id))}."),
        };
    }

    private sealed record Work(Scene Scene, int Frame, Func<string, AssetPick?> Assets, Func<string> NewId, List<string> Added)
    {
        private Shot? Shot => Scene.OpenShot is { } id ? Scene.FindShot(id) : null;

        private Shot Needed => Shot ?? throw new AgentException("This needs a shot.");

        public Scene Do(string order, JsonElement what) => order switch
        {
            "place" => Place(what),
            "look" => Look(what),
            "lamp" => Light(what),
            "light" => Scene.Edit(seen => seen with { Light = Of(seen.Light, what) }),
            "camera" => Aim(what),
            "color" => Correct(what),
            "add" => Add(what),
            "addLamp" => AddLamp(what),
            "remove" => Remove(Find(Scene, what.Text("object")!)),
            "shot" => Say(what),
            _ => throw new AgentException("There is no such change."),
        };

        private Scene Place(JsonElement what)
        {
            var piece = Find(Scene.Seen, what.Text("object")!);
            var placement = new Placement(
                what.Triple("position") is { } position ? Axes.Stored(position) : piece.Placement.Position,
                what.Triple("turn") is { } turn ? Axes.Stored(turn) : piece.Placement.Turn,
                what.Number("size") ?? piece.Placement.Size)
            {
                Stretch = what.Triple("stretch") is { } stretch ? Axes.Factors(stretch) : piece.Placement.Stretch,
            };
            return Stand(Scene, piece, placement, what.Truth("hidden") ?? piece.Hidden, what.Text("for") ?? Everywhere);
        }

        private Scene Stand(Scene scene, Piece piece, Placement placement, bool hidden, string reach)
        {
            if (reach == Everywhere)
            {
                return scene.Edit(seen => seen.With(other => other.Id == piece.Id, other => other with { Placement = placement, Hidden = hidden }));
            }

            var shot = Needed;
            var keys = shot.Moves.GetValueOrDefault(piece.Id) ?? [];
            if (reach == InShot && keys.Count > 1)
            {
                throw new AgentException($"\"{piece.Name}\" moves in this shot. Say \"for\": \"frame\" and at which frame.");
            }

            if (reach == InShot)
            {
                return Change(scene, shot with { Moves = new Dictionary<string, IReadOnlyList<PlaceKey>>(shot.Moves) { [piece.Id] = [new PlaceKey(0, placement, hidden)] } });
            }

            // It has to come from somewhere: until now it stood where it was.
            shot = keys.Count == 0 && Frame > 0 ? shot.WithPlace(piece.Id, 0, piece.Placement, piece.Hidden) : shot;
            return Change(scene, shot.WithPlace(piece.Id, Frame, placement, hidden));
        }

        private Scene Look(JsonElement what)
        {
            if (what.Text("group") is { } group)
            {
                if (what.Has("object"))
                {
                    throw new AgentException("Name an object or a group, not both.");
                }

                return Scene.Pieces.Any(piece => piece.Group == group)
                    ? Scene.Edit(seen => seen.WithGroupLook(group, Of(seen.GroupLooks.GetValueOrDefault(group) ?? Scenes.Look.Unset, what)))
                    : throw new AgentException($"No object is in a group \"{group}\". get_shot lists the groups.");
            }

            if (what.Text("object") is not { } name)
            {
                return Scene.Edit(seen => seen with { Look = Of(seen.Look, what) });
            }

            var piece = Find(Scene, name);
            return piece.Kind == PieceKind.Lamp
                ? throw new AgentException($"\"{piece.Name}\" is a lamp. Use lamp instead.")
                : Scene.Edit(seen => seen.With(other => other.Id == piece.Id, other => other with { Look = Of(other.Look, what) }));
        }

        private Scene Light(JsonElement what)
        {
            var piece = Find(Scene, what.Text("object")!);
            if (piece.Lamp is null)
            {
                throw new AgentException($"\"{piece.Name}\" isn't a lamp.");
            }

            var next = Scene.Edit(seen => seen.With(other => other.Id == piece.Id, other => other with { Lamp = Of(other.Lamp!, what) }));
            return what.Triple("aimAt") is { } target
                ? next.Edit(seen => seen.With(other => other.Id == piece.Id, other => other with { Placement = other.Placement with { Turn = Scenes.Aim.From(other.Placement.Position, Axes.Stored(target)) } }))
                : next;
        }

        private Scene Aim(JsonElement what)
        {
            var shot = Needed;
            var now = shot.ViewAt(Frame);
            var view = now with
            {
                Target = what.Triple("target") is { } target ? Axes.Stored(target) : now.Target,
                Turn = what.Number("turn") ?? now.Turn,
                Tilt = what.Number("tilt") ?? now.Tilt,
                Distance = what.Number("distance") ?? now.Distance,
                Lens = what.Number("lens") ?? now.Lens,
                Blur = what.Number("blur") ?? now.Blur,
            };
            if ((what.Text("for") ?? InShot) == AtFrame)
            {
                return Change(Scene, shot.WithView(Frame, view));
            }

            return shot.Camera.Count > 1
                ? throw new AgentException("The camera moves in this shot. Say \"for\": \"frame\" and at which frame.")
                : Change(Scene, shot with { Camera = [], View = view });
        }

        private Scene Correct(JsonElement what)
        {
            if (what.Text("object") is not { } name)
            {
                return Scene.Edit(seen => seen with { Grade = Of(seen.Grade, what) });
            }

            var piece = Find(Scene, name);
            return piece.Kind == PieceKind.Lamp
                ? throw new AgentException($"\"{piece.Name}\" is a lamp. Change its color with lamp.")
                : Scene.Edit(seen => seen.With(other => other.Id == piece.Id, other => other with { Look = other.Look with { Grade = Of(other.Look.Grade ?? Grading.Grade.Neutral, what) } }));
        }

        private Scene Add(JsonElement what)
        {
            var asset = Assets(what.Text("asset")!) ?? throw new AgentException($"The project has no asset \"{what.Text("asset")}\". list_assets lists them.");
            var size = what.Number("size") ?? NewSize;
            var position = what.Triple("position") is { } place ? Axes.Stored(place) : Arrangement.Free(Scene.Pieces, size);
            return Put(
                new Piece(NewId(), what.Text("name") ?? asset.Name, asset.Kind, new Placement(position, Axes.Stored(what.Triple("turn") ?? default), size)) { Picture = asset.Picture },
                what);
        }

        private Scene AddLamp(JsonElement what)
        {
            var kind = Enum.Parse<LampKind>(what.Text("kind")!, ignoreCase: true);
            var position = Axes.Stored(what.Triple("position")!.Value);
            var turn = what.Triple("aimAt") is { } target ? Scenes.Aim.From(position, Axes.Stored(target)) : default;
            return Put(
                new Piece(NewId(), what.Text("name") ?? $"{kind}", PieceKind.Lamp, new Placement(position, turn, what.Number("size") ?? (Lamp.Of(kind).IsWide ? 1 : 0.15f))) { Lamp = Of(Lamp.Of(kind), what) },
                what);
        }

        private Scene Put(Piece piece, JsonElement what)
        {
            if (Scene.Pieces.Count >= Scene.MostPieces)
            {
                throw new AgentException($"A scene can hold {Scene.MostPieces} objects.");
            }

            Added.Add(piece.Id);
            if (what.Text("for") != InShot)
            {
                return Scene.Edit(seen => seen with { Pieces = [.. seen.Pieces, piece] });
            }

            _ = Needed;
            return Stand(Scene with { Pieces = [.. Scene.Pieces, piece with { Hidden = true }] }, piece, piece.Placement, false, InShot);
        }

        /// <summary>Nothing of it stays behind in the shots.</summary>
        private Scene Remove(Piece piece) => Scene with
        {
            Pieces = Scene.Pieces.Where(other => other.Id != piece.Id).ToArray(),
            Shots = Scene.Shots.Select(shot => shot.Moves.ContainsKey(piece.Id)
                ? shot with { Moves = shot.Moves.Where(move => move.Key != piece.Id).ToDictionary(move => move.Key, move => move.Value) }
                : shot).ToArray(),
        };

        private Scene Say(JsonElement what)
        {
            var shot = Needed;
            var seen = shot.Unmoved(Scene);
            shot = shot with
            {
                Name = what.Text("name") ?? shot.Name,
                Action = what.Text("action") ?? shot.Action,
                Dialogue = what.Text("dialogue") ?? shot.Dialogue,
                Length = what.Whole("length") ?? shot.Length,
            };
            shot = what.Truth("ownLight") is { } light && light == shot.Light is null ? shot.WithOwnLight(seen, light) : shot;
            shot = what.Truth("ownLooks") is { } looks && looks == shot.Looks is null ? shot.WithOwnLooks(seen, looks) : shot;
            shot = what.Truth("ownColor") is { } color && color == shot.Grade is null ? shot.WithOwnGrade(seen, color) : shot;
            return Change(Scene, shot);
        }

        private static Scene Change(Scene scene, Shot shot) => scene with { Shots = scene.Shots.Select(other => other.Id == shot.Id ? shot : other).ToArray() };

        private Look Of(Look look, JsonElement what)
        {
            look = what.Truth("clear") == true ? Scenes.Look.Unset : look;
            return look with
            {
                Material = what.Text("material") switch
                {
                    null => look.Material,
                    NoMaterial => null,
                    OwnMaterial => ReadyMade.AsInFile,
                    { } name => Scene.Materials.Concat(ReadyMade.All).FirstOrDefault(material => material.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        ?? throw new AgentException($"There is no material \"{name}\". get_shot tells what is in use, and the tool's description names the others."),
                },
                Paint = what.Text("paint")?.ToLowerInvariant() ?? look.Paint,
                Cover = what.Number("cover") ?? look.Cover,
                Gloss = what.Number("gloss") ?? look.Gloss,
                Metal = what.Number("metal") ?? look.Metal,
                Varnish = what.Number("varnish") ?? look.Varnish,
                Glow = what.Number("glow") ?? look.Glow,
            };
        }

        private Lamp Of(Lamp lamp, JsonElement what) => lamp with
        {
            Falloff = what.Number("falloff") is { } falloff ? Lamp.Unless(falloff, Lamp.UsualFalloff) : lamp.Falloff,
            Diffuse = what.Number("diffuse") is { } diffuse ? Lamp.Unless(diffuse, 1) : lamp.Diffuse,
            Shine = what.Number("shine") is { } shine ? Lamp.Unless(shine, 1) : lamp.Shine,
            Shadow = what.Number("shadow") is { } shadow ? Lamp.Unless(shadow, 1) : lamp.Shadow,
            Picture = what.Text("image") switch
            {
                null => lamp.Picture,
                NoImage => null,
                { } name => Assets(name)?.Picture ?? throw new AgentException($"The project has no asset \"{name}\". list_assets lists them."),
            },
            Color = what.Text("color")?.ToLowerInvariant() ?? lamp.Color,
            Strength = what.Number("strength") ?? lamp.Strength,
            Reach = what.Number("reach") ?? lamp.Reach,
            Cone = what.Number("cone") ?? lamp.Cone,
            Edge = what.Number("edge") ?? lamp.Edge,
        };

        private static Lighting Of(Lighting light, JsonElement what) => light with
        {
            Sun = what.Number("sun") ?? light.Sun,
            SunDiffuse = what.Number("diffuse") is { } diffuse ? Lamp.Unless(diffuse, 1) : light.SunDiffuse,
            SunShine = what.Number("shine") is { } shine ? Lamp.Unless(shine, 1) : light.SunShine,
            SunShadow = what.Number("shadow") is { } shadow ? Lamp.Unless(shadow, 1) : light.SunShadow,
            SunTurn = what.Number("sunTurn") ?? light.SunTurn,
            SunHeight = what.Number("sunHeight") ?? light.SunHeight,
            Warmth = what.Number("warmth") ?? light.Warmth,
            Softness = what.Number("softness") ?? light.Softness,
            SunColor = what.Text("sunColor") is { } sunColor ? LightGain.Unless(sunColor) : light.SunColor,
            Surroundings = what.Number("fill") ?? light.Surroundings,
            SurroundColor = what.Text("fillColor") is { } fillColor ? LightGain.Unless(fillColor) : light.SurroundColor,
            Bounce = what.Number("bounce") ?? light.Bounce,
            Exposure = what.Number("exposure") ?? light.Exposure,
            Bloom = what.Number("bloom") ?? light.Bloom,
            Behind = what.Has("backdrop") ? Backdrop.Color : light.Behind,
            BackdropColor = what.Text("backdrop")?.ToLowerInvariant() ?? light.BackdropColor,
            Floor = what.Truth("floor") ?? light.Floor,
            FloorColor = what.Text("floorColor")?.ToLowerInvariant() ?? light.FloorColor,
            FloorShine = what.Number("floorShine") ?? light.FloorShine,
        };

        private static Grading.Grade Of(Grading.Grade grade, JsonElement what) => grade with
        {
            Temperature = what.Number("temperature") ?? grade.Temperature,
            Tint = what.Number("tint") ?? grade.Tint,
            Contrast = what.Number("contrast") ?? grade.Contrast,
            Saturation = what.Number("saturation") ?? grade.Saturation,
            Hue = what.Number("hue") ?? grade.Hue,
            Shadows = what.Number("shadows") ?? grade.Shadows,
            Highlights = what.Number("highlights") ?? grade.Highlights,
        };
    }
}
