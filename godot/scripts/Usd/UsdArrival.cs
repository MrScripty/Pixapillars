using System.Numerics;
using Pixapillars.Scenes;

namespace Pixapillars.Usd;

/// <summary>What became of the files of a USD scene in the app: a picture with its 3D model for each shape, and pictures and panoramas by their file names.</summary>
public sealed record UsdAssets(IReadOnlyList<PictureName?> Models, IReadOnlyDictionary<string, PictureName> Pictures, string? Panorama);

/// <summary>Makes a scene of what a USD file has.</summary>
public static class UsdArrival
{
    /// <summary>Real light fades with the square of the distance.</summary>
    private const float RealFalloff = 2;
    private const float LeastLamp = 0.001f;
    private const float Tolerance = 0.02f;

    /// <summary>The sizes that lamps have on the stage before they are placed.</summary>
    /// <param name="Lamp">The width of a bulb.</param>
    /// <param name="Tube">The width of a tube that is one long.</param>
    /// <param name="Sun">What the softness of the main light is a part of, in degrees from its middle to its rim.</param>
    public sealed record Sizes(float Lamp, float Tube, float Sun);

    /// <summary>The box of a lamp before it is placed.</summary>
    public static (Triple Low, Triple High) BoxOf(LampKind kind, Sizes sizes)
    {
        var size = kind switch
        {
            LampKind.Panel or LampKind.Disc => new Vector3(1, 0.01f, 1),
            LampKind.Tube => new Vector3(1, sizes.Tube, sizes.Tube),
            _ => Vector3.One * sizes.Lamp,
        };
        return (Places.Triple(-size / 2), Places.Triple(size / 2));
    }

    /// <summary>Lamps shine down when they aren't turned, and lights in files along their own -Z.</summary>
    internal static readonly Matrix4x4 Downward = Matrix4x4.CreateRotationX(-MathF.PI / 2);

