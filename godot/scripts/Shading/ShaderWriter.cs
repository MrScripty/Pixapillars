using System.Globalization;
using System.Text;

namespace Pixapillars.Shading;

/// <summary>A number or several that a written shader is given, so that a change of it needs no new shader.</summary>
public sealed record ShaderValue(string Name, IReadOnlyList<float> Numbers);

/// <summary>An image that a written shader is given.</summary>
/// <param name="File">Its name among the textures of the gallery.</param>
/// <param name="IsColor">Whether it holds colors as screens have them, not numbers.</param>
public sealed record ShaderImage(string Name, string File, bool IsColor);

/// <summary>A network as a shader for Godot. Networks that differ only in values have the same <see cref="Text"/>.</summary>
/// <param name="Notes">What was passed over, for the user.</param>
public sealed record WrittenShader(string Text, IReadOnlyList<ShaderValue> Values, IReadOnlyList<ShaderImage> Images, IReadOnlyList<string> Notes)
{
    internal const string Start = "#define NETWORK\n";

    /// <summary>The same for drawing the surface as images for files.</summary>
    public WrittenShader ForImages => this with { Text = Text.Replace(Start, $"{Start}#define BAKE\n", StringComparison.Ordinal) };
}

/// <summary>Writes networks as shaders.</summary>
public static class ShaderWriter
{
    /// <summary>More images than this at once can't be counted on by all graphics cards.</summary>
    public const int MostImages = 10;

    /// <summary>
    /// Writes a shader for objects.
    /// </summary>
    /// <param name="stages">Networks that follow each other. For each, the object's own surface is what the one before it made.</param>
    /// <param name="hasBumps">Whether the object has an image of its bumps.</param>
    /// <param name="hasExtras">Whether the object has holes, glass or light of its own.</param>
    /// <param name="fromFile">Whether the first of the networks came with the object.</param>
    /// <param name="hasHome">Whether the object knows where its points are in its file. The network that came with it goes by that.</param>
    public static WrittenShader Write(IReadOnlyList<ShaderNetwork> stages, bool hasBumps = false, bool hasExtras = false, bool fromFile = false, bool hasHome = false)
    {
        var writers = stages.Select((stage, index) => new Stage(stage, index, fromFile && index == 0)).ToArray();
        var images = 0;
        foreach (var writer in writers)
        {
            images = writer.Run(images);
        }

        var text = new StringBuilder("shader_type spatial;\nrender_mode cull_disabled;\n").Append(WrittenShader.Start);
        foreach (var (name, isOn) in new[] { ("BUMPS", hasBumps), ("EXTRAS", hasExtras || writers.Any(writer => writer.IsOpen)), ("SOLID", !hasExtras), ("BRUSHED", writers.Any(writer => writer.IsBrushed)), ("FILE_HOME", fromFile && hasHome) })
        {
            if (isOn)
            {
                text.Append("#define ").Append(name).Append('\n');
            }
        }

        text.Append("#include \"res://shaders/network.gdshaderinc\"\n\n");
        foreach (var writer in writers)
        {
            text.Append(writer.Uniforms).Append(CultureInfo.InvariantCulture, $"\nMade stage{writer.Index}(Spot spot, Made own) {{\n").Append(writer.Lines).Append("}\n\n");
        }

        text.Append("Made network(Spot spot, Made own) {\n\treturn ").Append(writers.Aggregate("own", (inner, writer) => $"stage{writer.Index}({(fromFile && writer.Index == 0 ? "n_in_file(spot)" : "spot")}, {inner})"))
            .Append(";\n}\n\n#include \"res://shaders/shape.gdshaderinc\"\n");
        return new WrittenShader(text.ToString(), [.. writers.SelectMany(writer => writer.Values)], [.. writers.SelectMany(writer => writer.Images)], [.. writers.SelectMany(writer => writer.Notes).Distinct()]);
    }

    /// <summary>
    /// A network that shows what one node makes, for looking at a step by itself. A surface is shown as it is, and anything else as a color.
    /// </summary>
    public static ShaderNetwork Showing(ShaderNetwork network, string node, string? output = null)
    {
        const string id = "shown-node";
        var others = network.Nodes.Where(entry => entry.Kind != NodeKinds.Material && entry.Id != id);
        return network with { Nodes = [new ShaderNode(id, NodeKinds.Material) { Inputs = [new NodeInput("surfaceshader") { From = node, Output = output }] }, .. others] };
    }

