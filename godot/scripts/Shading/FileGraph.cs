using System.Globalization;
using System.Numerics;
using Pixapillars.Scenes;

namespace Pixapillars.Shading;

/// <summary>What an input of a node in a file has: numbers, a word, an image, or what another node makes.</summary>
/// <param name="Name">The input, as MaterialX calls it.</param>
/// <param name="Type">Its type, as MaterialX calls it.</param>
public sealed record FileInput(string Name, string Type)
{
    public IReadOnlyList<float>? Numbers { get; init; }

    /// <summary>For what isn't made of fractions: a choice, a whole number, or yes and no.</summary>
    public string? Word { get; init; }

    public string? Image { get; init; }

    /// <summary>Whether the image holds colors as screens have them.</summary>
    public bool IsForScreens { get; init; }

    public string? From { get; init; }

    public string Output { get; init; } = "out";

    /// <summary>An input of the whole material that has its value, since that depends on the object.</summary>
    public string? Given { get; init; }
}

/// <summary>A node as files have it.</summary>
/// <param name="Name">Its name, of letters, digits and underscores.</param>
/// <param name="Category">What it does.</param>
/// <param name="Type">What its only output is, or "multioutput".</param>
/// <param name="Definition">What USD calls it.</param>
/// <param name="Outputs">What comes out of it.</param>
public sealed record FileNode(string Name, string Category, string Type, string Definition, IReadOnlyList<FileInput> Inputs, IReadOnlyList<(string Name, string Type)> Outputs)
{
    /// <summary>The node of the app that it stands for, or null when it is only between two others.</summary>
    public ShaderNode? Origin { get; init; }

    /// <summary>
    /// The output of "what the object has of its own" that it stands for. Other programs see a gray one, and the app finds its own again.
    /// </summary>
    public string? Own { get; init; }

    public bool IsSurface => Type == FileGraph.SurfaceType;

    /// <summary>Whether it says what the app does by itself between two nodes, so that the app needn't show it.</summary>
    public bool IsBetween => Origin is null && Own is null && Category is "separate2" or "separate3" or "luminance";
}

/// <summary>What the material of an object is made of in a file, and which node is its surface.</summary>
/// <param name="Notes">What other programs won't show as the app does.</param>
public sealed record FileGraph(string Name, IReadOnlyList<FileNode> Nodes, string Surface, IReadOnlyList<string> Notes)
{
    public const string SurfaceType = "surfaceshader";

    /// <summary>The images that are used.</summary>
    public IEnumerable<string> Images => Nodes.SelectMany(node => node.Inputs).Select(input => input.Image).OfType<string>().Distinct();

    /// <summary>What an object is measured by, when it isn't by itself as the app has it: three rows and a shift.</summary>
    public const string InObject = "object";

    public const string InScene = "scene";

    /// <summary>The names of a turn with a size, of the shift that follows it, and of the turn for which way a surface faces, among the inputs of the material.</summary>
    public static IReadOnlyList<string> Rows { get; } = ["x", "y", "z", "shift", "nx", "ny", "nz"];
}

/// <summary>What is known of an object when its material is written.</summary>
public sealed record FileObject
{
    /// <summary>The surface it has of its own, for networks that build on it.</summary>
    public UsdSurface? Own { get; init; }

    /// <summary>
    /// Whether something else puts in later what the object has of its own. Then all parts of that are said, each by a node that is named for it.
    /// </summary>
    public bool IsOwnLater { get; init; }

    /// <summary>
    /// Whether the material has inputs that say how the object is measured. Without them, points are as the file has them, which is
    /// right when the object stands on the origin and its longest edge is 1.
    /// </summary>
    public bool IsMeasured { get; init; }

    /// <summary>Whether the world of the file has other axes than the app's, or could have.</summary>
    public bool IsTurned { get; init; }

    /// <summary>What the look changes on top of the network.</summary>
    public Look? Look { get; init; }
}

/// <summary>
/// Turns networks into nodes as files have them. What the app does by itself, such as making a color of a number, needs a node there.
/// </summary>
public static class FileGraphs
{
    /// <summary>As the shaders of the app have it: smoother than this, a sun is a blinding dot.</summary>
    private const float Smoothest = 0.14f;