    /// <summary>Puts everything into an empty scene, and says what it came from.</summary>
    public static (Scene Scene, UsdOrigin Origin) Make(Scene empty, string path, UsdFile file, UsdAssets assets, Sizes sizes)
    {
        var notes = file.Missing.ToList();
        var pieces = new List<Piece>();
        var originals = new List<UsdOriginal>();
        foreach (var item in file.Objects.Take(Scene.MostPieces))
        {
            if (assets.Models[item.Model] is not { } picture)
            {
                continue;
            }

            var model = file.Models[item.Model];
            var (low, high) = (Corner(model.Low), Corner(model.High));
            var placement = Places.From(Places.Matrix(item.Place), item.Size, low, high);
            Add(new Piece(Id(), Name(item.Name), PieceKind.Shape, placement) { Picture = picture, Hidden = item.Hidden, Prim = item.Path }, low, high, item.Parts);
        }

        if (file.Objects.Count > Scene.MostPieces)
        {
            notes.Add(new UsdNote("/", $"Only the first {Scene.MostPieces} objects are shown", "gone"));
        }

        var ids = pieces.ToDictionary(piece => piece.Prim!, piece => piece.Id, StringComparer.Ordinal);
        var reach = Math.Clamp(Extent(originals) * 4, 5, 100);
        var suns = file.Lights.Where(light => light is { Kind: UsdLamp.Sun, Hidden: false }).OrderByDescending(light => light.Strength).ToArray();
        var domes = DomesOf(file);
        notes.AddRange(suns.Skip(1).Select(light => new UsdNote(light.Path, "Only one light from far away can be shown, and this is another", "left out")));
        notes.AddRange(domes.Skip(1).Select(light => new UsdNote(light.Path, "Only one light from all around can be shown, and this is another", "left out")));
        notes.AddRange(file.Lights.Where(light => light is { Hidden: true, Kind: UsdLamp.Sun or UsdLamp.Dome }).Select(light => new UsdNote(light.Path, "It is hidden in the file", "left out")));
        foreach (var light in file.Lights.Where(light => light.Kind is not (UsdLamp.Sun or UsdLamp.Dome)))
        {
            if (pieces.Count >= Scene.MostPieces)
            {
                notes.Add(new UsdNote(light.Path, "There are too many objects to show this lamp too", "gone"));
                continue;
            }

            var (lamp, placement) = LampOf(light, sizes, reach, ids, assets);
            var (low, high) = BoxOf(lamp.Kind, sizes);
            Add(new Piece(Id(), Name(light.Name), PieceKind.Lamp, placement) { Lamp = lamp, Hidden = light.Hidden, Prim = light.Path }, low, high, []);
        }

        var lighting = LightOf(file, suns.FirstOrDefault(), domes.FirstOrDefault(), sizes, ids, assets, notes);
        var middle = Middle(originals);
        var first = file.Cameras.FirstOrDefault(camera => ViewOf(camera, middle, []).IsValid);
        var frame = first is null ? empty.FrameShape : Nearest(first.Aspect);
        var shots = new List<Shot>();
        var views = new List<UsdOriginalView>();
        foreach (var camera in file.Cameras.Take(Scene.MostShots))
        {
            var view = ViewOf(camera, middle, notes);
            if (!view.IsValid)
            {
                notes.Add(new UsdNote(camera.Path, "It is too far away to be a shot here", "gone"));
                continue;
            }

            if (MathF.Abs(camera.Aspect - frame.Aspect) > Tolerance)
            {
                notes.Add(new UsdNote(camera.Path, $"Its picture has other proportions; all shots have {frame.Id} here", "approximated"));
            }

            var shot = new Shot(Id(), Name(camera.Name), view);
            shots.Add(shot);
            views.Add(new UsdOriginalView(camera.Path, shot.Id, view, camera.Aspect));
        }

        var scene = empty with
        {
            Pieces = pieces,
            Light = lighting,
            Shots = shots,
            Frame = frame.Id,
            View = shots.Count > 0 ? shots[0].View : Around(originals, middle) is { IsValid: true } all ? all : Viewpoint.Default,
        };
        return (scene, new UsdOrigin
        {
            File = path,
            Up = file.Up == "Z" ? "Z" : "Y",
            Meters = file.Meters,
            Frame = file.Frame,
            Light = lighting,
            Sun = suns.FirstOrDefault()?.Path,
            Dome = domes.FirstOrDefault()?.Path,
            Pieces = originals,
            Views = views,
            Missing = notes,
        });

        void Add(Piece piece, Triple low, Triple high, IReadOnlyList<string> parts)
        {
            if (!piece.IsValid || originals.Any(other => other.Prim == piece.Prim))
            {
                notes.Add(new UsdNote(piece.Prim!, "Its place or its numbers are beyond what can be shown", "gone"));
                return;
            }

            pieces.Add(piece);
            originals.Add(new UsdOriginal(piece.Prim!, piece.Name, piece.Placement, low, high) { Hidden = piece.Hidden, Picture = piece.Picture, Lamp = piece.Lamp, Parts = parts });
        }
    }

    /// <summary>All lights from all around that can be seen. The first is the one that is shown.</summary>
    public static IReadOnlyList<UsdLamp> DomesOf(UsdFile file) => file.Lights.Where(light => light is { Kind: UsdLamp.Dome, Hidden: false })
        .OrderByDescending(light => light.Image is not null).ThenByDescending(light => light.Strength).ToArray();

    private static string Id() => Guid.NewGuid().ToString("N");

    private static string Name(string name) => name.Length switch { 0 => "Unnamed", > 200 => name[..200], _ => name };

    private static Triple Corner(float[] corner) => new(corner[0], corner[1], corner[2]);

