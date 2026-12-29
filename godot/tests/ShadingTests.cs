using System.Diagnostics;
using System.Text.RegularExpressions;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Tracking;

namespace Pixapillars.Tests;

/// <summary>Materials made of nodes.</summary>
public static partial class ShadingTests
{
    private const string GodotVariable = "PIXAPILLARS_GODOT";

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a material comes back as it was written", RoundTrip),
        ("what isn't a material is refused", Refuses),
        ("taking nodes out of a material takes their wires out too", TakesOut),
        ("a wire that would go in a circle is known", Circles),
        ("only what is seen of a material counts for an approval", WhatIsSeen),
        ("materials that differ only in values have the same shader", SameShader),
        ("an input takes any type of value", Converts),
        ("what can't be done in a material is said", Says),
        ("one step of a material can be shown by itself", Steps),
        ("materials that follow each other build on each other", Stages),
        ("a material from a file goes by where things are there", FromFile),
        ("images of a material can be called anew", ImageNames),
        ("ready-made materials have only nodes and inputs that are known", ReadyOnes),
        ("nodes that are arranged don't cover each other", Arranges),
        ("a changed material changes wherever it is used", Everywhere),
        ("a narrower look has its own material, and all else comes on top", Narrower),
        ("wires go only where they fit", Wires),
        ("a wire that is taken away leaves the value from before", Unwires),
        ("only what isn't usual is written", Usual),
        ("copies of nodes keep their wires", Copies),
        ("a wire that was let go finds a place in a new node", LetGo),
        ("materials are kept and found again", Shelf),
        ("a kept material that can't be read isn't replaced", Unreadable),
        ("names in shaders aren't used twice", ShaderNames),
        ("a material is told from another by all that is in it", ToldApart),
        ("a material that isn't in the scene changes nothing", NotThere),
        ("a node with several outputs has its values once", Once),
        .. Environment.GetEnvironmentVariable(GodotVariable) is { Length: > 0 } godot
            ? [("Godot accepts the shader of every kind of node", () => InGodot(godot))]
            : Array.Empty<(string, Func<Task>)>(),
    ];

    private static ShaderNetwork Marble => ReadyMade.All.Single(material => material.Name == "Marble");

    private static ShaderNetwork Red => new("red", "Red", [
        new ShaderNode("m", NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = "s" }] },
        new ShaderNode("s", NodeKinds.Surface) { Inputs = [new NodeInput("base_color") { From = "c" }] },
        new ShaderNode("c", "constant") { Type = Wire.Color, Inputs = [new NodeInput("value") { Value = [1, 0, 0] }] },
    ]);

    private static Piece Pot(string id, Look? look = null, string? group = null) =>
        new(id, id, PieceKind.Shape, new Placement(new Triple(0, 0, 0), new Triple(0, 0, 0), 1)) { Picture = new PictureName("w", "i"), Group = group, Look = look ?? Look.Unset };

    private static Scene Scene(params Piece[] pieces) => new("s", "S", DateTimeOffset.UnixEpoch) { Pieces = pieces, Shots = [new Shot("1", "One", Viewpoint.Default)] };

    private static string PrintOf(Scene scene) => ShotStill.Print(scene, scene.Shots[0]);

    private static Task RoundTrip()
    {
        foreach (var material in ReadyMade.All.Append(ReadyMade.AsInFile).Append(ReadyMade.Start("x", "New")))
        {
            Check.True(material.IsValid, $"{material.Name} is valid");
            Check.Equal(material, ShaderNetwork.Read(material.Write())!, material.Name);
        }

        return Task.CompletedTask;
    }

    private static Task Refuses()
    {
        foreach (var text in new[] { "", "[]", "{}", "null", """{"id":"a","name":"A","nodes":[]}""", """{"id":"a","name":"A","nodes":[null]}""", """{"id":"a","name":"","nodes":[{"id":"m","kind":"mix"}]}""",
            """{"id":"a","name":"A","nodes":[{"id":"m","kind":"mix"},{"id":"m","kind":"mix"}]}""", """{"id":"a","name":"A","nodes":[{"id":"m; }","kind":"mix"}]}""",
            """{"id":"a","name":"A","nodes":[{"id":"m","kind":"mix","inputs":[{"name":"fg","value":[1,2,3,4,5]}]}]}""", """{"id":"a","name":"A","nodes":[{"id":"m","kind":"mix","inputs":[{"name":"fg","value":[1e39]}]}]}""",
            """{"id":"a","name":"A","nodes":[{"id":"m","kind":"image","inputs":[{"name":"file","image":"../../secret.png"}]}]}""" })
        {
            Check.True(ShaderNetwork.Read(text) is null, text);
        }

        Check.True(ShaderNetwork.Read("""{"id":"a","name":"A","nodes":[{"id":"m","kind":"from-later","x":3}],"later":1}""") is not null, "a kind from a later version is kept");
        return Task.CompletedTask;
    }

    private static Task TakesOut()
    {
        var without = Red.Without(new HashSet<string> { "c" });
        Check.Equal((2, 0), (without.Nodes.Count, without.Find("s")!.Inputs.Count), "the node and its wire");
        Check.True(ShaderWriter.Write([without]).Notes.Count == 0, "what is left works");
        return Task.CompletedTask;
    }

    private static Task Circles()
    {
        Check.True(Red.Needs("m", "c") && Red.Needs("s", "s") && !Red.Needs("c", "s"), "what needs what");
        var circle = Red.With("c", node => node with { Kind = "add", Inputs = [new NodeInput("in1") { From = "c" }] });
        Check.True(circle.Needs("m", "c") && !circle.Needs("c", "m"), "a circle ends");
        Check.True(ShaderWriter.Write([circle]).Notes.Single().Contains("circle", StringComparison.Ordinal), "a circle is cut and said");
        Check.Equal(3, NodeLayout.Arrange(circle).Nodes.Count, "a circle can be drawn");
        return Task.CompletedTask;
    }

    private static Task WhatIsSeen()
    {
        var print = PrintOf(Scene(Pot("a", new Look { Material = Red })));
        string With(ShaderNetwork material) => PrintOf(Scene(Pot("a", new Look { Material = material })));
        var moved = Red with { Id = "other", Name = "Other", Nodes = [.. Red.Nodes.Reverse().Select(node => node with { X = 9, Label = "Named" }), new ShaderNode("loose", "mix")] };
        Check.Equal(print, With(moved), "names, places and loose nodes don't count");
        var renamed = new ShaderNetwork("red", "Red", [.. Red.Nodes.Select(node => node with { Id = $"x{node.Id}", Inputs = node.Inputs.Select(input => input.From is { } from ? input with { From = $"x{from}" } : input).ToArray() })]);
        Check.Equal(print, With(renamed), "identifiers don't count");
        Check.True(print != With(Red.With("c", node => node.With("value", new NodeInput("value") { Value = [1, 0, 0.1f] }))), "a color counts");
        Check.True(print != With(Red.With("s", node => node.With("coat", new NodeInput("coat") { Value = [1] }))), "a new value counts");
        Check.True(print != PrintOf(Scene(Pot("a"))), "having a material counts");
        var broken = Red.With("s", node => node.With("base", new NodeInput("base") { From = "gone", Value = [0.5f] }));
        Check.True(With(broken) != With(broken.With("s", node => node.With("base", new NodeInput("base") { From = "gone", Value = [0.6f] }))), "the value behind a broken wire counts");
        return Task.CompletedTask;
    }

    private static Task SameShader()
    {
        var one = ShaderWriter.Write([Red]);
        var other = ShaderWriter.Write([Red.With("c", node => node.With("value", new NodeInput("value") { Value = [0, 1, 0] }))]);
        Check.Equal(one.Text, other.Text, "the shader");
        Check.True(one.Values.Single(value => value.Name.EndsWith("_value", StringComparison.Ordinal)).Numbers.SequenceEqual([1f, 0, 0]), "its color");
        Check.True(other.Values.Single(value => value.Name.EndsWith("_value", StringComparison.Ordinal)).Numbers.SequenceEqual([0f, 1, 0]), "the other color");
        Check.True(one.Text != ShaderWriter.Write([Red.With("s", node => node.With("base_color", null))]).Text, "another wire is another shader");
        return Task.CompletedTask;
    }

    private static Task Converts()
    {
        foreach (var (type, code) in new[] { (Wire.Number, "vec3("), (Wire.Place, ", 0.0)"), (Wire.Vector, "n_surface(spot, "), (Wire.Color, "n_surface(spot, ") })
        {
            var text = ShaderWriter.Write([Red.With("c", node => node with { Type = type })]).Text;
            Check.True(text.Split('\n').Single(line => line.Contains("= n_surface(", StringComparison.Ordinal)).Contains(code, StringComparison.Ordinal), $"{type} as a color");
        }

        var rough = Red.With("s", node => node with { Inputs = [new NodeInput("specular_roughness") { From = "c" }] });
        Check.True(ShaderWriter.Write([rough]).Text.Contains("n_luminance(", StringComparison.Ordinal), "a color as a number is how bright it is");
        return Task.CompletedTask;
    }

    private static Task Says()
    {
        Check.True(ShaderWriter.Write([Red.With("c", node => node with { Kind = "from-later" })]).Notes.Single().Contains("from-later", StringComparison.Ordinal), "an unknown kind");
        Check.True(ShaderWriter.Write([Red.With("c", node => node with { Kind = "image", Inputs = [] })]).Notes.Single().Contains("no image", StringComparison.Ordinal), "a missing image");
        Check.True(ShaderWriter.Write([Red.With("c", node => node with { Kind = NodeKinds.Surface })]).Notes.Single().Contains("can't take a surface", StringComparison.Ordinal), "a surface as a color");
        var many = Enumerable.Range(0, ShaderWriter.MostImages + 1).Select(place => new ShaderNode($"i{place}", "image") { Type = Wire.Color, Inputs = [new NodeInput("file") { Image = $"{place}.png" }] }).ToArray();
        var adds = many.Select((node, place) => new ShaderNode($"a{place}", "add") { Type = Wire.Color, Inputs = [new NodeInput("in1") { From = node.Id }, new NodeInput("in2") { From = place == 0 ? node.Id : $"a{place - 1}" }] });
        var written = ShaderWriter.Write([new ShaderNetwork("n", "N", [Red.Nodes[0], Red.Nodes[1] with { Inputs = [new NodeInput("base_color") { From = $"a{many.Length - 1}" }] }, .. many, .. adds])]);
        Check.Equal((ShaderWriter.MostImages, 1), (written.Images.Count, written.Notes.Count), "too many images");
        return Task.CompletedTask;
    }

    private static Task Steps()
    {
        Check.True(ShaderWriter.Write([ShaderWriter.Showing(Red, "c")]).Text.Contains("n_seen(", StringComparison.Ordinal), "a color as light");
        Check.True(!ShaderWriter.Write([ShaderWriter.Showing(Red, "s")]).Text.Contains("n_seen(", StringComparison.Ordinal), "a surface as it is");
        Check.True(ShaderWriter.Write([ShaderWriter.Showing(ReadyMade.AsInFile, "gone")]).Text.Contains("return own;", StringComparison.Ordinal), "nothing to show");
        return Task.CompletedTask;
    }

    private static Task Stages()
    {
        var text = ShaderWriter.Write([Red, Red]).Text;
        Check.True(text.Contains("stage1(spot, stage0(spot, own))", StringComparison.Ordinal), "one after the other");
        Check.True(ShaderWriter.Write([Red, Red]).Values.Select(value => value.Name).Distinct().Count() == 2 * ShaderWriter.Write([Red]).Values.Count, "with values of their own");
        return Task.CompletedTask;
    }

    private static Task ReadyOnes()
    {
        Check.Equal(ReadyMade.All.Count, ReadyMade.All.Select(material => material.Id).Distinct().Count(), "one of each");
        foreach (var material in ReadyMade.All)
        {
            Check.Equal(string.Empty, string.Join(" ", ShaderWriter.Write([material]).Notes), material.Name);
            foreach (var node in material.Nodes)
            {
                var kind = NodeKinds.Find(node.Kind)!;
                Check.True(node.Inputs.All(input => kind.Find(input.Name) is not null && (input.From is null || material.Find(input.From) is not null)), $"{material.Name}: {node.Kind}");
                Check.True(node.Type is not { } type || kind.Types.Contains(type), $"{material.Name}: the type of {node.Kind}");
                Check.True(material.Needs(material.Result!.Id, node.Id), $"{material.Name}: {node.Kind} is of use");
            }
        }

        return Task.CompletedTask;
    }

    private static Task Arranges()
    {
        foreach (var material in ReadyMade.All)
        {
            var nodes = NodeLayout.Arrange(material).Nodes;
            foreach (var node in nodes)
            {
                Check.True(node.Inputs.All(input => input.From is not { } from || nodes.Single(other => other.Id == from).X < node.X), $"{material.Name}: wires go to the right");
                Check.True(nodes.Where(other => other.X == node.X && other.Y > node.Y).All(other => other.Y >= node.Y + NodeLayout.HeightOf(node)), $"{material.Name}: {node.Id} has room");
            }
        }

        return Task.CompletedTask;
    }

    private static Task Everywhere()
    {
        var look = new Look { Material = Red };
        var shot = new Shot("1", "One", Viewpoint.Default) { Looks = new ShotLooks(look, new Dictionary<string, Look>(), [], new Dictionary<string, Look>()) };
        var scene = Scene(Pot("a", look), Pot("b")) with { Look = look, GroupLooks = new Dictionary<string, Look> { ["g"] = look }, Rules = [new LookRule("r", "a", look)], Shots = [shot] };
        var blue = Red.With("c", node => node.With("value", new NodeInput("value") { Value = [0, 0, 1] }));
        var changed = scene.WithMaterial("red", blue);
        Check.True(new[] { changed.Look, changed.GroupLooks["g"], changed.Rules[0].Look, changed.Pieces[0].Look }.All(other => other.Material == blue), "in the scene");
        Check.True(changed.Pieces[1].Look.Material is null, "not where there was none");
        Check.Equal(Red, changed.Shots[0].Looks!.Look.Material, "what a shot has for itself stays");
        Check.Equal(1, changed.Materials.Count, "listed once");
        return Task.CompletedTask;
    }

    private static Task Narrower()
    {
        var look = new Look { Material = Red, Gloss = 0.5f }.Over(new Look { Material = Marble, Paint = "ff0000" });
        Check.Equal((Red, 0.5f, "ff0000"), (look.Material!, look.Gloss!.Value, look.Paint!), "the narrower material with the wider paint");
        Check.Equal(ReadyMade.AsInFile, new Look { Material = ReadyMade.AsInFile }.Over(new Look { Material = Marble }).Material, "back to the file");
        return Task.CompletedTask;
    }

    private static Task Wires()
    {
        var (network, id) = NetworkEdits.Add(Red, NodeKinds.Find("noise3d")!, 0, 0)!.Value;
        Check.Equal(id, NetworkEdits.Connect(network, id, "out", "s", "coat")!.Find("s")!.Find("coat")!.From, "a number");
        Check.Equal(null, NetworkEdits.Connect(network, id, "out", "s", "coat")!.Find("s")!.Find("coat")!.Output, "the usual output isn't named");
        Check.Equal("c", network.Find("s")!.Find("base_color")!.From, "as it was");
        Check.Equal(id, NetworkEdits.Connect(network, id, "out", "s", "base_color")!.Find("s")!.Find("base_color")!.From, "in place of another");
        Check.True(NetworkEdits.Connect(network, "s", "out", id, "position") is null, "a surface isn't a point");
        Check.True(NetworkEdits.Connect(network, id, "gone", "s", "coat") is null && NetworkEdits.Connect(network, id, "out", "s", "gone") is null && NetworkEdits.Connect(network, "gone", null, "s", "coat") is null, "nothing there");
        Check.True(NetworkEdits.Connect(network, id, "out", id, "amplitude") is null, "to itself");
        Check.True(NetworkEdits.Connect(network, id, "out", id, "octaves") is null, "a fixed choice");
        var three = NetworkEdits.Connect(NetworkEdits.Add(network, NodeKinds.Find("add")!, 0, 0)!.Value.Network, "add1", "out", id, "position")!;
        Check.True(NetworkEdits.Connect(three, id, "out", "add1", "in1") is null, "a circle");
        return Task.CompletedTask;
    }

    private static Task Unwires()
    {
        var gray = Red.With("s", node => node.With("coat", new NodeInput("coat") { Value = [0.3f] }));
        var wired = NetworkEdits.Connect(gray, "c", "out", "s", "coat")!;
        Check.Equal("c", wired.Find("s")!.Find("coat")!.From, "wired");
        Check.Equal(gray, NetworkEdits.Disconnect(wired, "s", "coat"), "the value is back");
        Check.True(NetworkEdits.Disconnect(gray, "s", "base_color").Find("s")!.Find("base_color") is null, "none was there");
        return Task.CompletedTask;
    }

    private static Task Usual()
    {
        var surface = NodeKinds.Find(NodeKinds.Surface)!;
        var node = NetworkEdits.Set(Red.Find("s")!, surface.Find("base_color")!, [0.8f, 0.8f, 0.8f]);
        Check.True(node.Find("base_color") is null, "the usual color");
        Check.True(NetworkEdits.Set(node, surface.Find("base_color")!, [0.8f, 0.8f, 0.7f]).Find("base_color") is not null, "another color");
        Check.True(NetworkEdits.ValueOf(node, surface.Find("base_color")!).SequenceEqual([0.8f, 0.8f, 0.8f]), "one number for all three");
        Check.True(NetworkEdits.ValueOf(node, surface.Find("metalness")!).SequenceEqual([0f]), "one number");
        return Task.CompletedTask;
    }

    private static Task Copies()
    {
        var marble = Marble;
        var (network, ids) = NetworkEdits.Duplicate(marble, marble.Nodes.Select(node => node.Id).ToHashSet(), 20)!.Value;
        Check.Equal((marble.Nodes.Count * 2) - 1, network.Nodes.Count, "all but the result");
        Check.True(network.IsValid && ids.All(id => network.Find(id)!.Inputs.All(input => input.From is null || ids.Contains(input.From))), "wired among themselves");
        var alone = NetworkEdits.Duplicate(Red, new HashSet<string> { "s" }, 20)!.Value;
        Check.Equal("c", alone.Network.Find(alone.Ids[0])!.Find("base_color")!.From, "wired to what others make");
        var pasted = NetworkEdits.Paste(ReadyMade.AsInFile, [Red.Find("s")!], 0, 0)!.Value;
        Check.Equal(0, pasted.Network.Find(pasted.Ids[0])!.Inputs.Count, "without what isn't there");
        Check.True(NetworkEdits.Duplicate(Red, new HashSet<string> { "m" }, 20) is null, "the result is there once");
        var full = Red with { Nodes = [.. Red.Nodes, .. Enumerable.Range(0, ShaderNetwork.MostNodes - 3).Select(number => new ShaderNode($"x{number}", "mix"))] };
        Check.True(NetworkEdits.Add(full, NodeKinds.Find("mix")!, 0, 0) is null && NetworkEdits.Duplicate(full, new HashSet<string> { "c" }, 1) is null, "no more than fit");
        return Task.CompletedTask;
    }

    private static Task LetGo()
    {
        Check.Equal("position", NetworkEdits.InputFor(NodeKinds.Find("noise3d")!, Wire.Vector)!.Name, "a point");
        Check.Equal("fg", NetworkEdits.InputFor(NodeKinds.Find("mix")!, Wire.Color)!.Name, "a color");
        Check.Equal("surfaceshader", NetworkEdits.InputFor(NodeKinds.Find(NodeKinds.Material)!, Wire.Surface)!.Name, "a surface");
        Check.True(NetworkEdits.InputFor(NodeKinds.Find("noise3d")!, Wire.Surface) is null && NetworkEdits.OutputFor(NodeKinds.Find(NodeKinds.Surface)!, Wire.Number) is null, "a surface fits nowhere else");
        Check.Equal("roughness", NetworkEdits.OutputFor(NodeKinds.Find(NodeKinds.Own)!, Wire.Number)!.Name, "the output of the same type");
        foreach (var kind in NodeKinds.All)
        {
            foreach (var type in Enum.GetValues<Wire>())
            {
                var (network, id) = NetworkEdits.Add(Red with { Nodes = [new ShaderNode("from", type == Wire.Surface ? NodeKinds.Surface : "constant") { Type = type == Wire.Surface ? null : type }] }, kind, 0, 0, type)!.Value;
                Check.True(NetworkEdits.InputFor(kind, type) is not { } slot || NetworkEdits.Connect(network, "from", null, id, slot.Name) is not null, $"{type} to {kind.Name}");
            }
        }

        return Task.CompletedTask;
    }

    private static async Task Shelf()
    {
        await InFolder(async folder =>
        {
            var shelf = new MaterialShelf(Path.Combine(folder, "materials"));
            Check.Equal(0, shelf.List().Count, "empty at first");
            await shelf.KeepAsync(Red);
            await shelf.KeepAsync(Marble);
            await shelf.KeepAsync(Red with { Name = "Scarlet" });
            Check.Equal("Marble, Scarlet", string.Join(", ", shelf.List().Select(material => material.Name)), "by name");
            Check.Equal("Scarlet", shelf.Find("red")!.Name, "found");
            shelf.Forget("red");
            Check.True(shelf.Find("red") is null && shelf.Find("../red") is null, "forgotten");
            await Check.Throws<ArgumentException>(() => shelf.KeepAsync(Red with { Id = "../red" }), "only in its folder");
        });
    }

    private static async Task Unreadable()
    {
        await InFolder(async folder =>
        {
            var path = Path.Combine(folder, "red.json");
            await File.WriteAllTextAsync(path, """{"from":"a later version"}""");
            var shelf = new MaterialShelf(folder);
            await Check.Throws<IOException>(() => shelf.KeepAsync(Red), "isn't replaced");
            shelf.Forget("red");
            Check.Equal((0, """{"from":"a later version"}"""), (shelf.List().Count, await File.ReadAllTextAsync(path)), "stays");
        });
    }

    /// <summary>Godot takes the uniform where a function's own variable has the same name, and says nothing.</summary>
    private static Task ShaderNames()
    {
        var folder = Shaders();
        string Read(string name) => Comments().Replace(File.ReadAllText(Path.Combine(folder, name)), string.Empty);
        var included = new List<string> { "shape.gdshaderinc" };
        for (var place = 0; place < included.Count; place++)
        {
            included.AddRange(Includes().Matches(Read(included[place])).Select(match => match.Groups[1].Value).Except(included).ToArray());
        }

        var uniforms = included.SelectMany(name => Uniforms().Matches(Read(name))).Select(match => match.Groups[1].Value).ToHashSet();
        Check.True(new[] { "roughness", "metal", "own_light" }.All(uniforms.Contains), "the uniforms are found");
        foreach (var name in new[] { "network.gdshaderinc", "noise.gdshaderinc" })
        {
            var text = Structs().Replace(Read(name), string.Empty);
            Check.Equal(string.Empty, string.Join(", ", Variables().Matches(text).Select(match => match.Groups[1].Value).Where(uniforms.Contains).Distinct()), name);
        }

        return Task.CompletedTask;
    }

    private static Task ToldApart()
    {
        var blue = Red.With("c", node => node.With("value", new NodeInput("value") { Value = [1, 1, 0] }));
        Check.True(Red.GetHashCode() != blue.GetHashCode() && Red != blue, "another color");
        Check.Equal(blue, ShaderNetwork.Read(blue.Write())!, "a changed one comes back as it was");
        Check.True(!Red.DependsOnScene && ReadyMade.All.Single(material => material.Name == "Snow on top").DependsOnScene, "whether it goes by the scene");
        return Task.CompletedTask;
    }

    private static Task NotThere()
    {
        var scene = Scene(Pot("a"));
        scene = scene with { Shots = [scene.Shots[0] with { Looks = new ShotLooks(new Look { Material = Red }, new Dictionary<string, Look>(), [], new Dictionary<string, Look>()) }] };
        Check.Equal(1, scene.Materials.Count, "a shot has it for itself");
        Check.True(ReferenceEquals(scene, scene.WithMaterial("red", Marble)), "nothing to undo");
        return Task.CompletedTask;
    }

    private static Task Once()
    {
        var written = ShaderWriter.Write([Apart]);
        Check.Equal(written.Values.Count, written.Values.Select(value => value.Name).Distinct().Count(), "each value is there once");
        Check.True(written.Text.Contains("#define SOLID\n", StringComparison.Ordinal), "nothing shines through an object whose file doesn't say so");
        return Task.CompletedTask;
    }

    private static ShaderNetwork Apart => new("apart", "Apart", [
        new ShaderNode("m", NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = "s" }] },
        new ShaderNode("s", NodeKinds.Surface) { Inputs = [new NodeInput("metalness") { From = "p", Output = "outr" }, new NodeInput("specular_roughness") { From = "p", Output = "outg" }, new NodeInput("opacity") { Value = [0.5f] }] },
        new ShaderNode("p", "separate3"),
    ]);

    private static Task FromFile()
    {
        var home = ShaderWriter.Write([Marble, Red], fromFile: true, hasHome: true).Text;
        Check.True(home.Contains("#define FILE_HOME\n", StringComparison.Ordinal) && home.Contains("stage0(n_in_file(spot), own)", StringComparison.Ordinal), "its points are those of the file");
        Check.True(home.Contains("stage1(spot, ", StringComparison.Ordinal), "one that was chosen here goes by the object");
        Check.True(!ShaderWriter.Write([Marble]).Text.Contains("n_in_file(spot)", StringComparison.Ordinal), "only then");
        Check.True(ShaderWriter.Write([Marble]).ForImages.Text.Contains("#define BAKE\n", StringComparison.Ordinal), "for images");
        return Task.CompletedTask;
    }

    private static Task ImageNames()
    {
        var wood = Red.With("c", node => node with { Kind = "image", Inputs = [new NodeInput("file") { Image = "a.png" }] });
        Check.Equal("b.png", wood.WithImages(new Dictionary<string, string?> { ["a.png"] = "b.png" }).Find("c")!.Find("file")!.Image, "another name");
        Check.Equal(0, wood.WithImages(new Dictionary<string, string?> { ["a.png"] = null }).Find("c")!.Inputs.Count, "one that is gone");
        return Task.CompletedTask;
    }

    private static async Task InGodot(string godot)
    {
        await InFolder(async folder =>
        {
            Directory.CreateDirectory(Path.Combine(folder, "shaders"));
            foreach (var file in Directory.EnumerateFiles(Shaders(), "*.gdshader*").Where(file => !file.EndsWith(".uid", StringComparison.Ordinal)))
            {
                File.Copy(file, Path.Combine(folder, "shaders", Path.GetFileName(file)));
            }

            await File.WriteAllTextAsync(Path.Combine(folder, "project.godot"), "config_version=5\n");
            File.Copy(Path.Combine(Shaders(), "..", "tests", "shaders", "check.gd"), Path.Combine(folder, "check.gd"));
            var count = 0;
            foreach (var (name, network) in Cases())
            {
                var written = ShaderWriter.Write([network, Red], hasBumps: count % 2 == 0, hasExtras: count % 3 == 0);
                Check.Equal(string.Empty, string.Join(" ", written.Notes), name);
                await File.WriteAllTextAsync(Path.Combine(folder, $"{name}.gdshader"), written.Text.Replace("stage1(spot, stage0(spot, own))", "stage0(spot, stage1(spot, own))", StringComparison.Ordinal));
                count++;
            }

            foreach (var material in ReadyMade.All)
            {
                // As it is in a file that the object came from, and drawn as images for one.
                await File.WriteAllTextAsync(Path.Combine(folder, $"{material.Id}-file.gdshader"), ShaderWriter.Write([material, Red], fromFile: true, hasHome: true).Text);
                await File.WriteAllTextAsync(Path.Combine(folder, $"{material.Id}-images.gdshader"), ShaderWriter.Write([material], hasBumps: true, hasExtras: true).ForImages.Text);
                count += 2;
            }

            using var process = Process.Start(new ProcessStartInfo(godot, ["--headless", "--path", folder, "--script", "check.gd"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var (said, wrong) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync();
            var lines = (await said).Split('\n');
            var bad = lines.Where(line => line.StartsWith("bad ", StringComparison.Ordinal)).ToArray();
            Check.True(bad.Length == 0, $"{string.Join(", ", bad)}\n{string.Join('\n', (await wrong).Split('\n').Where(line => line.Contains("SHADER ERROR", StringComparison.Ordinal)).Distinct().Take(20))}");
            Check.Equal(count, lines.Count(line => line.StartsWith("good ", StringComparison.Ordinal)), "all were looked at");
        });
    }

    /// <summary>Every output of every kind of node with each type, some in one shader, once with their usual values and once wired to each other type.</summary>
    private static IEnumerable<(string Name, ShaderNetwork Network)> Cases()
    {
        foreach (var material in ReadyMade.All)
        {
            yield return (material.Id, material);
        }

        yield return ("apart", Apart);

        var sources = new ShaderNode[] { new("t", "noise3d") { Type = Wire.Color }, new("f", "worleynoise2d"), new("p", "combine2"), new("v", "position") };
        foreach (var from in sources.Select(source => source.Id).Prepend(null))
        {
            var number = 0;
            foreach (var some in NodeKinds.All.SelectMany(kind => (kind.Types.Count == 0 ? [null] : kind.Types.Select(type => (Wire?)type)).SelectMany(type => kind.Outputs.Select(output => (Kind: kind, Type: type, Output: output)))).Chunk(12))
            {
                var nodes = new List<ShaderNode>(sources);
                var sum = "v";
                foreach (var (kind, type, output) in some)
                {
                    var node = new ShaderNode($"n{nodes.Count}", kind.Name)
                    {
                        Type = type,
                        Inputs = kind.Inputs.Where(slot => slot.IsImage || (from is not null && !slot.IsFixed && slot.Type != Wire.Surface))
                            .Select(slot => slot.IsImage ? new NodeInput(slot.Name) { Image = "x.png" } : new NodeInput(slot.Name) { From = from }).ToArray(),
                    };
                    nodes.Add(node);
                    var add = new ShaderNode($"s{nodes.Count}", "mix_surface") { Inputs = [new NodeInput("fg") { From = node.Id, Output = output.Name }, new NodeInput("bg") { From = sum }] };
                    nodes.Add(add);
                    sum = add.Id;
                }

                yield return ($"{from ?? "usual"}-{number++}", new ShaderNetwork("n", "N", [new ShaderNode("m", NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = sum }] }, .. nodes]));
            }
        }
    }

    internal static string Shaders()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (Directory.Exists(Path.Combine(folder.FullName, "shaders")) && File.Exists(Path.Combine(folder.FullName, "project.godot")))
            {
                return Path.Combine(folder.FullName, "shaders");
            }
        }

        throw new DirectoryNotFoundException("The shaders of the app aren't above the tests.");
    }

    private static async Task InFolder(Func<string, Task> action)
    {
        var folder = Directory.CreateTempSubdirectory("pixapillars-shading-").FullName;
        try
        {
            await action(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [GeneratedRegex("^#include \"(?:res://shaders/)?(\\w+\\.gdshaderinc)\"", RegexOptions.Multiline)]
    private static partial Regex Includes();

    [GeneratedRegex(@"(?<!:)//.*")]
    private static partial Regex Comments();

    [GeneratedRegex(@"^uniform \w+ (\w+)", RegexOptions.Multiline)]
    private static partial Regex Uniforms();

    [GeneratedRegex(@"^struct \w+ \{.*?^\};", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Structs();

    [GeneratedRegex(@"\b(?:float|int|uint|bool|vec[234]|mat[234]|[iu]vec[234]|Spot|Made)\s+(\w+)\s*(?=[,)=;\[])")]
    private static partial Regex Variables();
}