    /// <summary>These can't work with colors in MaterialX, but with vectors.</summary>
    private static readonly HashSet<string> OnlyVectors = new(StringComparer.Ordinal) { "sin", "cos", "sqrt", "exp", "ln" };

    /// <summary>Their usual value is another one here, so it is always written.</summary>
    private static readonly HashSet<(string Kind, string Input)> Always = [("triplanarprojection", "blend"), ("ln", "in")];

    public static FileGraph Of(ShaderNetwork network, FileObject about) => new Builder(network, about).Build();

    /// <summary>A name as files take it.</summary>
    public static string Identifier(string name)
    {
        var plain = string.Concat(name.Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '_')).Trim('_');
        return plain.Length == 0 ? "Unnamed" : char.IsAsciiDigit(plain[0]) ? $"_{plain}" : plain;
    }

    internal static string TypeOf(Wire wire) => wire switch
    {
        Wire.Number => "float",
        Wire.Place => "vector2",
        Wire.Vector => "vector3",
        Wire.Color => "color3",
        _ => FileGraph.SurfaceType,
    };

    private static int SizeOf(string type) => type switch { "float" => 1, "vector2" => 2, _ => 3 };

    /// <summary>What goes from one node to another: numbers that are known already, or an output.</summary>
    private sealed record Term(string Type)
    {
        public IReadOnlyList<float>? Numbers { get; init; }

        public string? Node { get; init; }

        public string Output { get; init; } = "out";

        public string? Given { get; init; }

        public static Term Of(string type, params float[] numbers) => new(type) { Numbers = Fill(numbers, SizeOf(type)) };

        /// <summary>One number counts for all.</summary>
        public static float[] Fill(IReadOnlyList<float> numbers, int size) =>
            Enumerable.Range(0, size).Select(place => numbers.Count == 0 ? 0 : numbers.Count == 1 ? numbers[0] : place < numbers.Count ? numbers[place] : 0).ToArray();

        public FileInput To(string input) => new(input, Type) { Numbers = Numbers, From = Node, Output = Output, Given = Given };
    }

    private sealed class Builder(ShaderNetwork network, FileObject about)
    {
        private readonly Dictionary<string, ShaderNode> _nodes = network.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        private readonly List<FileNode> _made = [];
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _same = new(StringComparer.Ordinal);
        private readonly Dictionary<string, FileNode> _known = new(StringComparer.Ordinal);
        private readonly HashSet<string> _busy = new(StringComparer.Ordinal);
        private readonly List<string> _notes = [];
        private Term? _own;

        public FileGraph Build()
        {
            var name = Identifier(network.Name);
            _names.Add(name);
            var surface = network.Result?.Find("surfaceshader")?.From is { } from && Make(from, network.Result.Find("surfaceshader")!.Output) is { } made ? Convert(made, FileGraph.SurfaceType) : OwnSurface();
            var used = network.Essence().Nodes.Count;
            if (network.Nodes.Count > used)
            {
                _notes.Add("Nodes that nothing uses are left out.");
            }

            return new FileGraph(name, _made, surface.Node!, [.. _notes.Distinct()]);
        }

        // The network

        private Term? Make(string id, string? wanted)
        {
            if (!_nodes.TryGetValue(id, out var node))
            {
                return null;
            }

            if (NodeKinds.Find(node.Kind) is not { } kind || kind.Output(wanted) is not { } output)
            {
                _notes.Add($"“{node.Label ?? node.Kind}” isn't known here and is left out.");
                return null;
            }

            if (kind.Name == NodeKinds.Own)
            {
                return OwnPart(output.Name);
            }

            if (!_busy.Add(id))
            {
                return null;
            }

            try
            {
                return Translate(node, kind, output);
            }
            finally
            {
                _busy.Remove(id);
            }
        }

        private Term? Translate(ShaderNode node, NodeKind kind, NodeOutput output)
        {
            var works = kind.TypeOf(node);
            var type = OnlyVectors.Contains(kind.Name) && works == Wire.Color ? "vector3" : TypeOf(works);
            var made = output.Type is { } always ? TypeOf(always) : type;
            if (_known.TryGetValue(node.Id, out var known))
            {
                return AsMeant(new Term(made) { Node = known.Name, Output = output.Name });
            }

            // What counts as a color here also does where one number is wanted of it.
            Term AsMeant(Term term) => works == Wire.Color && term.Type == "vector3" && output.Type is null ? Convert(term, "color3") : term;

            if (about.IsMeasured && kind.Name is ("position" or "normal"))
            {
                return Measured(kind.Name, node.Find("space")?.Value is [>= 0.5f, ..] ? FileGraph.InScene : FileGraph.InObject);
            }

            var inputs = new List<FileInput>();
            foreach (var slot in kind.Inputs)
            {
                if (slot.IsImage)
                {
                    if ((node.Find(slot.Name) ?? node.Inputs.FirstOrDefault(input => input.Image is not null))?.Image is not { } image)
                    {
                        _notes.Add($"“{node.Label ?? kind.Label}” has no image.");
                        return Term.Of(made, 0);
                    }

                    inputs.Add(new FileInput(slot.Name, "filename") { Image = image, IsForScreens = works == Wire.Color && Path.GetExtension(image).ToLowerInvariant() is not (".exr" or ".hdr") });
                }
                else if (Read(node, kind, slot, slot.Type is { } own ? TypeOf(own) : type) is { } input)
                {
                    inputs.Add(input);
                }
            }

            if (kind.Name == NodeKinds.Surface)
            {
                inputs = Under(inputs);
            }

            if (kind.Name == "triplanarprojection")
            {
                // The app has the sides as MaterialX has them where Y points up. As usual that is Z.
                inputs.Add(new FileInput("upaxis", "integer") { Word = "1" });
                if (about.IsMeasured)
                {
                    inputs.Add(Measured("normal", FileGraph.InObject).To("normal"));
                }
            }

            var category = kind.Name == "mix_surface" ? "mix" : kind.Name;
            var outputs = kind.Outputs.Select(entry => (entry.Name, entry.Type is { } fixedType ? TypeOf(fixedType) : type)).ToArray();
            var definition = kind.Name switch
            {
                "normalmap" => "ND_normalmap_float",
                "dotproduct" or "magnitude" => $"ND_{category}_{type}",
                "separate2" => "ND_separate2_vector2",
                "separate3" => "ND_separate3_color3",
                _ => $"ND_{category}_{outputs[0].Item2}",
            };
            var file = Add(new FileNode(Identifier(node.Label ?? node.Id), category, outputs.Length > 1 ? "multioutput" : outputs[0].Item2, definition, inputs, outputs) { Origin = node });
            _known[node.Id] = file;
            return AsMeant(new Term(made) { Node = file.Name, Output = output.Name });
        }

        /// <summary>What an input has, or null when it is the usual that other programs have too.</summary>
        private FileInput? Read(ShaderNode node, NodeKind kind, NodeSlot slot, string type)
        {
            var input = node.Find(slot.Name);
            if (slot.IsFixed)
            {
                if (input?.Value is not [var number, ..])
                {
                    return null;
                }

                var choice = (int)Math.Clamp(MathF.Round(number), slot.Low, slot.Choices?.Count - 1 ?? slot.High);
                return slot.Name switch
                {
                    "space" => new FileInput(slot.Name, "string") { Word = choice == 1 ? "world" : "object" },
                    "invert" or "staggered" => new FileInput(slot.Name, "boolean") { Word = choice == 1 ? "true" : "false" },
                    _ => new FileInput(slot.Name, "integer") { Word = choice.ToString(CultureInfo.InvariantCulture) },
                };
            }

            if (type == "color3" && slot.Name == "amplitude")
            {
                // What makes patterns stronger is a vector there, also for colors.
                type = "vector3";
            }

            if (input?.From is { } from && Make(from, input.Output) is { } made && (made.Type != FileGraph.SurfaceType || type == FileGraph.SurfaceType))
            {
                if (about.IsTurned && IsOfFile(from, input.Output))
                {
                    return (slot.Given == Given.Normal ? made : Convert(Forth(made), type)).To(slot.Name);
                }

                return (about.IsTurned && slot.Given == Given.Normal ? Back(Convert(made, type)) : Convert(made, type)).To(slot.Name);
            }

            if (type == FileGraph.SurfaceType)
            {
                return OwnSurface().To(slot.Name);
            }

            if (slot.Given != Given.Nothing && input?.Value is null)
            {
                return slot.Given switch
                {
                    Given.Point when about.IsMeasured => Measured("position", FileGraph.InObject).To(slot.Name),
                    Given.Normal when about.IsOwnLater => OwnPart("normal").To(slot.Name),
                    Given.Normal when OwnBumps() is { } bumps => bumps.To(slot.Name),
                    _ => null,
                };
            }

            return input?.Value is { } value ? (about.IsTurned && slot.Given == Given.Normal ? Back(Term.Of(type, [.. value])) : Term.Of(type, [.. value])).To(slot.Name)
                : Always.Contains((kind.Name, slot.Name)) ? Term.Of(type, slot.Usual).To(slot.Name)
                : null;
        }

        // Between nodes

        private Term Convert(Term term, string type)
        {
            if (term.Type == type)
            {
                return term;
            }

            if (type == FileGraph.SurfaceType)
            {
                // Seen as it is, whatever light there is.
                return Surface(
                [
                    Term.Of("float", 0).To("base"), Term.Of("float", 0).To("specular"), Term.Of("float", 1).To("emission"), Convert(term, "color3").To("emission_color"),
                ]);
            }

            if (term.Numbers is { } numbers)
            {
                return type == "float" ? Term.Of(type, term.Type == "color3" ? Luminance(numbers) : numbers[0]) : Term.Of(type, [.. numbers]);
            }

            if (type == "float")
            {
                return term.Type switch
                {
                    "color3" => Part(Node("luminance", "color3", term.To("in")), 0),
                    _ => Part(term, 0),
                };
            }

            return Named($"ND_convert_{term.Type}_{type}", "convert", type, term.To("in"));
        }

        private static float Luminance(IReadOnlyList<float> color) => (color[0] * 0.2722287f) + (color[1] * 0.6740818f) + (color[2] * 0.0536895f);

        /// <summary>One of the numbers of a vector or color.</summary>
        private Term Part(Term term, int place)
        {
            if (term.Numbers is { } numbers)
            {
                return Term.Of("float", numbers[place]);
            }

            var parts = term.Type switch { "vector2" => new[] { "outx", "outy" }, "color3" => ["outr", "outg", "outb"], _ => ["outx", "outy", "outz"] };
            var node = Add(new FileNode("Parts", parts.Length == 2 ? "separate2" : "separate3", "multioutput", $"ND_separate{parts.Length}_{term.Type}", [term.To("in")], parts.Select(part => (part, "float")).ToArray()));
            return new Term("float") { Node = node.Name, Output = parts[place] };
        }

        private Term Node(string category, string type, params FileInput[] inputs) => Named($"ND_{category}_{type}", category, type, inputs);

        private Term Named(string definition, string category, string type, params FileInput[] inputs) =>
            new(type) { Node = Add(new FileNode(Identifier(category), category, type, definition, inputs, [("out", type)])).Name };

        private Term Multiply(Term one, Term other) => (one.Numbers, other.Numbers) switch
        {
            ({ } a, { } b) => Term.Of(one.Type, a.Zip(b, (x, y) => x * y).ToArray()),
            (_, { } b) when b.All(number => number == 1) => one,
            ({ } a, _) when a.All(number => number == 1) => other,
            _ => Node("multiply", one.Type, one.To("in1"), other.To("in2")),
        };

        private Term Plus(Term one, Term other) => (one.Numbers, other.Numbers) switch
        {
            ({ } a, { } b) => Term.Of(one.Type, a.Zip(b, (x, y) => x + y).ToArray()),
            (_, { } b) when b.All(number => number == 0) => one,
            ({ } a, _) when a.All(number => number == 0) => other,
            _ => Node("add", one.Type, one.To("in1"), other.To("in2")),
        };

        private Term Within(Term term, float low, float high) => term.Numbers is { } numbers
            ? Term.Of(term.Type, numbers.Select(number => Math.Clamp(number, low, high)).ToArray())
            : Node("clamp", term.Type, term.To("in"), Term.Of(term.Type, low).To("low"), Term.Of(term.Type, high).To("high"));

        private Term Surface(List<FileInput> inputs) => new(FileGraph.SurfaceType)
        {
            Node = Add(new FileNode("Surface", NodeKinds.Surface, FileGraph.SurfaceType, "ND_standard_surface_surfaceshader", Under(inputs), [("out", FileGraph.SurfaceType)])).Name,
        };

        /// <summary>Adds a node, unless the very same is there. Those of the user stay apart.</summary>
        private FileNode Add(FileNode node)
        {
            var key = node.Origin is null ? $"{node.Definition}{node.Own}({string.Join(';', node.Inputs.Select(Key))})" : null;
            if (key is not null && _same.TryGetValue(key, out var there))
            {
                return _made.First(made => made.Name == there);
            }

            var name = node.Name;
            for (var number = 2; !_names.Add(name); number++)
            {
                name = $"{node.Name}_{number}";
            }

            var added = node with { Name = name };
            _made.Add(added);
            if (key is not null)
            {
                _same[key] = name;
            }

            return added;

            static string Key(FileInput input) => $"{input.Name}={string.Join(',', (input.Numbers ?? []).Select(number => number.ToString("R", CultureInfo.InvariantCulture)))}|{input.Word}|{input.Image}|{input.From}.{input.Output}|{input.Given}";
        }

        // The object

        /// <summary>
        /// A point or direction in the app's own measure. The three rows turn and size it, and the shift moves it to the middle of the
        /// object's foot.
        /// </summary>
        private Term Measured(string what, string space)
        {
            var raw = Node(what, "vector3", new FileInput("space", "string") { Word = space == FileGraph.InScene ? "world" : "object" });
            var rows = (what == "normal" ? FileGraph.Rows.Skip(4) : FileGraph.Rows.Take(3)).Select(row => Named("ND_dotproduct_vector3", "dotproduct", "float", raw.To("in1"), new Term("vector3") { Given = $"{space}_{row}" }.To("in2"))).ToArray();
            var turned = Node("combine3", "vector3", [.. rows.Select((row, place) => row.To($"in{place + 1}"))]);
            return what == "normal" ? Node("normalize", "vector3", turned.To("in")) : Node("add", "vector3", turned.To("in1"), new Term("vector3") { Given = $"{space}_{FileGraph.Rows[3]}" }.To("in2"));
        }

        /// <summary>A direction in the app's world as the file has it. That is the turn of the scene the other way round.</summary>
        private Term Back(Term direction)
        {
            var parts = FileGraph.Rows.Take(3).Select((row, place) => Node("multiply", "vector3", new Term("vector3") { Given = $"{FileGraph.InScene}_{row}" }.To("in1"), Convert(Part(direction, place), "vector3").To("in2"))).ToArray();
            return Node("normalize", "vector3", Node("add", "vector3", Node("add", "vector3", parts[0].To("in1"), parts[1].To("in2")).To("in1"), parts[2].To("in2")).To("in"));
        }

        /// <summary>A direction of the file as the app has it.</summary>
        private Term Forth(Term direction)
        {
            var rows = FileGraph.Rows.Skip(4).Select((row, place) => Named("ND_dotproduct_vector3", "dotproduct", "float", direction.To("in1"), new Term("vector3") { Given = $"{FileGraph.InScene}_{row}" }.To("in2")).To($"in{place + 1}"));
            return Node("normalize", "vector3", Node("combine3", "vector3", [.. rows]).To("in"));
        }

        /// <summary>Whether a node makes a direction as the file has it, which is right where the file wants one. All else is in the measure of the app.</summary>
        private bool IsOfFile(string id, string? output) => _nodes.TryGetValue(id, out var node) && (node.Kind is "bump" or "normalmap" || (node.Kind == NodeKinds.Own && NodeKinds.Find(node.Kind)!.Output(output)?.Name == "normal"));

        private Term OwnPart(string part)
        {
            if (part == "out")
            {
                return OwnSurface();
            }

            if (about.Own is not { } own)
            {
                if (!about.IsOwnLater)
                {
                    _notes.Add("Objects have colors of their own only in Pixapillars. They are gray in the file.");
                }

                return part switch
                {
                    "color" => Gray("color3", 0.8f),
                    "glow" => Gray("color3", 0),
                    "opacity" => Gray("color3", 1),
                    "roughness" => Gray("float", 0.5f),
                    "metalness" => Gray("float", 0),
                    _ => new Term("vector3") { Node = Add(new FileNode("Own_normal", "normal", "vector3", "ND_normal_vector3", [new FileInput("space", "string") { Word = "world" }], [("out", "vector3")]) { Own = part }).Name },
                };

                Term Gray(string type, float value) => new(type)
                {
                    Node = Add(new FileNode($"Own_{part}", "constant", type, $"ND_constant_{type}", [Term.Of(type, value).To("value")], [("out", type)]) { Own = part }).Name,
                };
            }

            return part switch
            {
                "color" => OwnColor(own),
                "roughness" => Multiply(own.Rough is { } rough ? Part(Image(rough, "vector3"), 1) : Term.Of("float", 1), Term.Of("float", own.Roughness)),
                "metalness" => Multiply(own.Rough is { } metal ? Part(Image(metal, "vector3"), 2) : Term.Of("float", 1), Term.Of("float", own.Metallic)),
                _ => OwnBumps() ?? Node("normal", "vector3", new FileInput("space", "string") { Word = "world" }),
            };
        }

        private Term OwnColor(UsdSurface own)
        {
            var tint = Color(own.Tint);
            var colors = own.Colors is { } file ? Image(file, "color3", isForScreens: true)
                : own.HasPointColors ? Node("geompropvalue", "color3", new FileInput("geomprop", "string") { Word = "displayColor" })
                : Term.Of("color3", 1);
            return Multiply(colors, tint);
        }

        private Term? OwnBumps() => about.Own is { Bumps: { } bumps } own
            ? Named("ND_normalmap_float", "normalmap", "vector3", Image(bumps, "vector3").To("in"), Term.Of("float", own.BumpDepth).To("scale"))
            : null;

        private Term OwnSurface()
        {
            if (_own is not null)
            {
                return _own;
            }

            if (about.IsOwnLater)
            {
                return _own = Surface(
                [
                    OwnPart("color").To("base_color"), OwnPart("roughness").To("specular_roughness"), OwnPart("metalness").To("metalness"), OwnPart("normal").To("normal"),
                    Term.Of("float", 1).To("emission"), OwnPart("glow").To("emission_color"), OwnPart("opacity").To("opacity"),
                ]);
            }

            if (about.Own is not { } own)
            {
                _notes.Add("Objects have colors of their own only in Pixapillars. They are gray in the file.");
                var gray = Under([Term.Of("color3", 0.8f).To("base_color"), Term.Of("float", 0.5f).To("specular_roughness")]);
                return _own = new Term(FileGraph.SurfaceType) { Node = Add(new FileNode("Own_surface", NodeKinds.Surface, FileGraph.SurfaceType, "ND_standard_surface_surfaceshader", gray, [("out", FileGraph.SurfaceType)]) { Own = "out" }).Name };
            }

            var inputs = new List<FileInput> { OwnPart("color").To("base_color"), OwnPart("roughness").To("specular_roughness"), OwnPart("metalness").To("metalness") };
            if (OwnBumps() is { } bumps)
            {
                inputs.Add(bumps.To("normal"));
            }

            if (own.ShineColor != Vector3.Zero)
            {
                inputs.Add(Term.Of("float", 1).To("emission"));
                inputs.Add(Multiply(own.Shine is { } shine ? Image(shine, "color3", isForScreens: true) : Term.Of("color3", 1), Color(own.ShineColor)).To("emission_color"));
            }

            if (own is { IsCutOut: true, Colors: { } holes })
            {
                var alpha = new Term("float")
                {
                    Node = Add(new FileNode("Parts", "separate4", "multioutput", "ND_separate4_color4", [Image(holes, "color4", isForScreens: true).To("in")], [("outr", "float"), ("outg", "float"), ("outb", "float"), ("outa", "float")])).Name,
                    Output = "outa",
                };
                var seen = own.Cut > 0
                    ? Node("ifgreater", "float", alpha.To("value1"), Term.Of("float", own.Cut).To("value2"), Term.Of("float", 1).To("in1"), Term.Of("float", 0).To("in2"))
                    : Multiply(alpha, Term.Of("float", own.Opacity));
                inputs.Add(Convert(seen, "color3").To("opacity"));
            }
            else if (own.Opacity < 1)
            {
                inputs.Add(Term.Of("color3", own.Opacity).To("opacity"));
            }

            return _own = Surface(inputs);
        }

        private Term Image(string file, string type, bool isForScreens = false)
        {
            var isEnding = about.Own is { Ends: true };
            var image = new FileInput("file", "filename") { Image = file, IsForScreens = isForScreens && Path.GetExtension(file).ToLowerInvariant() is not (".exr" or ".hdr") };
            return Node("image", type, isEnding ? [image, .. new[] { "uaddressmode", "vaddressmode" }.Select(side => new FileInput(side, "string") { Word = "clamp" })] : [image]);
        }

        private static Term Color(Vector3 color) => Term.Of("color3", color.X, color.Y, color.Z);

        // The look

        /// <summary>What a look changes on a surface, as the app does it: paint, gloss, metal, varnish and glow.</summary>
        private List<FileInput> Under(List<FileInput> inputs)
        {
            if (about.Look is not { } look)
            {
                return inputs;
            }

            Term Now(string name, string type, float usual) => inputs.Find(input => input.Name == name) is { } input
                ? new Term(input.Type) { Numbers = input.Numbers, Node = input.From, Output = input.Output, Given = input.Given }
                : Term.Of(type, usual);

            void Set(string name, Term term)
            {
                inputs.RemoveAll(input => input.Name == name);
                inputs.Add(term.To(name));
            }

            var cover = look.Paint is null ? 0 : look.Cover ?? 1;
            var glow = look.Glow ?? 0;
            if (cover > 0 || glow > 0)
            {
                var color = Multiply(Now("base_color", "color3", 0.8f), Convert(Now("base", "float", 1), "color3"));
                if (cover > 0)
                {
                    color = Plus(Multiply(color, Term.Of("color3", 1 - cover)), Color(Places.Linear(look.Paint!) * cover));
                    Set("base_color", color);
                    Set("base", Term.Of("float", 1));
                }

                if (glow > 0)
                {
                    var before = Multiply(Now("emission_color", "color3", 1), Convert(Now("emission", "float", 0), "color3"));
                    Set("emission_color", Plus(before, Multiply(color, Term.Of("color3", glow))));
                    Set("emission", Term.Of("float", 1));
                }
            }

            if (look.Gloss is { } gloss and not 0)
            {
                Set("specular_roughness", Within(Plus(Now("specular_roughness", "float", 0.2f), Term.Of("float", -gloss)), Smoothest, 1));
            }

            if (look.Metal is { } metal and not 0)
            {
                Set("metalness", Within(Plus(Now("metalness", "float", 0), Term.Of("float", metal)), 0, 1));
            }

            if (look.Varnish is { } varnish and > 0)
            {
                // The stronger of both is seen, with how smooth that one is.
                var (coat, rough) = (Now("coat", "float", 0), Now("coat_roughness", "float", 0.1f));
                var most = Term.Of("float", varnish);
                if (coat.Numbers is { } known)
                {
                    Set("coat", known[0] > varnish ? coat : most);
                    Set("coat_roughness", known[0] > varnish ? Within(rough, Smoothest, 1) : Term.Of("float", Smoothest));
                }
                else
                {
                    Set("coat", Node("max", "float", coat.To("in1"), most.To("in2")));
                    Set("coat_roughness", Node("ifgreater", "float", coat.To("value1"), most.To("value2"), Within(rough, Smoothest, 1).To("in1"), Term.Of("float", Smoothest).To("in2")));
                }
            }

            return inputs;
        }
    }
}