    /// <summary>What a type is called in the shader.</summary>
    private static string NameOf(Wire type) => type switch
    {
        Wire.Number => "float",
        Wire.Place => "vec2",
        Wire.Surface => "Made",
        _ => "vec3",
    };

    private static int SizeOf(Wire type) => type switch
    {
        Wire.Number => 1,
        Wire.Place => 2,
        _ => 3,
    };

    private static string Literal(float number)
    {
        var text = number.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('E') ? text : text + ".0";
    }

    private static string Convert(string code, Wire from, Wire to) => (from, to) switch
    {
        _ when from == to => code,
        (Wire.Color, Wire.Vector) or (Wire.Vector, Wire.Color) => code,
        (Wire.Number, Wire.Place) => $"vec2({code})",
        (Wire.Number, Wire.Color or Wire.Vector) => $"vec3({code})",
        (Wire.Color, Wire.Number) => $"n_luminance({code})",
        (Wire.Vector or Wire.Place, Wire.Number) => $"{code}.x",
        (Wire.Color or Wire.Vector, Wire.Place) => $"{code}.xy",
        (Wire.Place, Wire.Color or Wire.Vector) => $"vec3({code}, 0.0)",
        (_, Wire.Surface) => $"n_seen(spot, {Convert(code, from, Wire.Color)}, own.normal)",
        _ => throw new ArgumentOutOfRangeException(nameof(from)),
    };

    private sealed class Stage(ShaderNetwork network, int index, bool isFromFile)
    {
        private readonly Dictionary<string, ShaderNode> _nodes = network.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Node, string Output), string> _made = [];
        private readonly HashSet<string> _busy = new(StringComparer.Ordinal);
        private readonly HashSet<string> _said = new(StringComparer.Ordinal);
        private readonly Dictionary<(string File, bool IsColor), string> _files = [];
        private int _imagesBefore;

        public int Index => index;

        public StringBuilder Uniforms { get; } = new();

        public StringBuilder Lines { get; } = new();

        public List<ShaderValue> Values { get; } = [];

        public List<ShaderImage> Images { get; } = [];

        public List<string> Notes { get; } = [];

        public bool IsOpen { get; private set; }

        public bool IsBrushed { get; private set; }

        /// <summary>Writes it and returns how many images are used so far.</summary>
        public int Run(int images)
        {
            _imagesBefore = images;
            var result = network.Result?.Find("surfaceshader")?.From is { } from ? Read(network.Result, new NodeSlot("surfaceshader", "Surface", Wire.Surface), Wire.Surface) : null;
            Lines.Append("\treturn ").Append(result ?? "own").Append(";\n");
            return images + Images.Count;
        }

        /// <summary>The code for what an input has.</summary>
        private string? Read(ShaderNode node, NodeSlot slot, Wire type)
        {
            var input = node.Find(slot.Name);
            if (!slot.IsFixed && input is { From: { } from } && Make(from, input.Output) is { } made)
            {
                if (made.Type == Wire.Surface && type != Wire.Surface)
                {
                    Notes.Add($"“{NameFor(node)}” can't take a surface for “{slot.Label}”.");
                }
                else
                {
                    return Convert(made.Code, made.Type, type);
                }
            }

            if (type == Wire.Surface)
            {
                return "own";
            }

            if (slot.Given != Given.Nothing && input?.Value is null)
            {
                return slot.Given switch { Given.Place => "spot.uv", Given.Point => "spot.point", _ => "own.normal" };
            }

            var size = SizeOf(type);
            var set = input?.Value ?? slot.Usual;
            var numbers = Enumerable.Range(0, size).Select(place => set.Count == 0 ? 0 : set.Count == 1 ? set[0] : place < set.Count ? set[place] : 0).ToArray();
            if (slot.IsFixed)
            {
                var most = slot.Choices?.Count - 1 ?? slot.High;
                return Literal(Math.Clamp(MathF.Round(numbers[0]), slot.Low, most));
            }

            var name = $"s{index}_{Number(node)}_{slot.Name}";
            if (_said.Add(name))
            {
                // A node with several outputs is met once for each.
                Uniforms.Append(CultureInfo.InvariantCulture, $"uniform {NameOf(type)} {name};\n");
                Values.Add(new ShaderValue(name, numbers));
            }

            return name;
        }

