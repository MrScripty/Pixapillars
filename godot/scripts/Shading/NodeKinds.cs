using System.Text.Json;

namespace Pixapillars.Shading;

/// <summary>What an input has when nothing is set: something of the spot of the surface being drawn, not a number.</summary>
public enum Given
{
    Nothing,

    /// <summary>The place on the object's image.</summary>
    Place,

    /// <summary>The point in the object's own measure.</summary>
    Point,

    /// <summary>The direction the surface faces in the scene.</summary>
    Normal,
}

/// <summary>An input that a kind of node has.</summary>
/// <param name="Name">As MaterialX calls it.</param>
/// <param name="Label">As the user sees it.</param>
/// <param name="Type">What goes in, or null for what the node works with.</param>
/// <param name="Usual">What it is when nothing is set. One number counts for all.</param>
public sealed record NodeSlot(string Name, string Label, Wire? Type, params float[] Usual)
{
    public Given Given { get; init; }

    public float Low { get; init; }

    public float High { get; init; } = 1;

    /// <summary>What can be chosen, each standing for its number, when it isn't a free one.</summary>
    public IReadOnlyList<string>? Choices { get; init; }

    /// <summary>Whether it is part of the shader's text and can't come from another node.</summary>
    public bool IsFixed => Choices is not null || IsWhole;

    public bool IsWhole { get; init; }

    public bool IsImage { get; init; }
}

/// <summary>Something that comes out of a node.</summary>
/// <param name="Name">As MaterialX calls it.</param>
/// <param name="Type">What it is, or null for what the node works with.</param>
/// <param name="Code">
/// How it is made, in Godot's shading language. The name of an input in braces stands for its value, "{T}" for the type worked with, and
/// "{S}" for the parts of an image's color that belong to it.
/// </param>
public sealed record NodeOutput(string Name, Wire? Type, string Code);

/// <summary>A kind of node.</summary>
/// <param name="Name">As MaterialX calls it.</param>
/// <param name="Label">As the user sees it.</param>
/// <param name="Group">Where it is in the menu.</param>
/// <param name="Types">What it can work with, the usual one first. Empty when it isn't free.</param>
public sealed record NodeKind(string Name, string Label, string Group, IReadOnlyList<Wire> Types, IReadOnlyList<NodeSlot> Inputs, IReadOnlyList<NodeOutput> Outputs)
{
    /// <summary>What isn't quite as other programs show it, or null when it is.</summary>
    public string? Approximation { get; init; }

    public NodeSlot? Find(string input) => Inputs.FirstOrDefault(slot => slot.Name == input);

    public Wire TypeOf(ShaderNode node) => Types.Count == 0 ? Wire.Number : node.Type is { } type && Types.Contains(type) ? type : Types[0];

    public NodeOutput? Output(string? name) => name is null ? Outputs.FirstOrDefault() : Outputs.FirstOrDefault(output => output.Name == name);
}

/// <summary>All kinds of nodes there are. Their names, inputs and usual values are those of MaterialX 1.39.</summary>
public static class NodeKinds
{
    public const string Material = "surfacematerial";
    public const string Surface = "standard_surface";

    /// <summary>The object as it is without a network. Only here; other programs get what it stands for.</summary>
    public const string Own = "own_surface";

    private const string Bent = "The shine and shading bend, but the outline stays, and detail finer than a pixel is lost. Height is counted in lengths of the object's longest edge.";

    private static readonly Wire[] Any = [Wire.Color, Wire.Number, Wire.Vector, Wire.Place];
    private static readonly Wire[] Numbers = [Wire.Number, Wire.Color, Wire.Vector, Wire.Place];
    private static readonly Wire[] Shades = [Wire.Color, Wire.Number];
    private static readonly NodeSlot Uv = new("texcoord", "Place", Wire.Place) { Given = Given.Place };
    private static readonly NodeSlot Point = new("position", "Point", Wire.Vector) { Given = Given.Point };
    private static readonly NodeSlot[] Tiled = [Uv, new("uvtiling", "Repeats", Wire.Place, 1) { High = 50 }, new("uvoffset", "Shift", Wire.Place, 0) { Low = -1 }];
    private static readonly NodeSlot Staggered = new("staggered", "Rows", Wire.Number, 0) { Choices = ["In line", "Staggered"] };
    private static readonly NodeSlot Jitter = new("jitter", "Unevenness", Wire.Number, 1);
    private static readonly NodeSlot Style = new("style", "Shows", Wire.Number, 0) { Choices = ["Distance", "Cells"] };
    private static readonly NodeSlot[] Octaves =
    [
        new("octaves", "Detail", Wire.Number, 3) { Low = 1, High = 8, IsWhole = true },
        new("lacunarity", "Finer by", Wire.Number, 2) { Low = 1, High = 4 },
        new("diminish", "Fainter by", Wire.Number, 0.5f),
    ];

