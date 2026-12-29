using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pixapillars.Scenes;

namespace Pixapillars.Usd;

/// <summary>What the files of new things are called in their folder, once they are there.</summary>
/// <param name="Folder">The folder with all of them beside the description, or null when there are none.</param>
/// <param name="Objects">The USD file with new objects, or null.</param>
/// <param name="Paths">Where each new object is in that file, by its identifier or its group's.</param>
/// <param name="Pictures">The images that lamps shine with.</param>
/// <param name="Around">The panorama of the light from all around, or null.</param>
public sealed record UsdFresh(string? Folder, string? Objects, IReadOnlyDictionary<string, IReadOnlyList<string>> Paths, IReadOnlyDictionary<PictureName, string> Pictures, string? Around)
{
    public static UsdFresh None { get; } = new(null, null, new Dictionary<string, IReadOnlyList<string>>(), new Dictionary<PictureName, string>(), null);

    /// <summary>The materials made of nodes that objects of the file have now, by the object.</summary>
    public IReadOnlyDictionary<string, UsdFreshMaterial> Materials { get; init; } = new Dictionary<string, UsdFreshMaterial>();
}

/// <summary>A material made of nodes in a file beside the layer.</summary>
/// <param name="HasOwn">Whether it builds on what the object has of its own.</param>
public sealed record UsdFreshMaterial(string File, string Path, bool HasOwn);

/// <summary>
/// What a scene has other than the USD file that it came from. The helper
/// writes that as a layer that lies on top of the file.
/// </summary>
public sealed class UsdEdits
{
    /// <summary>Light in USD fades as real light does.</summary>
    private const float RealFalloff = 2;
    private const string Everything = "all";
    private readonly Scene _scene;
    private readonly UsdOrigin _origin;
    private readonly UsdArrival.Sizes _sizes;
    private readonly Dictionary<string, Piece> _byPrim = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _prims = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Look> _looks = new(StringComparer.Ordinal);
    private readonly List<Piece> _newLamps = [];
    private readonly List<string> _unsaid = [];

    /// <param name="whole">The scene as it is without a shot being open.</param>
    /// <param name="origin">What it was at first.</param>
    /// <param name="sizes">The sizes of lamps.</param>
    /// <param name="textOf">What is written about an object, for rules.</param>
    public UsdEdits(Scene whole, UsdOrigin origin, UsdArrival.Sizes sizes, Func<Piece, PieceText>? textOf = null)
    {
        (_scene, _origin, _sizes) = (whole.Lit(textOf), origin, sizes);
        var originals = origin.Pieces.ToDictionary(piece => piece.Prim, StringComparer.Ordinal);
        var fresh = new List<Piece>();
        foreach (var piece in _scene.Pieces)
        {
            if (piece.Prim is { } prim && originals.TryGetValue(prim, out var original) && IsStill(piece, original) && _byPrim.TryAdd(prim, piece))
            {
                _prims[piece.Id] = prim;
            }
            else if (!piece.Hidden)
            {
                (piece.Lamp is null ? fresh : _newLamps).Add(piece);
            }

            if (piece.Lamp is null)
            {
                _looks[piece.Id] = whole.LookOf(piece, textOf);
            }
        }

        // Before a panorama or an image the floor only catches shadows.
        var hasFloor = _scene.Light.Floor && !origin.Light.Floor && _scene.Light.Behind is Backdrop.Color or Backdrop.Sky;
        NewObjects = whole with
        {
            Pieces = fresh,
            OpenShot = null,

            // The colors behind a floor that is shown.
            Light = whole.Light with { Floor = hasFloor, Behind = Backdrop.Color, BackdropPicture = null },
        };
        HasNewObjects = fresh.Count > 0 || hasFloor;
        Count();
        Say(whole, textOf);
    }

    /// <summary>What the file doesn't have, as a scene of its own, to be written beside the layer.</summary>
    public Scene NewObjects { get; }

    public bool HasNewObjects { get; }

    /// <summary>The objects of the file that have a material made of nodes now, with their looks.</summary>
    public IEnumerable<(Piece Piece, Look Look)> Materials => _byPrim.Values.Where(piece => piece.Lamp is null && _looks[piece.Id].Material is not null).Select(piece => (piece, _looks[piece.Id]));

