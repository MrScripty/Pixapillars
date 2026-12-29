using System.Globalization;
using System.Numerics;
using System.Text;
using Pixapillars.Shading;

namespace Pixapillars.Scenes;

/// <summary>
/// Writes scenes and 3D models as Universal Scene Description, in its text
/// form, for programs such as Blender, Houdini and Katana. Lengths are in
/// meters and Y points up.
/// </summary>
public static class UsdWriter
{
    /// <summary>Smaller differences only come from calculating.</summary>
    private const float Nothing = 1e-5f;

    /// <summary>The prim that a file of a 3D model consists of.</summary>
    private const string Model = "Model";
    private const float FloorEdge = 40;

    /// <summary>As the shaders of the app have it: smoother than this, a sun is a blinding dot.</summary>
    private const float Smoothest = 0.14f;

    public static void WriteModel(TextWriter to, IReadOnlyList<UsdMesh> meshes)
    {
        Head(to, Model);
        to.Write($"def Xform \"{Model}\" (\n    kind = \"component\"\n)\n{{\n");
        foreach (var mesh in meshes)
        {
            WriteMesh(to, mesh, "    ");
        }

        to.Write("}\n");
    }

    /// <summary>Writes a scene, and returns where each of its objects is, by its identifier or its group's, seen from the prim that has everything.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> WriteScene(TextWriter to, UsdStage stage)
    {
        var names = new Names();
        var root = names.For(stage.Name);
        Head(to, root);
        to.Write($"def Xform \"{root}\" (\n    displayName = {Quote(stage.Name)}\n    kind = \"assembly\"\n)\n{{\n");

        // The paths come first: lights refer to objects, and objects to materials.
        var inObjects = new Names();
        var paths = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var prims = stage.Objects.Select(item => inObjects.For(item.Name)).ToArray();
        var floor = stage.Floor is null ? null : inObjects.For("Floor");
        for (var index = 0; index < prims.Length; index++)
        {
            var path = $"/{root}/Objects/{prims[index]}";
            Remember(stage.Objects[index].Id, path);
            if (stage.Objects[index].Group is { } group)
            {
                Remember(group, path);
            }
        }

        if (floor is not null)
        {
            Remember(LightLink.Floor, $"/{root}/Objects/{floor}");
        }

        var materials = new Dictionary<(UsdSurface, Look, UsdNodes?), string>();
        var inMaterials = new Names();
        to.Write("    def Scope \"Objects\"\n    {\n");
        for (var index = 0; index < prims.Length; index++)
        {
            var item = stage.Objects[index];
            to.Write($"        def Xform \"{prims[index]}\" (\n            displayName = {Quote(item.Name)}\n            prepend references = {Asset(item.File)}\n        )\n        {{\n");
            WritePlace(to, item.Place, "            ");
            foreach (var (mesh, surface) in item.Surfaces)
            {
                // The color correction of a look can't be written, so looks that differ only there share a material.
                var key = (surface, item.Look with { Grade = null }, item.Nodes.GetValueOrDefault(mesh));
                if (!materials.TryGetValue(key, out var material))
                {
                    materials[key] = material = inMaterials.For($"{item.Name} {mesh}");
                }

                to.Write($"            over \"{mesh}\" (\n                prepend apiSchemas = [\"MaterialBindingAPI\"]\n            )\n            {{\n                rel material:binding = </{root}/Materials/{material}>\n            }}\n");
            }

            to.Write("        }\n");
        }

        if (floor is not null)
        {
            const float Half = FloorEdge / 2;
            var key = (new UsdSurface { Tint = stage.Floor!.Value, Roughness = 0.9f }, Look.Unset, (UsdNodes?)null);
            materials[key] = inMaterials.For("Floor");
            WriteMesh(
                to,
                new UsdMesh(floor, [new(-Half, 0, -Half), new(Half, 0, -Half), new(Half, 0, Half), new(-Half, 0, Half)], [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY], [], [0, 1, 2, 0, 2, 3]),
                "        ",
                $"</{root}/Materials/{materials[key]}>");
        }

        to.Write("    }\n    def Scope \"Materials\"\n    {\n");
        foreach (var ((surface, look, nodes), name) in materials)
        {
            WriteMaterial(to, $"/{root}/Materials/{name}", name, surface, look, nodes);
        }

        to.Write("    }\n    def Scope \"Lights\"\n    {\n");
        var inLights = new Names();
        foreach (var light in stage.Lights)
        {
            WriteLight(to, inLights.For(light.Name), light, paths);
        }

        if (stage.Dome is { } dome)
        {
            to.Write($"        def DomeLight \"{inLights.For("Around")}\"\n        {{\n            asset inputs:texture:file = {Asset(dome.File)}\n            token inputs:texture:format = \"latlong\"\n");
            if (dome.Color != Vector3.One)
            {
                to.Write($"            color3f inputs:color = {Text(dome.Color)}\n");
            }

            to.Write($"            float inputs:intensity = {Number(dome.Strength)}\n            float xformOp:rotateY = {Number(dome.Turn)}\n            uniform token[] xformOpOrder = [\"xformOp:rotateY\"]\n        }}\n");
        }

        to.Write("    }\n    def Scope \"Cameras\"\n    {\n");
        var inCameras = new Names();
        foreach (var camera in stage.Cameras)
        {
            WriteCamera(to, inCameras.For(camera.Name), camera, stage.Aspect);
        }

        to.Write("    }\n}\n");
        return paths.ToDictionary(pair => pair.Key, IReadOnlyList<string> (pair) => pair.Value.Select(path => path[(root.Length + 2)..]).ToArray(), StringComparer.Ordinal);

        void Remember(string id, string path)
        {
            if (!paths.TryGetValue(id, out var list))
            {
                paths[id] = list = [];
            }

            list.Add(path);
        }
    }