    public static IReadOnlyList<NodeKind> All { get; } =
    [
        // What comes out.
        new(Material, "Material", "Surface", [], [new("surfaceshader", "Surface", Wire.Surface)], []),
        new(Surface, "Surface", "Surface", [],
        [
            new("base", "Base", Wire.Number, 1),
            new("base_color", "Color", Wire.Color, 0.8f),
            new("metalness", "Metal", Wire.Number, 0),
            new("specular", "Shine", Wire.Number, 1),
            new("specular_roughness", "Roughness", Wire.Number, 0.2f),
            new("specular_IOR", "Bends light", Wire.Number, 1.5f) { Low = 1, High = 3 },
            new("specular_anisotropy", "Brushed", Wire.Number, 0),
            new("specular_rotation", "Brush turn", Wire.Number, 0),
            new("transmission", "Glass", Wire.Number, 0),
            new("subsurface", "Soft inside", Wire.Number, 0),
            new("subsurface_color", "Inside color", Wire.Color, 1),
            new("sheen", "Fuzz", Wire.Number, 0),
            new("sheen_color", "Fuzz color", Wire.Color, 1),
            new("sheen_roughness", "Fuzz roughness", Wire.Number, 0.3f),
            new("coat", "Clear coat", Wire.Number, 0),
            new("coat_color", "Coat color", Wire.Color, 1),
            new("coat_roughness", "Coat roughness", Wire.Number, 0.1f),
            new("emission", "Glow", Wire.Number, 0) { High = 20 },
            new("emission_color", "Glow color", Wire.Color, 1),
            new("opacity", "Opacity", Wire.Color, 1),
            new("normal", "Normal", Wire.Vector) { Given = Given.Normal },
        ],
        [new("out", Wire.Surface, "n_surface(spot, {base}, {base_color}, {metalness}, {specular}, {specular_roughness}, {specular_IOR}, {specular_anisotropy}, {specular_rotation}, {transmission}, {subsurface}, {subsurface_color}, {sheen}, {sheen_color}, {sheen_roughness}, {coat}, {coat_color}, {coat_roughness}, {emission}, {emission_color}, {opacity}, {normal})")])
        {
            Approximation = "Glass is see-through but doesn't bend light, fuzz is a color on the rims, the inside is only tinted, and the coat's color tints what is below it.",
        },
        new(Own, "Object's own", "Surface", [], [],
        [
            new("out", Wire.Surface, "own"),
            new("color", Wire.Color, "own.color"),
            new("roughness", Wire.Number, "own.roughness"),
            new("metalness", Wire.Number, "own.metal"),
            new("normal", Wire.Vector, "own.normal"),
        ]) { Approximation = "Only Pixapillars has this. Files for other programs get the object's own images in its place." },
        new("mix_surface", "Mix surfaces", "Surface", [],
            [new("fg", "Over", Wire.Surface), new("bg", "Under", Wire.Surface), new("mix", "Amount", Wire.Number, 0)],
            [new("out", Wire.Surface, "n_mixed({bg}, {fg}, clamp({mix}, 0.0, 1.0))")])
        {
            Approximation = "Mixes what the surfaces are made of, not the light they give back. Halfway between metal and paint looks a little different.",
        },

        // Where on the object.
        new("texcoord", "Place on object", "Place", [], [], [new("out", Wire.Place, "spot.uv")]),
        new("position", "Point", "Place", [], [new("space", "Measured in", Wire.Number, 0) { Choices = ["Object", "Scene"] }],
            [new("out", Wire.Vector, "({space} == 1.0 ? spot.world : spot.point)")]),
        new("normal", "Facing", "Place", [], [new("space", "Measured in", Wire.Number, 0) { Choices = ["Object", "Scene"] }],
            [new("out", Wire.Vector, "({space} == 1.0 ? spot.normal : spot.own_normal)")]),
        new("geomcolor", "Painted color", "Place", [], [], [new("out", Wire.Color, "spot.color")]),
        new("facingratio", "Facing the camera", "Place", [], [new("normal", "Normal", Wire.Vector) { Given = Given.Normal }, new("invert", "Shows", Wire.Number, 0) { Choices = ["Middle", "Edges"] }],
            [new("out", Wire.Number, "n_facing(spot.view, {normal}, {invert})")]),
        new("place2d", "Move place", "Place", [],
            [Uv, new("pivot", "Around", Wire.Place, 0), new("scale", "Size", Wire.Place, 1) { Low = 0.01f, High = 10 }, new("rotate", "Turn", Wire.Number, 0) { Low = -360, High = 360 }, new("offset", "Shift", Wire.Place, 0) { Low = -1 }],
            [new("out", Wire.Place, "n_place({texcoord}, {pivot}, {scale}, {rotate}, {offset})")]),
        new("rotate2d", "Turn place", "Place", [], [new("in", "Place", Wire.Place, 0), new("amount", "Turn", Wire.Number, 0) { Low = -360, High = 360 }],
            [new("out", Wire.Place, "n_turned({in}, {amount})")]),
        new("rotate3d", "Turn vector", "Place", [], [new("in", "Vector", Wire.Vector, 0), new("amount", "Turn", Wire.Number, 0) { Low = -360, High = 360 }, new("axis", "Around", Wire.Vector, 0, 1, 0) { Low = -1 }],
            [new("out", Wire.Vector, "n_turned_around({in}, {amount}, {axis})")]),

        // Images.
        new("image", "Image", "Image", Any, [new("file", "Image", null, 0) { IsImage = true }, Uv], [new("out", null, "texture({file}, n_flipped({texcoord})){S}")]),
        new("tiledimage", "Repeated image", "Image", Any, [new("file", "Image", null, 0) { IsImage = true }, .. Tiled], [new("out", null, "texture({file}, n_flipped({texcoord} * {uvtiling} - {uvoffset})){S}")]),
        new("triplanarprojection", "Image from three sides", "Image", Any,
            [
                new("filex", "Image", null, 0) { IsImage = true },
                new("filey", "From above", null, 0) { IsImage = true },
                new("filez", "From the front", null, 0) { IsImage = true },
                Point,
                new("blend", "Soft edges", Wire.Number, 0.5f),
            ],
            [new("out", null, "(texture({filex}, n_flipped({position}.zy)){S} * n_sides(spot.own_normal, {blend}).x + texture({filey}, n_flipped({position}.xz)){S} * n_sides(spot.own_normal, {blend}).y + texture({filez}, n_flipped({position}.xy)){S} * n_sides(spot.own_normal, {blend}).z)")])
        {
            Approximation = "How soft the edges between the sides are differs a little from other programs.",
        },
        new("normalmap", "Normal image", "Image", [], [new("in", "Image", Wire.Vector, 0.5f, 0.5f, 1), new("scale", "Strength", Wire.Number, 1) { High = 5 }],
            [new("out", Wire.Vector, "n_normal(spot, {in}, {scale})")]),
        new("bump", "Bumps", "Image", [], [new("height", "Height", Wire.Number, 0), new("scale", "Strength", Wire.Number, 1) { High = 0.1f }],
            [new("out", Wire.Vector, "n_bump(spot, {height}, {scale})")]) { Approximation = Bent },

        // Patterns.
        new("noise2d", "Noise", "Pattern", Numbers, [Uv, new("amplitude", "Strength", null, 1), new("pivot", "Middle", Wire.Number, 0) { Low = -1 }], [new("out", null, "(n_noise2_{T}({texcoord}) * {amplitude} + {pivot})")]),
        new("noise3d", "Noise in space", "Pattern", Numbers, [Point, new("amplitude", "Strength", null, 1), new("pivot", "Middle", Wire.Number, 0) { Low = -1 }], [new("out", null, "(n_noise3_{T}({position}) * {amplitude} + {pivot})")]),
        new("fractal2d", "Clouds", "Pattern", Numbers, [Uv, new("amplitude", "Strength", null, 1), .. Octaves], [new("out", null, "(n_clouds2_{T}({texcoord}, int({octaves}), {lacunarity}, {diminish}) * {amplitude})")]),
        new("fractal3d", "Clouds in space", "Pattern", Numbers, [Point, new("amplitude", "Strength", null, 1), .. Octaves], [new("out", null, "(n_clouds3_{T}({position}, int({octaves}), {lacunarity}, {diminish}) * {amplitude})")]),
        new("cellnoise2d", "Random squares", "Pattern", [], [Uv], [new("out", Wire.Number, "mx_cell_noise_float({texcoord})")]),
        new("cellnoise3d", "Random cubes", "Pattern", [], [Point], [new("out", Wire.Number, "mx_cell_noise_float({position})")]),
        new("worleynoise2d", "Cells", "Pattern", [], [Uv, Jitter, Style], [new("out", Wire.Number, "mx_worley_noise_float({texcoord}, {jitter}, int({style}), 0)")]),
        new("worleynoise3d", "Cells in space", "Pattern", [], [Point, Jitter, Style], [new("out", Wire.Number, "mx_worley_noise_float({position}, {jitter}, int({style}), 0)")]),
        new("checkerboard", "Checks", "Pattern", [], [new("color1", "First", Wire.Color, 1), new("color2", "Second", Wire.Color, 0), Uv, new("uvtiling", "Repeats", Wire.Place, 8) { High = 50 }, Tiled[2]],
            [new("out", Wire.Color, "mix({color2}, {color1}, n_checks({texcoord} * {uvtiling} - {uvoffset}))")]),
        new("grid", "Grid", "Pattern", [], [.. Tiled, new("thickness", "Thickness", Wire.Number, 0.05f), Staggered], [new("out", Wire.Color, "vec3(n_grid({texcoord} * {uvtiling} - {uvoffset}, {thickness}, {staggered}))")]),
        new("crosshatch", "Crosshatch", "Pattern", [], [.. Tiled, new("thickness", "Thickness", Wire.Number, 0.05f), Staggered], [new("out", Wire.Color, "vec3(n_hatch({texcoord} * {uvtiling} - {uvoffset}, {thickness}, {staggered}))")]),
        new("tiledcircles", "Dots", "Pattern", [], [.. Tiled, new("size", "Size", Wire.Number, 0.5f), Staggered], [new("out", Wire.Color, "vec3(n_dots({texcoord} * {uvtiling} - {uvoffset}, {size}, {staggered}))")]),
        new("ramplr", "Fade sideways", "Pattern", Any, [new("valuel", "Left", null, 0), new("valuer", "Right", null, 0), Uv], [new("out", null, "mix({valuel}, {valuer}, clamp({texcoord}.x, 0.0, 1.0))")]),
        new("ramptb", "Fade upward", "Pattern", Any, [new("valuet", "Top", null, 0), new("valueb", "Bottom", null, 0), Uv], [new("out", null, "mix({valueb}, {valuet}, clamp({texcoord}.y, 0.0, 1.0))")]),
        new("splitlr", "Split sideways", "Pattern", Any, [new("valuel", "Left", null, 0), new("valuer", "Right", null, 0), new("center", "Where", Wire.Number, 0.5f), Uv], [new("out", null, "mix({valuel}, {valuer}, n_step({center}, {texcoord}.x))")]),
        new("splittb", "Split upward", "Pattern", Any, [new("valuet", "Top", null, 0), new("valueb", "Bottom", null, 0), new("center", "Where", Wire.Number, 0.5f), Uv], [new("out", null, "mix({valueb}, {valuet}, n_step({center}, {texcoord}.y))")]),

        // Values and math.
        new("constant", "Value", "Math", Any, [new("value", "Value", null, 0)], [new("out", null, "{value}")]),
        Two("add", "Add", "{in1} + {in2}", 0),
        Two("subtract", "Subtract", "{in1} - {in2}", 0),
        Two("multiply", "Multiply", "{in1} * {in2}", 1),
        Two("divide", "Divide", "n_over({in1}, {in2})", 1),
        Two("modulo", "Remainder", "n_rest({in1}, {in2})", 1),
        Two("power", "Power", "pow(max({in1}, {T}(0.0)), {in2})", 1),
        Two("min", "Smaller", "min({in1}, {in2})", 0),
        Two("max", "Larger", "max({in1}, {in2})", 0),
        One("absval", "Without sign", "abs({in})"),
        One("sign", "Sign", "sign({in})"),
        One("floor", "Round down", "floor({in})"),
        One("ceil", "Round up", "ceil({in})"),
        One("round", "Round", "round({in})"),
        One("fract", "After the point", "fract({in})"),
        One("sin", "Sine", "sin({in})"),
        One("cos", "Cosine", "cos({in})"),
        One("sqrt", "Square root", "sqrt(max({in}, {T}(0.0)))"),
        One("exp", "Exponential", "exp({in})"),
        One("ln", "Logarithm", "log(max({in}, {T}(1e-8)))"),
        new("clamp", "Limit", "Math", Numbers, [new("in", "Value", null, 0), new("low", "Least", null, 0), new("high", "Most", null, 1)], [new("out", null, "clamp({in}, {low}, {high})")]),
        new("smoothstep", "Soft step", "Math", Numbers, [new("in", "Value", null, 0), new("low", "From", null, 0), new("high", "To", null, 1)], [new("out", null, "smoothstep({low}, {high}, {in})")]),
        new("remap", "Change range", "Math", Numbers, [new("in", "Value", null, 0), .. Range()], [new("out", null, "({outlow} + n_over({in} - {inlow}, {inhigh} - {inlow}) * ({outhigh} - {outlow}))")]),
        new("dotproduct", "Dot product", "Math", [Wire.Vector, Wire.Place], [new("in1", "First", null, 0), new("in2", "Second", null, 0)], [new("out", Wire.Number, "dot({in1}, {in2})")]),
        new("crossproduct", "Cross product", "Math", [], [new("in1", "First", Wire.Vector, 0), new("in2", "Second", Wire.Vector, 0)], [new("out", Wire.Vector, "cross({in1}, {in2})")]),
        new("normalize", "Length of one", "Math", [Wire.Vector, Wire.Place], [new("in", "Value", null, 0)], [new("out", null, "({in} / max(length({in}), 1e-8))")]),
        new("magnitude", "Length", "Math", [Wire.Vector, Wire.Place], [new("in", "Value", null, 0)], [new("out", Wire.Number, "length({in})")]),
        new("ifgreater", "If greater", "Math", Any, [.. Asked(1), new("in1", "Then", null, 0), new("in2", "Else", null, 0)], [new("out", null, "({value1} > {value2} ? {in1} : {in2})")]),
        new("ifequal", "If equal", "Math", Any, [.. Asked(0), new("in1", "Then", null, 0), new("in2", "Else", null, 0)], [new("out", null, "({value1} == {value2} ? {in1} : {in2})")]),
        new("combine2", "Make place", "Math", [], [new("in1", "X", Wire.Number, 0), new("in2", "Y", Wire.Number, 0)], [new("out", Wire.Place, "vec2({in1}, {in2})")]),
        new("combine3", "Make color", "Math", [Wire.Color, Wire.Vector], [new("in1", "Red or X", Wire.Number, 0), new("in2", "Green or Y", Wire.Number, 0), new("in3", "Blue or Z", Wire.Number, 0)], [new("out", null, "vec3({in1}, {in2}, {in3})")]),
        new("separate2", "Take place apart", "Math", [], [new("in", "Place", Wire.Place, 0)], [new("outx", Wire.Number, "{in}.x"), new("outy", Wire.Number, "{in}.y")]),
        new("separate3", "Take color apart", "Math", [], [new("in", "Color", Wire.Color, 0)], [new("outr", Wire.Number, "{in}.r"), new("outg", Wire.Number, "{in}.g"), new("outb", Wire.Number, "{in}.b")]),

        // Color.
        new("contrast", "Contrast", "Color", Shades, [new("in", "Color", null, 0), new("amount", "Amount", null, 1) { High = 4 }, new("pivot", "Around", null, 0.5f)], [new("out", null, "(({in} - {pivot}) * {amount} + {pivot})")]),
        new("saturate", "Saturation", "Color", [], [new("in", "Color", Wire.Color, 0), new("amount", "Amount", Wire.Number, 1) { High = 4 }], [new("out", Wire.Color, "mix(vec3(n_luminance({in})), {in}, {amount})")]),
        new("hsvadjust", "Hue and saturation", "Color", [], [new("in", "Color", Wire.Color, 0), new("amount", "Hue, saturation, value", Wire.Vector, 0, 1, 1) { High = 2 }], [new("out", Wire.Color, "n_hsv({in}, {amount})")]),
        new("luminance", "Brightness", "Color", [], [new("in", "Color", Wire.Color, 0)], [new("out", Wire.Color, "vec3(n_luminance({in}))")]),
        new("rgbtohsv", "To hue", "Color", [], [new("in", "Color", Wire.Color, 0)], [new("out", Wire.Color, "mx_rgbtohsv({in})")]),
        new("hsvtorgb", "From hue", "Color", [], [new("in", "Hue, saturation, value", Wire.Color, 0)], [new("out", Wire.Color, "mx_hsvtorgb({in})")]),

        // Mixing.
        new("mix", "Mix", "Mix", Any, [new("fg", "Over", null, 0), new("bg", "Under", null, 0), new("mix", "Amount", Wire.Number, 0)], [new("out", null, "mix({bg}, {fg}, {mix})")]),
        Blend("plus", "Add over", "{bg} + {fg}"),
        Blend("minus", "Subtract over", "{bg} - {fg}"),
        Blend("difference", "Difference", "abs({bg} - {fg})"),
        Blend("screen", "Screen", "{T}(1.0) - ({T}(1.0) - {fg}) * ({T}(1.0) - {bg})"),
        Blend("overlay", "Overlay", "n_overlay({fg}, {bg})"),
        Blend("burn", "Burn", "n_burn({fg}, {bg})"),
        Blend("dodge", "Dodge", "n_dodge({fg}, {bg})"),
    ];