    /// <summary>The images that changed lamps shine with.</summary>
    public IEnumerable<PictureName> Pictures => _newLamps.Select(piece => piece.Lamp!)
        .Concat(_byPrim.Where(pair => pair.Value.Lamp is { } lamp && lamp.Picture != Original(pair.Key).Lamp!.Picture).Select(pair => pair.Value.Lamp!))
        .Where(lamp => lamp.Kind == LampKind.Panel).Select(lamp => lamp.Picture).OfType<PictureName>().Distinct();

    /// <summary>Whether the light from all around has another picture than in the file, or is new.</summary>
    public bool NeedsAround => IsDomeNew || (_origin.Dome is not null && !AroundOf(_scene.Light).Equals(AroundOf(_origin.Light)) && _scene.Light.Surroundings > 0);

    /// <summary>What was changed, in a few words each, or nothing.</summary>
    public IReadOnlyList<string> Summary { get; private set; } = [];

    /// <summary>What was changed that USD has no words for, or that isn't in the scene itself.</summary>
    public IReadOnlyList<string> Unsaid => _unsaid;

    private static Matrix4x4 Around(float degrees) => Matrix4x4.CreateRotationY(degrees * MathF.PI / 180);

    /// <summary>What a camera is placed as: it looks along its own -Z axis.</summary>
    internal static Matrix4x4 PlaceOf(Viewpoint view)
    {
        const float PerDegree = MathF.PI / 180;
        var (turn, tilt) = (view.Turn * PerDegree, view.Tilt * PerDegree);
        var away = new Vector3(MathF.Sin(turn) * MathF.Cos(tilt), MathF.Sin(tilt), MathF.Cos(turn) * MathF.Cos(tilt));
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, away));
        var up = Vector3.Cross(away, right);
        var at = Places.Vector(view.Target) + (away * view.Distance);
        return new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, away.X, away.Y, away.Z, 0, at.X, at.Y, at.Z, 1);
    }

    /// <summary>Where the main light shines from.</summary>
    internal static Matrix4x4 SunPlace(Lighting light) => Places.TurnOf(new Triple(-Math.Max(1, light.SunHeight), light.SunTurn, 0));

    /// <summary>The color of the main light, in linear light.</summary>
    internal static Vector3 SunColor(Lighting light)
    {
        var (r, g, b) = Kelvin.ToRgb(light.Warmth);
        var (whiteR, whiteG, whiteB) = Kelvin.ToRgb(6000);
        return Places.Linear(new Vector3(r / whiteR, g / whiteG, b / whiteB)) * Places.Linear(light.SunColor ?? LightGain.White);
    }

    /// <summary>The description for the helper.</summary>
    /// <param name="folders">Where the layer may go; the first that can be written to is taken.</param>
    /// <param name="fresh">The files of what is new.</param>
    public string Write(IReadOnlyList<string> folders, UsdFresh fresh)
    {
        var objects = new JsonArray();
        var lights = new JsonArray();
        foreach (var original in _origin.Pieces)
        {
            var entry = new JsonObject { ["path"] = original.Prim };
            if (!_byPrim.TryGetValue(original.Prim, out var piece))
            {
                entry["gone"] = true;
            }
            else
            {
                Describe(entry, piece, original);
                if (piece.Lamp is { } lamp && LightOf(lamp, piece.Placement, original, fresh) is { Count: > 0 } light)
                {
                    entry["light"] = light;
                }
                else if (piece.Lamp is null)
                {
                    var look = LookOf(_looks[piece.Id]);
                    if (fresh.Materials.GetValueOrDefault(piece.Id) is { } material)
                    {
                        var isPlaced = Matrix4x4.Invert(Places.Of(piece.Placement, original.Low, original.High), out var back);
                        look["material"] = new JsonObject
                        {
                            ["file"] = material.File,
                            ["path"] = material.Path,
                            ["own"] = material.HasOwn,

                            // From where a point is in the scene to where it is for nodes.
                            ["home"] = Rows((isPlaced ? back : Matrix4x4.Identity) * Places.Home(original.Low, original.High)),
                        };
                    }

                    if (look.Count > 0)
                    {
                        entry["look"] = look;
                    }
                }
            }

            (original.Lamp is null ? objects : lights).Add(entry);
        }

        var newLights = new JsonArray();
        foreach (var piece in _newLamps)
        {
            newLights.Add(NewLamp(piece, fresh));
        }

        Main(lights, newLights, fresh);
        Dome(lights, newLights, fresh);
        var (cameras, newCameras) = Cameras();
        return new JsonObject
        {
            ["version"] = UsdHelper.Version,
            ["source"] = _origin.File,
            ["scene"] = _scene.Id,
            ["folders"] = new JsonArray(folders.Select(folder => (JsonNode)folder).ToArray()),
            ["files"] = fresh.Folder,
            ["objects"] = objects,
            ["lights"] = lights,
            ["cameras"] = cameras,
            ["new"] = new JsonObject { ["objects"] = fresh.Objects, ["lights"] = newLights, ["cameras"] = newCameras },
        }.ToJsonString();
    }

    /// <summary>Whether a piece can still be said as a change of what it was: another model or another kind of lamp is something new.</summary>
    private static bool IsStill(Piece piece, UsdOriginal original) => original.Lamp is { } lamp
        ? piece.Lamp is { } now && KindOf(now.Kind) == KindOf(lamp.Kind)
        : piece.Kind == PieceKind.Shape && piece.Picture == original.Picture;

    private static string KindOf(LampKind kind) => kind switch
    {
        LampKind.Panel => UsdLamp.Rectangle,
        LampKind.Disc => UsdLamp.Disc,
        LampKind.Tube => UsdLamp.Tube,
        _ => UsdLamp.Ball,
    };

    private static JsonArray Rows(Matrix4x4 matrix) => new(Places.Rows(matrix).Select(number => (JsonNode)number).ToArray());

    private static JsonArray Color(Vector3 color) => [color.X, color.Y, color.Z];

    private UsdOriginal Original(string prim) => _origin.Pieces.First(piece => piece.Prim == prim);

    private static void Describe(JsonObject entry, Piece piece, UsdOriginal original)
    {
        if (piece.Placement != original.Placement)
        {
            entry["from"] = Rows(Places.Of(original.Placement, original.Low, original.High));
            entry["to"] = Rows(Places.Of(piece.Placement, original.Low, original.High));
        }

        if (piece.Hidden != original.Hidden)
        {
            entry["hidden"] = piece.Hidden;
        }

        if (piece.Name != original.Name)
        {
            entry["name"] = piece.Name;
        }
    }

    private static JsonObject LookOf(Look look)
    {
        var result = new JsonObject();
        if (look.Paint is { } paint && look.Cover is null or > 0)
        {
            result["paint"] = Color(Places.Linear(paint));
            result["cover"] = look.Cover ?? 1;
        }

        Add("gloss", look.Gloss);
        Add("metal", look.Metal);
        Add("varnish", look.Varnish);
        Add("glow", look.Glow);
        return result;

        void Add(string name, float? value)
        {
            if (value is not (null or 0))
            {
                result[name] = value;
            }
        }
    }

    private JsonObject LightOf(Lamp lamp, Placement placement, UsdOriginal original, UsdFresh fresh)
    {
        var before = original.Lamp!;
        var result = new JsonObject();
        var isLinkOther = IsOther(lamp.Link, before.Link);
        if (!isLinkOther && (lamp with { Reach = before.Reach }) == before && placement.Size == original.Placement.Size && placement.Stretch == original.Placement.Stretch)
        {
            return result;
        }

        result["strength"] = lamp.Strength;
        if (lamp.Color != before.Color)
        {
            result["color"] = Color(Places.Linear(lamp.Color));
        }

        if (lamp.Kind != before.Kind || (lamp.Kind == LampKind.Spot && (lamp.Cone, lamp.Edge) != (before.Cone, before.Edge)))
        {
            result["cone"] = lamp.Kind == LampKind.Spot ? lamp.Cone : null;
            result["edge"] = lamp.Edge;
        }

        Shares(result, (lamp.Diffuse, lamp.Shine, lamp.Shadow), (before.Diffuse, before.Shine, before.Shadow));
        if (isLinkOther)
        {
            result["link"] = LinkOf(lamp.Link, fresh, lamp.Link == before.Link);
        }

        if (lamp.Kind == LampKind.Panel && lamp.Picture != before.Picture)
        {
            result["image"] = lamp.Picture is { } picture ? fresh.Pictures.GetValueOrDefault(picture) : null;
        }

        return result;
    }

    private static void Shares(JsonObject to, (float? Diffuse, float? Shine, float? Shadow) now, (float? Diffuse, float? Shine, float? Shadow) before)
    {
        if (now.Diffuse != before.Diffuse)
        {
            to["diffuse"] = now.Diffuse ?? 1;
        }

        if (now.Shine != before.Shine)
        {
            to["specular"] = now.Shine ?? 1;
        }

        if ((now.Shadow != 0) != (before.Shadow != 0))
        {
            to["shadow"] = now.Shadow != 0;
        }
    }

    /// <summary>A light that falls only on some objects has to say anew on which when there are more of them.</summary>
    private bool IsOther(LightLink now, LightLink before) => now != before || (now.Mode != LinkMode.Everything && HasNewObjects);

    /// <param name="link">What the light falls on.</param>
    /// <param name="fresh">What is new.</param>
    /// <param name="isAsBefore">Whether only what is new is to be told, since the file's own link can name more than what is shown here.</param>
    private JsonObject LinkOf(LightLink link, UsdFresh fresh, bool isAsBefore = false)
    {
        // What joined a group later counts too.
        var named = _scene.Pieces.Where(piece => link.Names.Contains(piece.Id) || (piece.Group is { } group && link.Names.Contains(group))).ToArray();
        var added = named.Select(piece => piece.Id).Concat(link.Names.Where(name => name == LightLink.Floor)).SelectMany(id => fresh.Paths.GetValueOrDefault(id) ?? []).ToHashSet(StringComparer.Ordinal);
        var result = new JsonObject
        {
            ["mode"] = link.Mode switch { LinkMode.Only => "only", LinkMode.Except => "except", _ => Everything },
            ["prims"] = new JsonArray(named.Select(piece => _prims.GetValueOrDefault(piece.Id)).OfType<string>().Select(path => (JsonNode)path).ToArray()),
            ["added"] = new JsonArray(added.Select(path => (JsonNode)path).ToArray()),
            ["shadowsOfAll"] = link.ShadowsOfAll,
        };
        if (isAsBefore)
        {
            result["isAsBefore"] = true;
            result["others"] = new JsonArray(fresh.Paths.Values.SelectMany(paths => paths).Distinct().Where(path => !added.Contains(path)).Select(path => (JsonNode)path).ToArray());
        }

        return result;
    }

    private JsonObject NewLamp(Piece piece, UsdFresh fresh)
    {
        var (lamp, placement) = (piece.Lamp!, piece.Placement);
        var (low, high) = UsdArrival.BoxOf(lamp.Kind, _sizes);
        var box = Places.Vector(high) - Places.Vector(low);
        var size = placement.Size / Math.Max(box.X, Math.Max(box.Y, box.Z));
        var middle = Vector3.Transform(default, Places.Of(placement, low, high));
        var light = new JsonObject { ["kind"] = KindOf(lamp.Kind), ["strength"] = lamp.Strength, ["color"] = Color(Places.Linear(lamp.Color)) };
        if (KindOf(lamp.Kind) == UsdLamp.Ball)
        {
            light["radius"] = _sizes.Lamp / 2 * size;
        }
        else
        {
            light["sides"] = new JsonArray(placement.Stretch.X * size, placement.Stretch.Z * (lamp.Kind == LampKind.Tube ? _sizes.Tube : 1) * size);
        }

        if (lamp.Kind == LampKind.Spot)
        {
            (light["cone"], light["edge"]) = (lamp.Cone, lamp.Edge);
        }

        Shares(light, (lamp.Diffuse, lamp.Shine, lamp.Shadow), default);
        if (lamp.Link.Mode != LinkMode.Everything)
        {
            light["link"] = LinkOf(lamp.Link, fresh);
        }

        if (lamp is { Kind: LampKind.Panel, Picture: { } picture } && fresh.Pictures.TryGetValue(picture, out var file))
        {
            light["image"] = file;
        }

        return new JsonObject { ["name"] = piece.Name, ["place"] = Rows(UsdArrival.Downward * Places.TurnOf(placement.Turn) * Matrix4x4.CreateTranslation(middle)), ["light"] = light };
    }

    // The main light and that from all around

    /// <summary>A file without lights is lit as new scenes are. That is only written when someone worked on it.</summary>
    private bool IsLitAnew => _origin.Sun is null && _origin.Dome is null && _origin.Pieces.All(piece => piece.Lamp is null);

    private bool IsSunNew => _origin.Sun is null && _scene.Light.Sun > 0 && (HasOtherSun || (IsLitAnew && HasOtherDome));

    private bool IsDomeNew => _origin.Dome is null && _scene.Light.Surroundings > 0 && (HasOtherDome || (IsLitAnew && HasOtherSun));

    private bool HasOtherSun => !SunOf(_scene.Light).Equals(SunOf(_origin.Light)) || IsOther(_scene.Light.Link, _origin.Light.Link);

    private bool HasOtherDome => !DomeOf(_scene.Light).Equals(DomeOf(_origin.Light));

    private static object SunOf(Lighting light) => (light.Sun, light.SunTurn, light.SunHeight, light.Warmth, light.SunColor, light.Softness, (light.SunDiffuse, light.SunShine, light.SunShadow, light.Link));

    /// <summary>What picture is around the scene. A sky is drawn by its sun and has its strength in it.</summary>
    private static object AroundOf(Lighting light) => light is { Surround: { } file, Behind: not Backdrop.Sky }
        ? file
        : (light.Behind == Backdrop.Sky, light.Behind == Backdrop.Sky ? SunOf(light) : null, light.Surroundings, light.SurroundColor);

    private static object DomeOf(Lighting light) => (light.Surroundings, light.SurroundTurn, light.SurroundColor, AroundOf(light));

    private void Main(JsonArray lights, JsonArray added, UsdFresh fresh)
    {
        var (now, before) = (_scene.Light, _origin.Light);
        if (_origin.Sun is null)
        {
            if (IsSunNew)
            {
                var light = new JsonObject { ["kind"] = UsdLamp.Sun, ["strength"] = now.Sun, ["color"] = Color(SunColor(now)), ["angle"] = Angle(now) };
                Shares(light, (now.SunDiffuse, now.SunShine, now.SunShadow), default);
                if (now.Link.Mode != LinkMode.Everything)
                {
                    light["link"] = LinkOf(now.Link, fresh);
                }

                added.Add(new JsonObject { ["name"] = "Main light", ["place"] = Rows(SunPlace(now)), ["light"] = light });
            }

            return;
        }

        var entry = new JsonObject { ["path"] = _origin.Sun };
        lights.Add(entry);
        if (!HasOtherSun)
        {
            return;
        }

        if ((now.SunTurn, now.SunHeight) != (before.SunTurn, before.SunHeight))
        {
            (entry["place"], entry["turns"]) = (Rows(SunPlace(now)), true);
        }

        var change = new JsonObject { ["strength"] = now.Sun };
        if (now.Softness != before.Softness)
        {
            change["angle"] = Angle(now);
        }

        if (SunColor(now) != SunColor(before))
        {
            change["color"] = Color(SunColor(now));
        }

        Shares(change, (now.SunDiffuse, now.SunShine, now.SunShadow), (before.SunDiffuse, before.SunShine, before.SunShadow));
        if (IsOther(now.Link, before.Link))
        {
            change["link"] = LinkOf(now.Link, fresh, now.Link == before.Link);
        }

        entry["light"] = change;

        float Angle(Lighting light) => Math.Max(0.5f, 2 * light.Softness * _sizes.Sun);
    }

    private void Dome(JsonArray lights, JsonArray added, UsdFresh fresh)
    {
        var (now, before) = (_scene.Light, _origin.Light);

        // The picture of a sky has its strength and its color in it.
        var isPanorama = now is { Surround: not null, Behind: not Backdrop.Sky };
        var (strength, turn) = isPanorama || now.Surroundings <= 0 ? (now.Surroundings, now.SurroundTurn) : (1, 0);
        var color = Places.Linear(isPanorama ? now.SurroundColor ?? LightGain.White : LightGain.White);
        if (_origin.Dome is null)
        {
            if (IsDomeNew)
            {
                added.Add(new JsonObject
                {
                    ["name"] = "Around",
                    ["place"] = Rows(Around(turn)),
                    ["light"] = new JsonObject { ["kind"] = UsdLamp.Dome, ["strength"] = strength, ["color"] = Color(color), ["image"] = fresh.Around },
                });
            }

            return;
        }

        var entry = new JsonObject { ["path"] = _origin.Dome };
        lights.Add(entry);
        if (!HasOtherDome)
        {
            return;
        }

        if (turn != before.SurroundTurn)
        {
            (entry["from"], entry["to"]) = (Rows(Around(before.SurroundTurn)), Rows(Around(turn)));
        }

        var change = new JsonObject { ["strength"] = strength };
        if (!isPanorama || now.SurroundColor != before.SurroundColor)
        {
            change["color"] = Color(color);
        }

        if (NeedsAround)
        {
            change["image"] = fresh.Around;
        }

        entry["light"] = change;
    }

    // Cameras

    private FrameShape FirstFrame => _origin.Views.Count > 0 ? UsdArrival.Nearest(_origin.Views[0].Aspect) : _scene.FrameShape;

    private (JsonArray Known, JsonArray New) Cameras()
    {
        var known = new JsonArray();
        foreach (var original in _origin.Views)
        {
            var entry = new JsonObject { ["path"] = original.Prim };
            known.Add(entry);
            if (_scene.FindShot(original.Shot) is not { } shot)
            {
                entry["gone"] = true;
                continue;
            }

            var (now, before) = (shot.View, original.View);
            if (PlaceOf(now) != PlaceOf(before))
            {
                entry["place"] = Rows(PlaceOf(now));
            }

            if (now.Lens != before.Lens)
            {
                entry["lens"] = now.Lens;
            }

            if (now.Distance != before.Distance)
            {
                entry["focus"] = now.Distance;
            }

            if (now.Blur != before.Blur)
            {
                entry["stop"] = Stop(now);
            }

            if (_scene.FrameShape != FirstFrame)
            {
                entry["aspect"] = _scene.FrameShape.Aspect;
            }
        }

        var added = NewShots.Select(shot => (JsonNode)new JsonObject
        {
            ["name"] = shot.Name,
            ["place"] = Rows(PlaceOf(shot.View)),
            ["lens"] = shot.View.Lens,
            ["focus"] = shot.View.Distance,
            ["stop"] = Stop(shot.View),
            ["aspect"] = _scene.FrameShape.Aspect,
        });
        return (known, new JsonArray(added.ToArray()));

        static float Stop(Viewpoint view) => view.Blur > 0 ? Math.Clamp(1.4f / view.Blur, 0.95f, 22) : 0;
    }

    private IEnumerable<Shot> NewShots => _scene.Shots.Where(shot => _origin.Views.All(view => view.Shot != shot.Id));

    // For the user

    private void Count()
    {
        var pairs = _origin.Pieces.Select(original => (Original: original, Now: _byPrim.GetValueOrDefault(original.Prim))).ToArray();
        var kept = pairs.Where(pair => pair.Now is not null).Select(pair => (pair.Original, Now: pair.Now!)).ToArray();
        var views = _origin.Views.Select(view => (View: view, Shot: _scene.FindShot(view.Shot))).ToArray();
        var lights = kept.Count(pair => pair.Now.Lamp is { } lamp && LightOf(lamp, pair.Now.Placement, pair.Original, UsdFresh.None).Count > 0)
            + (_origin.Sun is not null && HasOtherSun ? 1 : 0) + (_origin.Dome is not null && HasOtherDome ? 1 : 0);
        (int Count, string One, string Many)[] all =
        [
            (kept.Count(pair => pair.Now.Placement != pair.Original.Placement), "moved", "moved"),
            (kept.Count(pair => pair.Now.Lamp is null && (_looks[pair.Now.Id].Material is not null || LookOf(_looks[pair.Now.Id]).Count > 0)), "with another look", "with another look"),
            (kept.Count(pair => pair.Now.Hidden != pair.Original.Hidden), "hidden or shown", "hidden or shown"),
            (kept.Count(pair => pair.Now.Name != pair.Original.Name), "renamed", "renamed"),
            (pairs.Length - kept.Length, "taken out", "taken out"),
            (NewObjects.Pieces.Count + _newLamps.Count + (NewObjects.Light.Floor ? 1 : 0) + (IsSunNew ? 1 : 0) + (IsDomeNew ? 1 : 0), "new", "new"),
            (lights, "light changed", "lights changed"),
            (views.Count(view => view.Shot is null || view.Shot.View != view.View.View || _scene.FrameShape != FirstFrame) + NewShots.Count(), "camera", "cameras"),
        ];
        Summary = all.Where(item => item.Count > 0).Select(item => $"{item.Count} {(item.Count == 1 ? item.One : item.Many)}").ToArray();
    }

    private void Say(Scene whole, Func<Piece, PieceText>? textOf)
    {
        var lamps = _newLamps.Concat(_byPrim.Values.Where(piece => piece.Lamp is not null)).Select(piece => piece.Lamp!).ToArray();
        Add(!whole.Grade.IsNeutral || whole.SurfaceGrades(textOf).Any(grade => !grade.Colors.IsNeutral), "Color corrections");
        Add(lamps.Any(lamp => (lamp.Falloff ?? Lamp.UsualFalloff) != RealFalloff), "Light that fades otherwise than real light");
        Add(lamps.Any(lamp => lamp.Shadow is > 0 and < 1) || _scene.Light.SunShadow is > 0 and < 1, "Shadows that are only partly dark");
        Add(lamps.Any(lamp => lamp is { Picture: not null, Kind: not LampKind.Panel }), "Images that lamps other than panels shine with");
        Add(whole.Shots.Any(shot => shot.Camera.Count > 0 || shot.Moves.Count > 0), "What moves in shots");
        Add(whole.Shots.Any(shot => shot.Light is not null || shot.Looks is not null || shot.Grade is not null), "The light, looks and colors that single shots have for themselves");
        Add(_byPrim.Any(pair => pair.Value.Lamp is { } lamp && lamp.Reach != Original(pair.Key).Lamp!.Reach), "How far lamps reach");
        Add(_scene.Light.Floor && !_origin.Light.Floor && !NewObjects.Light.Floor, "The floor, which only catches shadows before this backdrop");
        var (now, before) = (whole.Light, _origin.Light);
        Add((now.Exposure, now.Bloom, now.Bounce, now.Behind == Backdrop.Picture) != (before.Exposure, before.Bloom, before.Bounce, false)
            || (now.Behind == Backdrop.Color && (before.Behind != Backdrop.Color || now.BackdropColor != before.BackdropColor)), "The backdrop, exposure and glow of the picture");

        void Add(bool isSo, string words)
        {
            if (isSo)
            {
                _unsaid.Add(words);
            }
        }
    }
}