    private static (Lamp Lamp, Placement Placement) LampOf(UsdLamp light, Sizes sizes, float reach, Dictionary<string, string> ids, UsdAssets assets)
    {
        var kind = light.Kind switch
        {
            UsdLamp.Rectangle => LampKind.Panel,
            UsdLamp.Disc => LampKind.Disc,
            UsdLamp.Tube => LampKind.Tube,
            _ => light.Cone is null ? LampKind.Bulb : LampKind.Spot,
        };
        var lamp = new Lamp(Places.Hex(new Vector3(light.Color[0], light.Color[1], light.Color[2])), Math.Clamp(light.Strength, 0, Lamp.Brightest), reach)
        {
            Kind = kind,
            Cone = Math.Clamp(light.Cone ?? 45, Lamp.NarrowestCone, Lamp.WidestCone),
            Edge = Math.Clamp(light.Edge, 0, 1),
            Falloff = RealFalloff,
            Diffuse = Lamp.Unless(Math.Clamp(light.Diffuse, 0, Lamp.MostShare), 1),
            Shine = Lamp.Unless(Math.Clamp(light.Specular, 0, Lamp.MostShare), 1),
            Shadow = light.Shadow ? null : 0,
            Link = LinkOf(light.Only, ids),
            Picture = light.Image is { } image && assets.Pictures.TryGetValue(image, out var picture) ? picture : null,
        };

        var (size, stretch) = kind switch
        {
            LampKind.Panel or LampKind.Disc => Math.Max(light.Sides[0], light.Sides[1]) is var most && most > LeastLamp
                ? (most, new Triple(Part(light.Sides[0] / most), 1, Part(light.Sides[1] / most)))
                : (LeastLamp, new Triple(1, 1, 1)),
            LampKind.Tube => Math.Max(light.Sides[0], LeastLamp) is var length && Part(light.Sides[1] / (sizes.Tube * length)) is var wide
                ? (length, new Triple(1, wide, wide))
                : default,
            _ => (Math.Max(light.Radius * 2, LeastLamp), new Triple(1, 1, 1)),
        };
        var place = Places.Matrix(light.Place);
        var (low, high) = BoxOf(kind, sizes);
        var box = Places.Vector(high) - Places.Vector(low);
        var height = box.Y * stretch.Y * size / Math.Max(box.X, Math.Max(box.Y, box.Z));
        Matrix4x4.Invert(Downward, out var upward);
        return (lamp, new Placement(new Triple(place.M41, place.M42 - (height / 2), place.M43), Places.AnglesOf(upward * place), size) { Stretch = stretch });

        static float Part(float value) => Math.Clamp(value, Placement.LeastStretch, Placement.MostStretch);
    }

    private static LightLink LinkOf(IReadOnlyList<string>? only, Dictionary<string, string> ids) => only is null
        ? LightLink.Everything
        : new LightLink { Mode = LinkMode.Only, Names = only.Select(path => ids.GetValueOrDefault(path)).OfType<string>().ToArray() };

    private static Lighting LightOf(UsdFile file, UsdLamp? sun, UsdLamp? dome, Sizes sizes, Dictionary<string, string> ids, UsdAssets assets, List<UsdNote> notes)
    {
        // The floor of the app would hide what the scene has there.
        var light = Presets.Start with { Floor = false };
        if (file.Lights.Count == 0)
        {
            notes.Add(new UsdNote("/", "It has no lights, so it is lit as a new scene is", "approximated"));
            return light;
        }

        light = light with { Sun = 0, Surroundings = 0 };
        if (sun is not null)
        {
            var place = Places.Matrix(sun.Place);
            var (x, y, z) = (place.M31, place.M32, place.M33);
            var height = MathF.Asin(Math.Clamp(y, -1, 1)) * 180 / MathF.PI;
            if (height < 1)
            {
                notes.Add(new UsdNote(sun.Path, "It shines from below, which the main light can't do here", "approximated"));
            }

            light = light with
            {
                Sun = Math.Clamp(sun.Strength, 0, Lamp.Brightest),
                SunTurn = MathF.Abs(x) + MathF.Abs(z) > 1e-5f ? MathF.Atan2(x, z) * 180 / MathF.PI : 0,
                SunHeight = Math.Clamp(height, 1, 90),

                // The warmth that is white, so that its color is what the file says.
                Warmth = 6000,
                SunColor = Places.Hex(new Vector3(sun.Color[0], sun.Color[1], sun.Color[2])) is var color && color != LightGain.White ? color : null,
                Softness = Math.Clamp(sun.Angle / 2 / sizes.Sun, 0, 1),
                SunDiffuse = Lamp.Unless(Math.Clamp(sun.Diffuse, 0, Lamp.MostShare), 1),
                SunShine = Lamp.Unless(Math.Clamp(sun.Specular, 0, Lamp.MostShare), 1),
                SunShadow = sun.Shadow ? null : 0,
                Link = LinkOf(sun.Only, ids),
            };
        }

        if (dome is not null && assets.Panorama is { } panorama)
        {
            // Its turn is where its own Z axis goes.
            var place = Places.Matrix(dome.Place);
            var isUpright = MathF.Abs(place.M22) > 0.5f;
            light = light with
            {
                Surroundings = Math.Clamp(dome.Strength, 0, Lamp.Brightest),
                Surround = panorama,
                SurroundTurn = isUpright ? MathF.Atan2(place.M31, place.M33) * 180 / MathF.PI : 0,
                SurroundColor = Places.Hex(new Vector3(dome.Color[0], dome.Color[1], dome.Color[2])) is var color && color != LightGain.White ? color : null,
                Behind = dome.Image is null ? Backdrop.Color : Backdrop.Surround,
            };
        }

        return light;
    }