    private static readonly Dictionary<string, NodeKind> ByName = All.ToDictionary(kind => kind.Name, StringComparer.Ordinal);

    public static NodeKind? Find(string name) => ByName.GetValueOrDefault(name);

    /// <summary>What there is, for the program that reads files, with types as MaterialX calls them.</summary>
    public static string Describe() => JsonSerializer.Serialize(All.Select(kind => new
    {
        name = kind.Name,
        types = kind.Types.Select(type => new { name = $"{type}", type = FileGraphs.TypeOf(type) }),
        inputs = kind.Inputs.Select(slot => new
        {
            name = slot.Name,
            type = slot.Type is { } type ? FileGraphs.TypeOf(type) : null,
            given = slot.Given == Given.Nothing ? null : $"{slot.Given}",
            use = slot.IsImage ? "image" : slot.Choices is not null ? "choice" : slot.IsWhole ? "whole" : "value",
        }),
        outputs = kind.Outputs.Select(output => new { name = output.Name, type = output.Type is { } type ? FileGraphs.TypeOf(type) : null }),
    }));

    private static NodeKind One(string name, string label, string code) => new(name, label, "Math", Numbers, [new("in", "Value", null, 0)], [new("out", null, code)]);

    private static NodeKind Two(string name, string label, string code, float second) =>
        new(name, label, "Math", Numbers, [new("in1", "First", null, 0), new("in2", "Second", null, second)], [new("out", null, $"({code})")]);

    private static NodeKind Blend(string name, string label, string code) =>
        new(name, label, "Mix", Shades, [new("fg", "Over", null, 0), new("bg", "Under", null, 0), new("mix", "Amount", Wire.Number, 1)], [new("out", null, $"mix({{bg}}, {code}, {{mix}})")]);

    private static NodeSlot[] Range() => [new("inlow", "From least", null, 0), new("inhigh", "From most", null, 1), new("outlow", "To least", null, 0), new("outhigh", "To most", null, 1)];

    private static NodeSlot[] Asked(float first) => [new("value1", "This", Wire.Number, first), new("value2", "Against", Wire.Number, 0)];
}
