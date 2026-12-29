using System.Xml.Linq;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Usd;

namespace Pixapillars.Tests;

/// <summary>Materials in files of other programs.</summary>
public static class MaterialFileTests
{
    private static readonly byte[] Pixel = Convert.FromHexString(
        "89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d49444154789c63f8cfc0f01f00050002015b9a3b0d0000000049454e44ae426082");

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a material is written as MaterialX has it", Writes),
        ("what the app does between nodes is a node in a file", Between),
        ("a look is part of a surface in a file", Looks),
        ("what an object has of its own is part of its material in a file", Own),
        ("points are measured as in the app", Measured),
        ("nodes can be named in any way", Names),
        ("directions are turned back to the file", TurnedBack),
        ("varnish and a coat don't add up", Varnished),
        ("what a file can't hold is left out and told", LeftOut),
        ("what was found in a file is read with care", Reads),
        ("images that are dropped on nodes become nodes", Dropped),
        .. UsdHelper.FindPython() is { } python
            ? new (string, Func<Task>)[] { ("materials come back from MaterialX files as they were", () => ThereAndBack(python)) }
            : [],
    ];

    private static ShaderNetwork Of(params ShaderNode[] nodes) => new("a", "A", [new ShaderNode("m", NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = nodes[0].Id }] }, .. nodes]);

    private static ShaderNode Node(string id, string kind, Wire? type, params NodeInput[] inputs) => new(id, kind) { Type = type, Inputs = inputs };

    private static NodeInput From(string name, string id, string? output = null) => new(name) { From = id, Output = output };

    private static NodeInput Value(string name, params float[] value) => new(name) { Value = value };

    private static FileNode Find(FileGraph graph, string name) => graph.Nodes.Single(node => node.Name == name);

    private static FileInput Input(FileNode node, string name) => node.Inputs.Single(input => input.Name == name);

    private static XElement Xml(ShaderNetwork network)
    {
        using var stream = new MemoryStream();
        MaterialXWriter.Write(stream, FileGraphs.Of(network, new FileObject()), network.Name, image => $"textures/{image}");
        stream.Position = 0;
        return XElement.Load(stream);
    }

    private static Task Writes()
    {
        var root = Xml(Of(
            Node("s", NodeKinds.Surface, null, From("base_color", "c"), Value("metalness", 1)),
            Node("c", "image", Wire.Color, new NodeInput("file") { Image = "wood.png" })));
        Check.Equal("1.39", root.Attribute("version")!.Value, "the version");
        Check.Equal("lin_rec709", root.Attribute("colorspace")!.Value, "colors are light");
        var image = root.Element("nodegraph")!.Element("image")!;
        Check.Equal("color3", image.Attribute("type")!.Value, "what an image gives");
        Check.Equal("textures/wood.png", image.Element("input")!.Attribute("value")!.Value, "the path of the image");
        Check.Equal("srgb_texture", image.Element("input")!.Attribute("colorspace")!.Value, "an image for screens");
        var color = root.Element("standard_surface")!.Elements("input").Single(input => input.Attribute("name")!.Value == "base_color");
        Check.Equal("A_patterns", color.Attribute("nodegraph")!.Value, "patterns are in a group");
        Check.Equal("s", root.Element("surfacematerial")!.Element("input")!.Attribute("nodename")!.Value, "the surface");

        var numbers = Xml(Of(Node("s", NodeKinds.Surface, null, From("specular_roughness", "c")), Node("c", "image", Wire.Number, new NodeInput("file") { Image = "rough.png" })));
        Check.True(numbers.Element("nodegraph")!.Element("image")!.Element("input")!.Attribute("colorspace") is null, "numbers aren't colors for screens");
        return Task.CompletedTask;
    }

    private static Task Between()
    {
        // How bright a color is when one number is wanted, and one number for all parts when a color is.
        var graph = FileGraphs.Of(Of(
            Node("s", NodeKinds.Surface, null, From("specular_roughness", "c"), From("base_color", "n")),
            Node("c", "constant", Wire.Color, Value("value", 1, 0, 0)),
            Node("n", "noise3d", Wire.Number)), new FileObject());
        var parts = Find(graph, Input(Find(graph, "s"), "specular_roughness").From!);
        Check.Equal("ND_separate3_color3", parts.Definition, "one of three");
        Check.Equal("ND_luminance_color3", Find(graph, Input(parts, "in").From!).Definition, "how bright it is");
        Check.Equal("ND_convert_float_color3", Find(graph, Input(Find(graph, "s"), "base_color").From!).Definition, "a number for all parts");

        // Known numbers need no nodes, and one stands for all.
        Same([0.5f, 0.5f, 0.5f], Input(Find(FileGraphs.Of(Of(Node("s", NodeKinds.Surface, null, Value("base_color", 0.5f))), new FileObject()), "s"), "base_color").Numbers!);

        // A color as the whole material is seen as it is.
        var glowing = FileGraphs.Of(Of(Node("c", "constant", Wire.Color, Value("value", 1, 0, 0))), new FileObject());
        Check.Equal("c", Input(Find(glowing, glowing.Surface), "emission_color").From, "the color is light");
        Same([0f], Input(Find(glowing, glowing.Surface), "base").Numbers!);
        return Task.CompletedTask;
    }

    private static Task Looks()
    {
        var network = Of(Node("s", NodeKinds.Surface, null, Value("base", 0.5f), Value("base_color", 0.4f, 0.6f, 0.8f), Value("specular_roughness", 0.5f)));
        var graph = FileGraphs.Of(network, new FileObject { Look = new Look { Paint = "ffffff", Cover = 0.5f, Gloss = 0.9f, Metal = 0.25f, Varnish = 0.5f, Glow = 2 } });
        var surface = Find(graph, "s");
        Near([0.6f, 0.65f, 0.7f], Input(surface, "base_color").Numbers!);
        Near([1], Input(surface, "base").Numbers!);
        Near([0.14f], Input(surface, "specular_roughness").Numbers!);
        Near([0.25f], Input(surface, "metalness").Numbers!);
        Near([0.5f], Input(surface, "coat").Numbers!);
        Near([1.2f, 1.3f, 1.4f], Input(surface, "emission_color").Numbers!);
        Check.Equal(1, graph.Nodes.Count, "all of it is known already");

        // What comes from a pattern is changed by nodes.
        var pattern = FileGraphs.Of(Of(Node("s", NodeKinds.Surface, null, From("specular_roughness", "n")), Node("n", "noise3d", Wire.Number)), new FileObject { Look = new Look { Gloss = 0.1f } });
        Check.Equal("clamp", Find(pattern, Input(Find(pattern, "s"), "specular_roughness").From!).Category, "kept in its limits");
        return Task.CompletedTask;
    }

    private static Task Own()
    {
        var network = Of(Node("s", NodeKinds.Surface, null, From("base_color", "o", "color")), Node("o", NodeKinds.Own, null));
        var alone = FileGraphs.Of(network, new FileObject());
        Check.Equal(1, alone.Notes.Count, "the file says that it is gray");
        Check.Equal("color", Find(alone, Input(Find(alone, "s"), "base_color").From!).Own, "which part it stands for");

        var graph = FileGraphs.Of(network, new FileObject { Own = new UsdSurface { Colors = "textures/pot.png", Tint = new System.Numerics.Vector3(1, 0.5f, 1), Bumps = "textures/bumps.png" } });
        var color = Find(graph, Input(Find(graph, "s"), "base_color").From!);
        Check.Equal("multiply", color.Category, "the tint");
        Check.Equal("textures/pot.png", Input(Find(graph, Input(color, "in1").From!), "file").Image, "the image of the object");
        Check.Equal("normalmap", Find(graph, Input(Find(graph, "s"), "normal").From!).Category, "bumps of the object stay");
        Check.Equal(0, graph.Notes.Count, "nothing is lost");

        // With nothing wired, all of it is the object's.
        var bare = FileGraphs.Of(new ShaderNetwork("a", "A", [new ShaderNode("m", NodeKinds.Material)]), new FileObject { Own = new UsdSurface { Roughness = 0.3f } });
        Near([0.3f], Input(Find(bare, bare.Surface), "specular_roughness").Numbers!);
        return Task.CompletedTask;
    }

    private static Task Measured()
    {
        var network = Of(Node("s", NodeKinds.Surface, null, From("base_color", "n")), Node("n", "noise3d", Wire.Color));
        Check.True(!FileGraphs.Of(network, new FileObject()).Nodes.Any(node => node.Category == "position"), "a file for any object is measured by the object");
        var graph = FileGraphs.Of(network, new FileObject { IsMeasured = true });
        Same(["object_shift", "object_x", "object_y", "object_z"], graph.Nodes.SelectMany(node => node.Inputs).Select(input => input.Given).OfType<string>().Order(StringComparer.Ordinal));

        using var text = new StringWriter();
        UsdShadeWriter.Write(text, graph, "/World/Looks/A", "", FileGraph.Rows.ToDictionary(row => $"object_{row}", row => (IReadOnlyList<float>)[row == "x" ? 2 : 0, 0, 0]), image => image);
        Check.True(text.ToString().Contains("float3 inputs:object_x = (2, 0, 0)", StringComparison.Ordinal), "the values are on the material");
        Check.True(text.ToString().Contains("float3 inputs:in2.connect = </World/Looks/A/MaterialX.inputs:object_x>", StringComparison.Ordinal), "and used in it");
        return Task.CompletedTask;
    }

    private static Task TurnedBack()
    {
        var faces = Node("n", "normal", null, Value("space", 1));
        foreach (var target in new[] { Of(Node("s", NodeKinds.Surface, null, From("normal", "n")), faces), Of(Node("s", NodeKinds.Surface, null, From("metalness", "f")), Node("f", "facingratio", null, From("normal", "n")), faces) })
        {
            var graph = FileGraphs.Of(target, new FileObject { IsMeasured = true, IsTurned = true });
            Same(["scene_nx", "scene_ny", "scene_nz", "scene_x", "scene_y", "scene_z"], graph.Nodes.SelectMany(node => node.Inputs).Select(input => input.Given).OfType<string>().Distinct().Order(StringComparer.Ordinal));
            Check.True(!FileGraphs.Of(target, new FileObject()).Nodes.Any(node => node.Category == "normalize"), "only there");
        }

        // Bumps are in the measure of the file already.
        var bent = FileGraphs.Of(Of(Node("s", NodeKinds.Surface, null, From("normal", "b")), Node("b", "bump", null, From("height", "h")), Node("h", "noise3d", Wire.Number)), new FileObject { IsMeasured = true, IsTurned = true });
        Check.True(!bent.Nodes.SelectMany(node => node.Inputs).Any(input => input.Given?.StartsWith("scene", StringComparison.Ordinal) == true), "bumps stay");

        // Where they are mixed with something of the app, all of it is turned.
        var both = Of(Node("s", NodeKinds.Surface, null, From("normal", "x")), Node("x", "mix", Wire.Vector, From("fg", "b"), From("bg", "n"), Value("mix", 0.5f)), Node("b", "bump", null), faces);
        var turned = FileGraphs.Of(both, new FileObject { IsMeasured = true, IsTurned = true });
        Check.Equal(2, turned.Nodes.Count(node => node.Category == "combine3"), "the bumps and the direction");
        Check.Equal(3, turned.Nodes.Count(node => node.Category == "multiply"), "and what comes of them back");

        // In a layer the bumps of the object are asked for where nothing else is wired.
        var later = FileGraphs.Of(Of(Node("s", NodeKinds.Surface, null)), new FileObject { IsMeasured = true, IsOwnLater = true });
        Check.True(later.Nodes.Any(node => node.Own == "normal"), "its own bumps");
        return Task.CompletedTask;
    }

    private static Task Varnished()
    {
        foreach (var (coat, varnish, strength, roughness) in new[] { (0.4f, 0.5f, 0.5f, 0.14f), (0.6f, 0.5f, 0.6f, 0.3f) })
        {
            var graph = FileGraphs.Of(Of(Node("s", NodeKinds.Surface, null, Value("coat", coat), Value("coat_roughness", 0.3f))), new FileObject { Look = new Look { Varnish = varnish } });
            Near([strength, roughness], [.. Input(Find(graph, graph.Surface), "coat").Numbers!, .. Input(Find(graph, graph.Surface), "coat_roughness").Numbers!]);
        }

        return Task.CompletedTask;
    }

    private static Task LeftOut()
    {
        var network = Of(
            Node("s", NodeKinds.Surface, null, From("base_color", "a"), From("specular_roughness", "b")),
            Node("a", "noise3d", Wire.Color) with { Label = "noise" },
            Node("b", "noise3d", Wire.Number) with { Label = "noise out" },
            Node("c", "noise3d", Wire.Number));
        Check.True(FileGraphs.Of(network, new FileObject()).Notes.Any(note => note.Contains("nothing uses", StringComparison.Ordinal)), "loose nodes");
        var root = Xml(network with { Name = "Half \ud83d of \u0001 a sign" });
        Check.Equal("Half \ufffd of  a sign", root.Element("surfacematerial")!.Attribute("uiname")!.Value, "its name");
        var names = root.Element("nodegraph")!.Elements().Select(element => element.Attribute("name")!.Value).ToArray();
        Check.Equal(names.Length, names.Distinct().Count(), $"names of nodes and outputs: {string.Join(' ', names)}");
        var side = Xml(Of(Node("s", NodeKinds.Surface, null, From("base_color", "p")), Node("p", "triplanarprojection", Wire.Color, new NodeInput("filex") { Image = "a.png" })));
        Check.Equal("1", side.Descendants("input").Single(input => input.Attribute("name")!.Value == "upaxis").Attribute("value")!.Value, "which way is up for images from three sides");
        return Task.CompletedTask;
    }

    private static Task Names()
    {
        var network = Of(
            Node("s", NodeKinds.Surface, null, From("base_color", "a-1"), From("specular_roughness", "a.1")),
            Node("a-1", "noise3d", Wire.Color) with { Label = "Große \"Flecken\" <1>" },
            Node("a.1", "noise3d", Wire.Number) with { Label = "Große \"Flecken\" <1>" }) with
        { Name = "3 Äpfel" };
        var root = Xml(network);
        var names = root.Descendants().Select(element => element.Attribute("name")).Where(name => name is not null && name.Parent!.Name != "input").Select(name => name!.Value).ToArray();
        Check.True(names.All(name => name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter == '_') && !char.IsAsciiDigit(name[0])), string.Join(' ', names));
        Check.Equal(names.Length, names.Distinct().Count(), "each name is there once");
        Check.Equal("3 Äpfel", root.Element("surfacematerial")!.Attribute("uiname")!.Value, "the name for people");
        return Task.CompletedTask;
    }

    private static Task Reads()
    {
        var file = MaterialFile.Read("""{"materials":[{"id":"file","name":"A","nodes":[{"id":"m","kind":"surfacematerial","inputs":[{"name":"surfaceshader","from":"s"}]},{"id":"s","kind":"standard_surface"}],"arranged":false},{"id":"file","name":"B","nodes":[]}],"images":{},"missing":[{"path":"A","words":"One","kind":"gone"},{"path":"A","words":"Two","kind":"gone"},{"path":"B","words":"One","kind":"gone"}]}""");
        Check.Equal(1, file.Materials.Count, "one can be read");
        Check.Equal(4, file.Notes.Count, "a material that can't be read is told of");
        Check.True(file.Materials[0].Nodes[0].X != file.Materials[0].Nodes[1].X, "nodes without places get some");
        Check.Equal("A: One. A: Two. And 1 more.", file.Summary(2), "in a few words");
        foreach (var text in new[] { "", "{}", "[]", """{"materials":1,"images":{},"missing":[]}""", """{"materials":[{}],"images":{},"missing":[]}""" })
        {
            try
            {
                MaterialFile.Read(text);
                Check.True(false, $"{text} is refused");
            }
            catch (UsdException)
            {
                // As it should be.
            }
        }

        return Task.CompletedTask;
    }

    private static Task Dropped()
    {
        var (network, ids) = NetworkEdits.AddImages(Of(Node("s", NodeKinds.Surface, null)), ["one.png", "two.png"], 100, 50)!.Value;
        Check.Equal(2, ids.Count, "one for each");
        Same(["one.png", "two.png"], ids.Select(id => network.Find(id)!.Find("file")!.Image));
        Check.True(network.IsValid && network.Find(ids[0])!.Y < network.Find(ids[1])!.Y, "as it should be");
        return Task.CompletedTask;
    }

    /// <summary>Everything that the app can make, written, read by MaterialX itself, and compared by what the graphics card gets.</summary>
    private static async Task ThereAndBack(string python)
    {
        var folder = Directory.CreateTempSubdirectory("pixapillars-materials-").FullName;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, "wood.png"), Pixel);
            var kinds = Path.Combine(folder, "kinds.json");
            await File.WriteAllTextAsync(kinds, NodeKinds.Describe());
            var helper = UsdHelperTests.Helper(python);
            var all = ReadyMade.All.Append(Everything()).ToArray();
            await Task.WhenAll(all.Select(async (network, number) =>
            {
                var (path, made) = (Path.Combine(folder, $"{number}.mtlx"), Path.Combine(folder, $"made {number}"));
                await using (var stream = File.Create(path))
                {
                    MaterialXWriter.Write(stream, FileGraphs.Of(network, new FileObject()), network.Name, image => image);
                }

                Directory.CreateDirectory(made);
                await helper.RunAsync(["material", path, made, kinds], null, CancellationToken.None);
                var file = await MaterialFile.ReadAsync(made, CancellationToken.None);
                Check.Equal(string.Empty, file.Summary(), network.Name);
                Check.Equal(network.Name, file.Materials.Single().Name, "as it should be");
                Check.Equal(network.Nodes.Count, file.Materials[0].Nodes.Count, network.Name);
                var (before, after) = (ShaderWriter.Write([network], false, false), ShaderWriter.Write([file.Materials[0]], false, false));
                Check.Equal(before.Text, after.Text, network.Name);
            }));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A material that has a node of each kind, all added up.</summary>
    private static ShaderNetwork Everything()
    {
        var nodes = new List<ShaderNode>();
        string? sum = null;
        foreach (var kind in NodeKinds.All.Where(kind => kind.Name is not (NodeKinds.Material or NodeKinds.Own) && kind.Outputs.All(output => output.Type != Wire.Surface) && kind.Types.All(type => type != Wire.Surface)))
        {
            var node = new ShaderNode($"n{nodes.Count}", kind.Name, nodes.Count, 1) { Type = kind.Types.Count > 1 ? kind.Types[^1] == Wire.Color ? Wire.Number : kind.Types[^1] : null, Inputs = kind.Inputs.Where(slot => slot.IsImage).Take(1).Select(slot => new NodeInput(slot.Name) { Image = "wood.png" }).ToArray() };
            var add = new ShaderNode($"n{nodes.Count + 1}", "add", nodes.Count, 2) { Type = Wire.Color, Inputs = [From("in1", node.Id, kind.Outputs[^1].Name), .. sum is null ? [] : new[] { From("in2", sum) }] };
            nodes.AddRange([node, add]);
            sum = add.Id;
        }

        return Of([Node("s", NodeKinds.Surface, null, From("base_color", sum!)), .. nodes]);
    }

    private static void Same<T>(IEnumerable<T> wanted, IEnumerable<T> found) => Check.Equal(string.Join(' ', wanted), string.Join(' ', found), "all of them, in order");

    private static void Near(IReadOnlyList<float> wanted, IReadOnlyList<float> found) =>
        Check.True(wanted.Count == found.Count && wanted.Zip(found, (one, other) => Math.Abs(one - other)).All(gap => gap < 0.001f), $"{string.Join(' ', wanted)} and {string.Join(' ', found)}");
}