    internal static FrameShape Nearest(float aspect) => FrameShape.All.MinBy(shape => MathF.Abs(MathF.Log(shape.Aspect / Math.Clamp(aspect, 0.01f, 100))))!;

    private static Viewpoint ViewOf(UsdView camera, Vector3 middle, List<UsdNote> notes)
    {
        var place = Places.Matrix(camera.Place);
        var at = new Vector3(place.M41, place.M42, place.M43);
        var away = Vector3.Normalize(new Vector3(place.M31, place.M32, place.M33));

        // It turns around what is in focus, or else around what is nearest to the middle of everything.
        var distance = camera is { Stop: > 0, Focus: > 0.05f } ? camera.Focus : Vector3.Dot(at - middle, away) is var before && before > 0.1f ? before : Math.Max(1, camera.Focus);
        distance = Math.Clamp(distance, 0.05f, 2000);
        var tilt = MathF.Asin(Math.Clamp(away.Y, -1, 1)) * 180 / MathF.PI;
        if (camera.Lens is < Viewpoint.ShortestLens or > Viewpoint.LongestLens)
        {
            notes.Add(new UsdNote(camera.Path, $"Its lens of {camera.Lens:0} mm is beyond what the camera has here", "approximated"));
        }

        return new Viewpoint(
            Places.Triple(at - (away * distance)),
            MathF.Atan2(away.X, away.Z) * 180 / MathF.PI,
            Math.Clamp(tilt, -89, 89),
            distance,
            Math.Clamp(camera.Lens, Viewpoint.ShortestLens, Viewpoint.LongestLens))
        {
            // As it is written when a scene is exported.
            Blur = camera.Stop > 0 ? Math.Clamp(1.4f / camera.Stop, 0, 1) : 0,
        };
    }

    private static IEnumerable<Vector3> Corners(UsdOriginal piece)
    {
        var place = Places.Of(piece.Placement, piece.Low, piece.High);
        for (var corner = 0; corner < 8; corner++)
        {
            yield return Vector3.Transform(
                new Vector3((corner & 1) == 0 ? piece.Low.X : piece.High.X, (corner & 2) == 0 ? piece.Low.Y : piece.High.Y, (corner & 4) == 0 ? piece.Low.Z : piece.High.Z), place);
        }
    }

    private static (Vector3 Low, Vector3 High) Box(IReadOnlyList<UsdOriginal> pieces)
    {
        var corners = pieces.Where(piece => piece.Lamp is null && !piece.Hidden).SelectMany(Corners).ToArray();
        return corners.Length == 0 ? (-Vector3.One, Vector3.One) : (corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
    }

    private static Vector3 Middle(IReadOnlyList<UsdOriginal> pieces) => Box(pieces) is var (low, high) ? (low + high) / 2 : default;

    private static float Extent(IReadOnlyList<UsdOriginal> pieces) => Box(pieces) is var (low, high) ? (high - low).Length() : 0;

    /// <summary>A view of everything.</summary>
    private static Viewpoint Around(IReadOnlyList<UsdOriginal> pieces, Vector3 middle)
    {
        var usual = Viewpoint.Default;
        var distance = Extent(pieces) / 2 / MathF.Sin(usual.FieldOfView / 2 * MathF.PI / 180) * 0.9f;
        return usual with { Target = Places.Triple(middle), Distance = Math.Clamp(distance, 0.05f, 2000) };
    }
}
