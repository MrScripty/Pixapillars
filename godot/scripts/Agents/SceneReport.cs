using System.Text.Json.Nodes;
using Pixapillars.Grading;
using Pixapillars.Scenes;
using Pixapillars.Shading;

namespace Pixapillars.Agents;

/// <summary>Describes a scene as a shot has it, with the same names and units that <see cref="SceneOrders"/> takes.</summary>
public static class SceneReport
{
    /// <param name="scene">With all its shots.</param>
    /// <param name="shot">The shot.</param>
    /// <param name="frame">The frame to describe.</param>
    /// <param name="assetOf">What identifies the asset an object shows.</param>
    /// <param name="groupName">What a group is called.</param>
    public static JsonObject Of(Scene scene, Shot shot, int frame, Func<PictureName, string?> assetOf, Func<string, string?> groupName)
    {
        var seen = scene.In(shot, frame);
        return new JsonObject
        {
            ["frame"] = frame,
            ["frames"] = shot.Length,
            ["framesPerSecond"] = scene.FrameRate,
            ["proportions"] = scene.Frame,
            ["shows"] = shot.Shows switch
            {
                ShotContent.Picture => "a still picture, not the scene",
                ShotContent.Clip => "a video, not the scene",
                ShotContent.Paper => "a drawing, not the scene",
                _ => "the scene",
            },
            ["own"] = new JsonObject { ["light"] = shot.Light is not null, ["looks"] = shot.Looks is not null, ["color"] = shot.Grade is not null },
            ["camera"] = Camera(seen.View, shot.Camera),
            ["light"] = Light(seen.Light),
            ["color"] = Color(seen.Grade),
            ["lookOfEverything"] = Look(seen.Look),
            ["groups"] = new JsonArray(seen.Pieces.Select(piece => piece.Group).OfType<string>().Distinct().Select(group => (JsonNode)new JsonObject
            {
                ["id"] = group,
                ["name"] = groupName(group),
                ["look"] = Look(seen.GroupLooks.GetValueOrDefault(group) ?? Scenes.Look.Unset),
            }).ToArray()),
            ["rules"] = new JsonArray(seen.Rules.Where(rule => !rule.IsOff).Select(rule => (JsonNode)Rule(rule)).ToArray()),
            ["objects"] = new JsonArray(seen.Pieces.Where(piece => piece.Lamp is null).Select(piece => (JsonNode)Object(piece, shot, assetOf)).ToArray()),
            ["lamps"] = new JsonArray(seen.Pieces.Where(piece => piece.Lamp is not null).Select(piece => (JsonNode)Lamp(piece, shot, assetOf)).ToArray()),
        };
    }

    /// <summary>With as many digits as are of use.</summary>
    public static JsonNode Number(double value) => JsonValue.Create(Math.Round(value, 4));

    /// <summary>What is reported about lamps is what is set on them; what rules do to them comes on top.</summary>
    private static JsonObject Rule(LookRule rule)
    {
        var json = new JsonObject
        {
            ["conditions"] = new JsonArray(rule.Tests.Where(test => !test.IsEmpty).Select(test => (JsonNode)new JsonObject { ["in"] = $"{test.Where}".ToLowerInvariant(), ["not"] = test.IsNot, ["words"] = test.Words }).ToArray()),
            ["needs"] = rule.TakesAny == true ? "any" : "all",
        };
        if (rule.Light is not { } light)
        {
            json["look"] = Look(rule.Look);
            return json;
        }

        var change = new JsonObject();
        Set(change, "timesAsBright", light.TurnsOff == true ? 0 : light.Brightness);
        Set(change, "colorFilter", light.Color);
        Set(change, "diffuse", light.Diffuse);
        Set(change, "shine", light.Shine);
        Set(change, "shadow", light.Shadow);
        Set(change, "falloff", light.Falloff);
        json["changesLights"] = change;
        return json;
    }

    private static JsonObject Object(Piece piece, Shot shot, Func<PictureName, string?> assetOf)
    {
        var json = Placed(piece, shot);
        json["kind"] = piece.Kind == PieceKind.Shape ? "3D model" : "image";
        Set(json, "asset", piece.Picture is { } picture ? assetOf(picture) : null);
        Set(json, "group", piece.Group);
        json["look"] = Look(piece.Look);
        return json;
    }

    /// <summary>What isn't said is 1.</summary>
    private static void Share(JsonObject json, float? diffuse, float? shine, float? shadow)
    {
        foreach (var (name, share) in new[] { ("diffuse", diffuse), ("shine", shine), ("shadow", shadow) })
        {
            if (share is { } value)
            {
                json[name] = Number(value);
            }
        }
    }