        private (string Code, Wire Type)? Make(string id, string? wanted)
        {
            if (!_nodes.TryGetValue(id, out var node))
            {
                return null;
            }

            if (NodeKinds.Find(node.Kind) is not { } kind || kind.Output(wanted) is not { } output)
            {
                Notes.Add(NodeKinds.Find(node.Kind) is null ? $"“{node.Kind}” isn't known here, so what it does is left out." : $"“{NameFor(node)}” has no output “{wanted}”.");
                return null;
            }

            var works = kind.TypeOf(node);
            var type = output.Type ?? works;
            if (_made.TryGetValue((id, output.Name), out var known))
            {
                return (known, type);
            }

            if (!_busy.Add(id))
            {
                Notes.Add($"“{NameFor(node)}” is wired in a circle. The wire back to it is left out.");
                return null;
            }

            Remember(node, kind);
            var code = new StringBuilder(output.Code).Replace("{T}", NameOf(works)).Replace("{S}", works switch { Wire.Number => ".r", Wire.Place => ".rg", _ => ".rgb" });
            var isShown = true;
            foreach (var slot in kind.Inputs)
            {
                if (slot.IsImage)
                {
                    if (Image(node, slot, works == Wire.Color) is { } image)
                    {
                        code.Replace($"{{{slot.Name}}}", image);
                    }
                    else
                    {
                        isShown = false;
                    }
                }
                else if (output.Code.Contains($"{{{slot.Name}}}", StringComparison.Ordinal) && isShown)
                {
                    code.Replace($"{{{slot.Name}}}", Read(node, slot, slot.Type ?? works));
                }
            }

            _busy.Remove(id);
            var name = $"{Number(node)}_{output.Name}";
            Lines.Append(CultureInfo.InvariantCulture, $"\t{NameOf(type)} {name} = {(isShown ? code.ToString() : $"{NameOf(type)}(0.0)")};\n");
            _made[(id, output.Name)] = name;
            return (name, type);
        }

        private string? Image(ShaderNode node, NodeSlot slot, bool isColor)
        {
            if ((node.Find(slot.Name) ?? node.Inputs.FirstOrDefault(input => input.Image is not null))?.Image is not { } file)
            {
                Notes.Add($"“{NameFor(node)}” has no image yet.");
                return null;
            }

            if (_files.TryGetValue((file, isColor), out var known))
            {
                return known;
            }

            if (_imagesBefore + Images.Count >= MostImages)
            {
                Notes.Add($"Only {MostImages} images can be used in one material. “{NameFor(node)}” is left out.");
                return null;
            }

            var name = $"s{index}_image{Images.Count}";
            Uniforms.Append(CultureInfo.InvariantCulture, $"uniform sampler2D {name} : {(isColor ? "source_color, " : string.Empty)}filter_linear_mipmap_anisotropic, repeat_enable;\n");
            Images.Add(new ShaderImage(name, file, isColor));
            return _files[(file, isColor)] = name;
        }

        /// <summary>What the surface needs from the shader, so that others don't pay for it.</summary>
        private void Remember(ShaderNode node, NodeKind kind)
        {
            if (kind.Name == NodeKinds.Surface)
            {
                IsOpen |= IsSet(node, "opacity", 1) || IsSet(node, "transmission", 0);
                IsBrushed |= IsSet(node, "specular_anisotropy", 0);
            }
        }

        private static bool IsSet(ShaderNode node, string input, float usual) => node.Find(input) is { } set && (set.From is not null || (set.Value ?? []).Any(number => number != usual));

        private string Number(ShaderNode node)
        {
            if (!_numbers.TryGetValue(node.Id, out var number))
            {
                _numbers[node.Id] = number = _numbers.Count;
            }

            return $"n{number.ToString(CultureInfo.InvariantCulture)}";
        }

        private string NameFor(ShaderNode node) => (node.Label ?? NodeKinds.Find(node.Kind)?.Label ?? node.Kind) + (isFromFile ? " (from the file)" : string.Empty);
    }
}