    /// <summary>
    /// Writes materials made of nodes for objects of another file. What depends on the object is put in there. Returns for each its
    /// path, and whether it builds on what the object has of its own.
    /// </summary>
    public static IReadOnlyList<(string Path, bool HasOwn)> WriteMaterials(TextWriter to, IReadOnlyList<(UsdSurface Mean, Look Look, ShaderNetwork Network)> materials)
    {
        const string Root = "Pixapillars";
        Head(to, Root);
        to.Write($"def Scope \"{Root}\"\n{{\n    def Scope \"Materials\"\n    {{\n");
        var names = new Names();
        var made = new List<(string, bool)>();
        foreach (var (mean, look, network) in materials)
        {
            var name = names.For(network.Name);
            WriteMaterial(to, $"/{Root}/Materials/{name}", name, mean, look, new UsdNodes(network, null, Matrix4x4.Identity));
            made.Add(($"/{Root}/Materials/{name}", FileGraphs.Of(network, new FileObject { IsOwnLater = true }).Nodes.Any(node => node.Own is not (null or "normal"))));
        }

        to.Write("    }\n}\n");
        return made;
    }

    /// <summary>A name that USD accepts: Latin letters, digits and underscores, not starting with a digit.</summary>
    public static string Identifier(string name)
    {
        var letters = string.Concat(name.Normalize(NormalizationForm.FormD)
            .Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
            .Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '_')).Trim('_');
        return letters.Length == 0 ? "Unnamed" : char.IsAsciiDigit(letters[0]) ? $"_{letters}" : letters;
    }

    private static void Head(TextWriter to, string root) => to.Write(
        $"#usda 1.0\n(\n    defaultPrim = \"{root}\"\n    doc = \"Written by Pixapillars\"\n    metersPerUnit = 1\n    upAxis = \"Y\"\n)\n\n");

    private static void WriteMesh(TextWriter to, UsdMesh mesh, string indent, string? material = null)
    {
        to.Write($"{indent}def Mesh \"{mesh.Name}\"");
        if (material is not null)
        {
            to.Write($" (\n{indent}    prepend apiSchemas = [\"MaterialBindingAPI\"]\n{indent})");
        }

        to.Write($"\n{indent}{{\n{indent}    uniform bool doubleSided = 1\n{indent}    uniform token subdivisionScheme = \"none\"\n");
        var (low, high) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var point in mesh.Points)
        {
            (low, high) = (Vector3.Min(low, point), Vector3.Max(high, point));
        }

        List(to, $"{indent}    float3[] extent = [", [low, high], Text);
        List(to, $"{indent}    int[] faceVertexCounts = [", Enumerable.Repeat(3, mesh.Corners.Length / 3), count => count.ToString(CultureInfo.InvariantCulture));

        // Seen from outside, triangles go around the other way in USD.
        List(to, $"{indent}    int[] faceVertexIndices = [", Enumerable.Range(0, mesh.Corners.Length).Select(at => mesh.Corners[at % 3 == 0 ? at : at % 3 == 1 ? at + 1 : at - 1]), corner => corner.ToString(CultureInfo.InvariantCulture));
        List(to, $"{indent}    point3f[] points = [", mesh.Points, Text);
        if (mesh.Normals.Length == mesh.Points.Length)
        {
            List(to, $"{indent}    normal3f[] normals = [", mesh.Normals, Text, " (\n        interpolation = \"vertex\"\n    )");
        }

        if (mesh.Places.Length == mesh.Points.Length)
        {
            List(to, $"{indent}    texCoord2f[] primvars:st = [", mesh.Places, place => $"({Number(place.X)}, {Number(1 - place.Y)})", " (\n        interpolation = \"vertex\"\n    )");
        }

        if (mesh.Colors.Length == mesh.Points.Length)
        {
            List(to, $"{indent}    color3f[] primvars:displayColor = [", mesh.Colors, Text, " (\n        interpolation = \"vertex\"\n    )");
        }

        if (material is not null)
        {
            to.Write($"{indent}    rel material:binding = {material}\n");
        }

        to.Write($"{indent}}}\n");
    }

    private static bool IsOne(Vector3 scale) => Vector3.Abs(scale - Vector3.One) is var off && Math.Max(off.X, Math.Max(off.Y, off.Z)) <= Nothing;

    private static void WriteMaterial(TextWriter to, string path, string name, UsdSurface surface, Look look, UsdNodes? nodes = null)
    {
        var graph = nodes is null ? null : FileGraphs.Of(nodes.Network, new FileObject { Own = nodes.Own, IsOwnLater = nodes.Own is null, IsMeasured = true, IsTurned = nodes.Own is null, Look = look });
        var cover = look.Paint is null ? 0 : look.Cover ?? 1;
        var paint = look.Paint is null ? Vector3.Zero : Places.Linear(look.Paint) * cover;
        var tint = surface.Tint * (1 - cover);
        var glow = look.Glow ?? 0;
        var (gloss, metal) = (look.Gloss ?? 0, look.Metal ?? 0);
        const string Inside = "                ";
        to.Write($"        def Material \"{name}\"{(graph is null ? string.Empty : UsdShadeWriter.Schema("        "))}\n        {{\n            token outputs:surface.connect = <{path}/Surface.outputs:surface>\n");
        if (graph is not null)
        {
            UsdShadeWriter.WriteOutput(to, graph, path, "            ");
        }

        to.Write($"            def Shader \"Surface\"\n            {{\n{Inside}uniform token info:id = \"UsdPreviewSurface\"\n{Inside}token outputs:surface\n");

        var hasColors = surface.Colors is not null;
        var hasPoints = !hasColors && surface.HasPointColors && cover <= 0;
        string Source(string colors) => hasColors ? $".connect = <{path}/{colors}.outputs:rgb>" : hasPoints ? $".connect = <{path}/PointColors.outputs:result>" : $" = {Text(tint + paint)}";
        to.Write(surface.IsUnlit ? $"{Inside}color3f inputs:diffuseColor = (0, 0, 0)\n" : $"{Inside}color3f inputs:diffuseColor{Source("Colors")}\n");
        if (surface.IsUnlit || glow > 0)
        {
            var light = glow + (surface.IsUnlit ? 1 : 0);
            to.Write(hasColors || hasPoints ? $"{Inside}color3f inputs:emissiveColor{Source("Glow")}\n" : $"{Inside}color3f inputs:emissiveColor = {Text((tint + paint) * light)}\n");
        }

        // There is only one input for light of its own. What the look adds counts more than what the surface had.
        var wrap = surface.Ends ? "clamp" : "repeat";
        var shines = !surface.IsUnlit && glow <= 0 && surface.ShineColor != Vector3.Zero;
        if (shines)
        {
            to.Write(surface.Shine is null ? $"{Inside}color3f inputs:emissiveColor = {Text(surface.ShineColor)}\n" : $"{Inside}color3f inputs:emissiveColor.connect = <{path}/Shine.outputs:rgb>\n");
        }

        // Blender takes the opacity from the colors when those are scaled, so it gets a node of its own then.
        var hasHoles = surface.IsCutOut && hasColors;
        var ownHoles = hasHoles && (!IsOne(tint) || paint != Vector3.Zero);
        if (hasHoles)
        {
            to.Write($"{Inside}float inputs:opacity.connect = <{path}/{(ownHoles ? "Holes" : "Colors")}.outputs:a>\n");
        }
        else if (surface.Opacity < 1)
        {
            to.Write($"{Inside}float inputs:opacity = {Number(surface.Opacity)}\n");
        }

        if (surface.IsCutOut && surface.Cut > 0)
        {
            to.Write($"{Inside}float inputs:opacityThreshold = {Number(surface.Cut)}\n");
        }

        if (surface.Rough is null)
        {
            to.Write($"{Inside}float inputs:roughness = {Number(Math.Clamp(surface.Roughness - gloss, Smoothest, 1))}\n");
            to.Write($"{Inside}float inputs:metallic = {Number(surface.IsUnlit ? 0 : Math.Clamp(surface.Metallic + metal, 0, 1))}\n");
        }
        else
        {
            to.Write($"{Inside}float inputs:roughness.connect = <{path}/Rough.outputs:g>\n{Inside}float inputs:metallic.connect = <{path}/Rough.outputs:b>\n");
        }

        if (surface.Bumps is not null)
        {
            to.Write($"{Inside}normal3f inputs:normal.connect = <{path}/Bumps.outputs:rgb>\n");
        }

        var varnish = look.Varnish ?? 0;
        if ((varnish > 0 || surface.Coat > 0) && !surface.IsUnlit)
        {
            to.Write($"{Inside}float inputs:clearcoat = {Number(Math.Max(varnish, surface.Coat))}\n{Inside}float inputs:clearcoatRoughness = {Number(surface.Coat > varnish ? Math.Max(surface.CoatRoughness, Smoothest) : Smoothest)}\n");
        }

        to.Write("            }\n");
        if (hasColors)
        {
            Texture("Colors", surface.Colors!, "sRGB", new Vector4(tint, ownHoles ? 1 : surface.Opacity), new Vector4(paint, 0), "float3 outputs:rgb", "float outputs:a");
            if (ownHoles)
            {
                Texture("Holes", surface.Colors!, "sRGB", new Vector4(1, 1, 1, surface.Opacity), Vector4.Zero, "float outputs:a");
            }

            if (surface.IsUnlit || glow > 0)
            {
                var light = glow + (surface.IsUnlit ? 1 : 0);
                Texture("Glow", surface.Colors!, "sRGB", new Vector4(tint * light, 1), new Vector4(paint * light, 0), "float3 outputs:rgb");
            }
        }

        var showsShine = shines && surface.Shine is not null;
        if (showsShine)
        {
            Texture("Shine", surface.Shine!, "sRGB", new Vector4(surface.ShineColor, 1), Vector4.Zero, "float3 outputs:rgb");
        }

        if (surface.Rough is not null)
        {
            Texture("Rough", surface.Rough, "raw", new Vector4(1, surface.Roughness, surface.Metallic, 1), new Vector4(0, -gloss, metal, 0), "float outputs:g", "float outputs:b");
        }

        if (surface.Bumps is not null)
        {
            var depth = surface.BumpDepth;
            Texture("Bumps", surface.Bumps, "raw", new Vector4(2 * depth, 2 * depth, 2, 1), new Vector4(-depth, -depth, -1, 0), "float3 outputs:rgb");
        }

        if (hasColors || showsShine || surface.Rough is not null || surface.Bumps is not null)
        {
            Reader("Places", "float2", "st");
        }

        if (hasPoints)
        {
            Reader("PointColors", "float3", "displayColor");
        }

        if (graph is not null)
        {
            var given = new Dictionary<string, IReadOnlyList<float>>(StringComparer.Ordinal);
            foreach (var (space, matrix) in new[] { (FileGraph.InObject, nodes!.Home), (FileGraph.InScene, Matrix4x4.Identity) })
            {
                given[$"{space}_x"] = [matrix.M11, matrix.M21, matrix.M31];
                given[$"{space}_y"] = [matrix.M12, matrix.M22, matrix.M32];
                given[$"{space}_z"] = [matrix.M13, matrix.M23, matrix.M33];
                given[$"{space}_shift"] = [matrix.M41, matrix.M42, matrix.M43];

                // Which way a surface faces is stretched the other way round.
                var facing = Matrix4x4.Transpose(Matrix4x4.Invert(matrix with { M41 = 0, M42 = 0, M43 = 0 }, out var back) ? back : Matrix4x4.Identity);
                given[$"{space}_nx"] = [facing.M11, facing.M21, facing.M31];
                given[$"{space}_ny"] = [facing.M12, facing.M22, facing.M32];
                given[$"{space}_nz"] = [facing.M13, facing.M23, facing.M33];
            }

            UsdShadeWriter.Write(to, graph, path, "            ", given, file => $"./{file}");
        }

        to.Write("        }\n");

        void Texture(string prim, string file, string space, Vector4 scale, Vector4 bias, params string[] outputs)
        {
            to.Write($"            def Shader \"{prim}\"\n            {{\n{Inside}uniform token info:id = \"UsdUVTexture\"\n{Inside}asset inputs:file = {Asset(file)}\n{Inside}token inputs:sourceColorSpace = \"{space}\"\n");
            to.Write($"{Inside}float2 inputs:st.connect = <{path}/Places.outputs:result>\n{Inside}token inputs:wrapS = \"{wrap}\"\n{Inside}token inputs:wrapT = \"{wrap}\"\n");
            if (!IsOne(new Vector3(scale.X, scale.Y, scale.Z)) || Math.Abs(scale.W - 1) > Nothing || bias != Vector4.Zero)
            {
                to.Write($"{Inside}float4 inputs:scale = {Text(scale)}\n{Inside}float4 inputs:bias = {Text(bias)}\n");
            }

            foreach (var output in outputs)
            {
                to.Write($"{Inside}{output}\n");
            }

            to.Write("            }\n");
        }

        void Reader(string prim, string type, string variable) => to.Write(
            $"            def Shader \"{prim}\"\n            {{\n{Inside}uniform token info:id = \"UsdPrimvarReader_{type}\"\n{Inside}string inputs:varname = \"{variable}\"\n{Inside}{type} outputs:result\n            }}\n");
    }

    private static void WriteLight(TextWriter to, string name, UsdLight light, Dictionary<string, List<string>> paths)
    {
        const string Inside = "            ";
        var type = light.Kind switch { UsdLightKind.Sun => "DistantLight", UsdLightKind.Rectangle => "RectLight", UsdLightKind.Disc => "DiskLight", UsdLightKind.Tube => "CylinderLight", _ => "SphereLight" };
        to.Write($"        def {type} \"{name}\" (\n            displayName = {Quote(light.Name)}\n");
        string[] more = [.. light.Cone is null ? Array.Empty<string>() : ["ShapingAPI"], .. light.HasShadow ? Array.Empty<string>() : ["ShadowAPI"]];
        if (more.Length > 0)
        {
            to.Write($"            prepend apiSchemas = [{string.Join(", ", more.Select(schema => $"\"{schema}\""))}]\n");
        }

        to.Write("        )\n        {\n");
        WritePlace(to, light.Place, Inside);

        // Normalized, so the strength doesn't depend on the size. A ball sends its light to all sides, a tube around itself, the others to one side.
        var strength = light.Strength * MathF.PI * light.Kind switch { UsdLightKind.Ball => 4, UsdLightKind.Tube => MathF.PI, _ => 1 };
        to.Write($"{Inside}color3f inputs:color = {Text(light.Color)}\n{Inside}float inputs:intensity = {Number(strength)}\n{Inside}bool inputs:normalize = 1\n");
        to.Write(light.Kind switch
        {
            UsdLightKind.Sun => $"{Inside}float inputs:angle = {Number(light.Size)}\n",
            UsdLightKind.Ball => $"{Inside}float inputs:radius = {Number(light.Size)}\n",
            UsdLightKind.Disc => $"{Inside}float inputs:radius = {Number(MathF.Sqrt(light.Sides.X * light.Sides.Y) / 2)}\n",
            UsdLightKind.Tube => $"{Inside}float inputs:length = {Number(light.Sides.X)}\n{Inside}float inputs:radius = {Number(light.Sides.Y / 2)}\n",
            _ => $"{Inside}float inputs:width = {Number(light.Sides.X)}\n{Inside}float inputs:height = {Number(light.Sides.Y)}\n",
        });
        if (light.Cone is { } cone)
        {
            to.Write($"{Inside}float inputs:shaping:cone:angle = {Number(cone / 2)}\n{Inside}float inputs:shaping:cone:softness = {Number(light.Edge)}\n");
        }

        if (light.File is { } file)
        {
            to.Write($"{Inside}asset inputs:texture:file = {Asset(file)}\n");
        }

        if (light.Diffuse != 1 || light.Specular != 1)
        {
            to.Write($"{Inside}float inputs:diffuse = {Number(light.Diffuse)}\n{Inside}float inputs:specular = {Number(light.Specular)}\n");
        }

        if (!light.HasShadow)
        {
            to.Write($"{Inside}bool inputs:shadow:enable = 0\n");
        }

        if (light.Link.Mode != LinkMode.Everything)
        {
            var targets = string.Join(", ", light.Link.Names.SelectMany(id => paths.GetValueOrDefault(id) ?? []).Distinct().Select(path => $"<{path}>"));
            foreach (var collection in light.Link.ShadowsOfAll ? ["lightLink"] : new[] { "lightLink", "shadowLink" })
            {
                to.Write(light.Link.Mode == LinkMode.Only
                    ? $"{Inside}uniform bool collection:{collection}:includeRoot = 0\n{Inside}rel collection:{collection}:includes = [{targets}]\n"
                    : $"{Inside}rel collection:{collection}:excludes = [{targets}]\n");
            }
        }

        to.Write("        }\n");
    }

    private static void WriteCamera(TextWriter to, string name, UsdCamera camera, float aspect)
    {
        // Film and lens are given in tenths of a unit, and a unit is a meter here.
        const float PerMillimeter = 0.01f;
        const string Inside = "            ";
        var view = camera.View;
        to.Write($"        def Camera \"{name}\" (\n            displayName = {Quote(camera.Name)}\n        )\n        {{\n");
        WritePlace(to, camera.Place, Inside);
        to.Write($"{Inside}token projection = \"perspective\"\n{Inside}float focalLength = {Number(view.Lens * PerMillimeter)}\n");
        to.Write($"{Inside}float verticalAperture = {Number(Viewpoint.FilmHeight * PerMillimeter)}\n{Inside}float horizontalAperture = {Number(Viewpoint.FilmHeight * aspect * PerMillimeter)}\n");
        to.Write($"{Inside}float2 clippingRange = ({Number(Math.Max(0.01f, view.Distance * 0.02f))}, {Number(Math.Max(300, view.Distance * 30))})\n{Inside}float focusDistance = {Number(view.Distance)}\n");
        if (view.Blur > 0)
        {
            to.Write($"{Inside}float fStop = {Number(Math.Clamp(1.4f / view.Blur, 0.95f, 22))}\n");
        }

        to.Write("        }\n");
    }

    private static void WritePlace(TextWriter to, Matrix4x4 place, string indent)
    {
        to.Write($"{indent}matrix4d xformOp:transform = ( ({Number(place.M11)}, {Number(place.M12)}, {Number(place.M13)}, 0), ({Number(place.M21)}, {Number(place.M22)}, {Number(place.M23)}, 0), ");
        to.Write($"({Number(place.M31)}, {Number(place.M32)}, {Number(place.M33)}, 0), ({Number(place.M41)}, {Number(place.M42)}, {Number(place.M43)}, 1) )\n");
        to.Write($"{indent}uniform token[] xformOpOrder = [\"xformOp:transform\"]\n");
    }

    private static void List<T>(TextWriter to, string start, IEnumerable<T> items, Func<T, string> text, string after = "")
    {
        to.Write(start);
        var isFirst = true;
        foreach (var item in items)
        {
            if (!isFirst)
            {
                to.Write(", ");
            }

            to.Write(text(item));
            isFirst = false;
        }

        to.Write($"]{after}\n");
    }

    /// <summary>Generated models hold a few numbers that aren't any, which would make a whole file unreadable.</summary>
    private static string Number(float value) =>
        float.IsFinite(value) && value != 0 ? value.ToString("G7", CultureInfo.InvariantCulture) : "0";

    private static string Text(Vector3 value) => $"({Number(value.X)}, {Number(value.Y)}, {Number(value.Z)})";

    private static string Text(Vector4 value) => $"({Number(value.X)}, {Number(value.Y)}, {Number(value.Z)}, {Number(value.W)})";

    private static string Quote(string text) =>
        $"\"{string.Concat(text.Select(letter => letter switch { '"' => "\\\"", '\\' => "\\\\", _ when char.IsControl(letter) => " ", _ => letter.ToString() }))}\"";

    /// <summary>The path of a file beside this one. The names are made by this app and hold no @.</summary>
    private static string Asset(string file) => $"@./{file}@";

    /// <summary>Gives each its own name.</summary>
    private sealed class Names
    {
        private readonly HashSet<string> _taken = new(StringComparer.Ordinal);

        public string For(string name)
        {
            var first = Identifier(name);
            var free = first;
            for (var number = 2; !_taken.Add(free); number++)
            {
                free = $"{first}_{number}";
            }

            return free;
        }
    }
}