/// <summary>What came of writing a layer.</summary>
/// <param name="File">Where it is.</param>
/// <param name="Missed">What couldn't be written.</param>
/// <param name="Problems">What OpenUSD's validation found that wasn't in the file before.</param>
/// <param name="Old">How much it found that was.</param>
/// <param name="Checks">With how many checks.</param>
public sealed record UsdSaved(string File, IReadOnlyList<UsdNote> Missed, IReadOnlyList<string> Problems, int Old, int Checks)
{
    /// <exception cref="UsdException">The helper said something else.</exception>
    public static UsdSaved Read(JsonElement said)
    {
        try
        {
            return new UsdSaved(
                said.GetProperty("file").GetString() is { Length: > 0 } file ? file : throw new FormatException(),
                said.GetProperty("missed").EnumerateArray().Select(note => new UsdNote(note.GetProperty("path").GetString() ?? "/", note.GetProperty("words").GetString() ?? string.Empty, "left out")).ToArray(),
                said.GetProperty("problems").EnumerateArray().Select(problem => problem.GetString() ?? string.Empty).ToArray(),
                said.GetProperty("old").GetInt32(),
                said.GetProperty("checks").GetInt32());
        }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new UsdException("The program that writes USD said something that can't be understood.", error);
        }
    }
}