    private static JsonObject Lamp(Piece piece, Shot shot, Func<PictureName, string?> assetOf)
    {
        var (json, lamp) = (Placed(piece, shot), piece.Lamp!);
        json["kind"] = $"{lamp.Kind}".ToLowerInvariant();
        json["color"] = lamp.Color;
        json["strength"] = Number(lamp.Strength);
        json["reach"] = Number(lamp.Reach);
        json["falloff"] = Number(lamp.Falloff ?? Scenes.Lamp.UsualFalloff);
        Share(json, lamp.Diffuse, lamp.Shine, lamp.Shadow);
        Set(json, "image", lamp.Picture is { } picture ? assetOf(picture) : null);
        if (lamp.Kind == LampKind.Spot)
        {
            (json["cone"], json["edge"]) = (Number(lamp.Cone), Number(lamp.Edge));
        }

        if (lamp.Link.Mode != LinkMode.Everything)
        {
            json["lights"] = $"{(lamp.Link.Mode == LinkMode.Only ? "only" : "all but")} {string.Join(", ", lamp.Link.Names)}";
        }

        return json;
    }

    private static JsonObject Placed(Piece piece, Shot shot)
    {
        var json = new JsonObject
        {
            ["id"] = piece.Id,
            ["name"] = piece.Name,
            ["position"] = Three(Axes.Shown(piece.Placement.Position)),
            ["turn"] = Three(Axes.Shown(piece.Placement.Turn)),
            ["size"] = Number(piece.Placement.Size),
        };
        if (piece.Placement.Stretch != new Triple(1, 1, 1))
        {
            json["stretch"] = Three(Axes.Factors(piece.Placement.Stretch));
        }

        if (piece.Hidden)
        {
            json["hidden"] = true;
        }

        if (shot.Moves.GetValueOrDefault(piece.Id) is { Count: > 0 } keys)
        {
            json["keysAtFrames"] = Frames(keys);
        }

        return json;
    }

    private static JsonObject Camera(Viewpoint view, IReadOnlyList<CameraKey> keys)
    {
        var json = new JsonObject
        {
            ["target"] = Three(Axes.Shown(view.Target)),
            ["turn"] = Number(view.Turn),
            ["tilt"] = Number(view.Tilt),
            ["distance"] = Number(view.Distance),
            ["lens"] = Number(view.Lens),
            ["blur"] = Number(view.Blur),
        };
        if (keys.Count > 0)
        {
            json["keysAtFrames"] = Frames(keys);
        }

        return json;
    }

    private static JsonObject Light(Lighting light)
    {
        var json = new JsonObject
        {
            ["sun"] = Number(light.Sun),
            ["sunTurn"] = Number(light.SunTurn),
            ["sunHeight"] = Number(light.SunHeight),
            ["warmth"] = Number(light.Warmth),
            ["softness"] = Number(light.Softness),
            ["fill"] = Number(light.Surroundings),
            ["bounce"] = Number(light.Bounce),
            ["exposure"] = Number(light.Exposure),
            ["bloom"] = Number(light.Bloom),
            ["floor"] = light.Floor,
            ["floorColor"] = light.FloorColor,
            ["floorShine"] = Number(light.FloorShine),
        };
        Share(json, light.SunDiffuse, light.SunShine, light.SunShadow);
        Set(json, "sunColor", light.SunColor);
        Set(json, "fillColor", light.SurroundColor);
        if (light.Behind == Backdrop.Color)
        {
            json["backdrop"] = light.BackdropColor;
        }
        else
        {
            json["behind"] = $"{light.Behind}".ToLowerInvariant();
        }

        return json;
    }

    private static JsonObject Look(Look look)
    {
        var json = new JsonObject();
        Set(json, "material", look.Material is { } material ? (material.Id == ReadyMade.AsInFile.Id ? SceneOrders.OwnMaterial : material.Name) : null);
        Set(json, "paint", look.Paint);
        Set(json, "cover", look.Cover);
        Set(json, "gloss", look.Gloss);
        Set(json, "metal", look.Metal);
        Set(json, "varnish", look.Varnish);
        Set(json, "glow", look.Glow);
        if (look.Grade is { } grade)
        {
            json["color"] = Color(grade);
        }

        return json;
    }

    /// <summary>Only what isn't neutral.</summary>
    private static JsonObject Color(Grade grade)
    {
        var json = new JsonObject();
        foreach (var (name, value, neutral) in new[]
        {
            ("temperature", grade.Temperature, 0f), ("tint", grade.Tint, 0), ("contrast", grade.Contrast, 1), ("saturation", grade.Saturation, 1),
            ("hue", grade.Hue, 0), ("shadows", grade.Shadows, 0), ("highlights", grade.Highlights, 0),
        })
        {
            if (value != neutral)
            {
                json[name] = Number(value);
            }
        }

        return json;
    }

    private static JsonArray Three(Triple value) => new(Number(value.X), Number(value.Y), Number(value.Z));

    private static JsonArray Frames(IEnumerable<IKey> keys) => new(keys.Select(key => (JsonNode)key.Frame).ToArray());

    private static void Set(JsonObject json, string name, string? value)
    {
        if (value is not null)
        {
            json[name] = value;
        }
    }

    private static void Set(JsonObject json, string name, float? value)
    {
        if (value is { } number)
        {
            json[name] = Number(number);
        }
    }
}
