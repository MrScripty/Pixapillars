namespace Pixapillars.Shading;

/// <summary>Materials to start from. They fit objects of any size, since points on an object are measured by its longest edge.</summary>
public static class ReadyMade
{
    /// <summary>The object as its file has it, for where something wider would give it another material.</summary>
    public static ShaderNetwork AsInFile { get; } = new("as-in-file", "As in its file", [new ShaderNode("material", NodeKinds.Material)]);

    public static IReadOnlyList<ShaderNetwork> All { get; } =
    [
        Make(
            "Marble",
            Surface(On("base_color", "mix"), Is("specular_roughness", 0.18f), Is("coat", 0.4f)),
            Node("mix", "mix", Wire.Color, Is("fg", 0.09f, 0.1f, 0.13f), Is("bg", 0.86f, 0.85f, 0.82f), On("mix", "veins")),
            Node("veins", "smoothstep", Wire.Number, On("in", "sharp"), Is("low", 0.75f), Is("high", 1.02f)),
            Node("sharp", "subtract", Wire.Number, Is("in1", 1), On("in2", "ridge")),
            Node("ridge", "absval", Wire.Number, On("in", "clouds")),
            Node("clouds", "fractal3d", Wire.Number, On("position", "bent"), Is("octaves", 6), Is("amplitude", 1.6f)),
            Node("bent", "add", Wire.Vector, On("in1", "scaled"), On("in2", "warp")),
            Node("warp", "fractal3d", Wire.Vector, On("position", "scaled"), Is("amplitude", 0.6f)),
            Scaled(3)),
        Make(
            "Wood",
            Surface(On("base_color", "mix"), Is("specular_roughness", 0.45f)),
            Node("mix", "mix", Wire.Color, Is("fg", 0.12f, 0.05f, 0.02f), Is("bg", 0.42f, 0.22f, 0.09f), On("mix", "grain")),
            Node("grain", "clamp", Wire.Number, On("in", "both")),
            Node("both", "add", Wire.Number, On("in1", "rings"), On("in2", "fibers")),
            Node("rings", "fract", Wire.Number, On("in", "far")),
            Node("far", "multiply", Wire.Number, On("in1", "distance"), Is("in2", 9)),
            Node("distance", "magnitude", Wire.Vector, On("in", "flat")),
            Node("flat", "multiply", Wire.Vector, On("in1", "bent"), Is("in2", 1, 0.12f, 1)),
            Node("bent", "add", Wire.Vector, On("in1", "place"), On("in2", "wobble")),
            Node("wobble", "noise3d", Wire.Vector, On("position", "place"), Is("amplitude", 0.12f)),
            Node("place", "position", null),
            Node("fibers", "noise3d", Wire.Number, On("position", "stretched"), Is("amplitude", 0.3f)),
            Node("stretched", "multiply", Wire.Vector, On("in1", "place"), Is("in2", 90, 4, 90))),
        Make(
            "Brushed steel",
            Surface(Is("base_color", 0.56f, 0.57f, 0.58f), Is("metalness", 1), On("specular_roughness", "rough"), Is("specular_anisotropy", 0.7f)),
            Node("rough", "add", Wire.Number, Is("in1", 0.27f), On("in2", "lines")),
            Node("lines", "noise3d", Wire.Number, On("position", "scaled"), Is("amplitude", 0.14f)),
            Scaled(4, 220, 4)),
        Make(
            "Hammered copper",
            Surface(Is("base_color", 0.93f, 0.38f, 0.2f), Is("metalness", 1), Is("specular_roughness", 0.24f), On("normal", "dents")),
            Node("dents", "bump", null, On("height", "cells"), Is("scale", 0.045f)),
            Node("cells", "worleynoise3d", null, On("position", "scaled")),
            Scaled(9)),
        Make(
            "Rust over paint",
            Surface(On("base_color", "color"), On("specular_roughness", "rough"), On("metalness", "metal")),
            Node("color", "mix", Wire.Color, On("fg", "rust"), Is("bg", 0.05f, 0.2f, 0.24f), On("mix", "where")),
            Node("rough", "mix", Wire.Number, Is("fg", 0.9f), Is("bg", 0.35f), On("mix", "where")),
            Node("metal", "mix", Wire.Number, Is("fg", 0.2f), Is("bg", 0), On("mix", "where")),
            Node("where", "smoothstep", Wire.Number, On("in", "spots"), Is("low", 0.05f), Is("high", 0.16f)),
            Node("spots", "fractal3d", Wire.Number, On("position", "scaled"), Is("octaves", 7)),
            Node("rust", "mix", Wire.Color, Is("fg", 0.35f, 0.1f, 0.03f), Is("bg", 0.09f, 0.03f, 0.015f), On("mix", "crumbs")),
            Node("crumbs", "cellnoise3d", null, On("position", "fine")),
            Node("fine", "multiply", Wire.Vector, On("in1", "place"), Is("in2", 60)),
            Scaled(4)),
        Make(
            "Concrete",
            Surface(On("base_color", "color"), Is("specular_roughness", 0.85f), On("normal", "bumps")),
            Node("color", "mix", Wire.Color, Is("fg", 0.42f, 0.41f, 0.39f), Is("bg", 0.24f, 0.24f, 0.23f), On("mix", "cloudy")),
            Node("cloudy", "remap", Wire.Number, On("in", "clouds"), Is("inlow", -0.6f), Is("inhigh", 0.6f)),
            Node("clouds", "fractal3d", Wire.Number, On("position", "scaled"), Is("octaves", 7)),
            Node("bumps", "bump", null, On("height", "clouds"), Is("scale", 0.006f)),
            Scaled(5)),
        Make(
            "Terrazzo",
            Surface(On("base_color", "color"), Is("specular_roughness", 0.22f), Is("coat", 0.3f)),
            Node("color", "mix", Wire.Color, On("fg", "chips"), Is("bg", 0.68f, 0.65f, 0.6f), On("mix", "where")),
            Node("where", "splitlr", Wire.Number, Is("valuel", 1), Is("valuer", 0), Is("center", 0.34f), On("texcoord", "near")),
            Node("near", "combine2", null, On("in1", "distance"), Is("in2", 0)),
            Node("distance", "worleynoise3d", null, On("position", "scaled")),
            Node("chips", "hsvtorgb", null, On("in", "hue")),
            Node("hue", "combine3", Wire.Color, On("in1", "warm"), Is("in2", 0.75f), On("in3", "bright")),
            Node("warm", "multiply", Wire.Number, On("in1", "which"), Is("in2", 0.11f)),
            Node("bright", "remap", Wire.Number, On("in", "which"), Is("outlow", 0.05f), Is("outhigh", 0.55f)),
            Node("which", "worleynoise3d", null, On("position", "scaled"), Is("style", 1)),
            Scaled(16)),
        Make(
            "Velvet",
            Surface(Is("base_color", 0.16f, 0.01f, 0.03f), Is("specular", 0.2f), Is("specular_roughness", 0.9f), Is("sheen", 0.8f), Is("sheen_color", 0.75f, 0.25f, 0.3f), Is("sheen_roughness", 0.4f))),
        Make(
            "Molten rock",
            Surface(On("base_color", "crust"), Is("specular_roughness", 0.8f), On("emission", "heat"), Is("emission_color", 1, 0.22f, 0.02f)),
            Node("crust", "constant", Wire.Color, Is("value", 0.02f, 0.017f, 0.016f)),
            Node("heat", "multiply", Wire.Number, On("in1", "cracks"), Is("in2", 6)),
            Node("cracks", "smoothstep", Wire.Number, On("in", "cells"), Is("low", 0.45f), Is("high", 0.75f)),
            Node("cells", "worleynoise3d", null, On("position", "bent")),
            Node("bent", "add", Wire.Vector, On("in1", "scaled"), On("in2", "warp")),
            Node("warp", "fractal3d", Wire.Vector, On("position", "scaled"), Is("amplitude", 0.4f)),
            Scaled(4)),
        Make(
            "Snow on top",
            Node("surface", "mix_surface", null, On("fg", "snow"), On("bg", "own"), On("mix", "where")),
            Node("own", NodeKinds.Own, null),
            Node("snow", NodeKinds.Surface, null, Is("base_color", 0.86f, 0.89f, 0.94f), Is("specular_roughness", 0.7f), Is("subsurface", 0.3f)),
            Node("where", "smoothstep", Wire.Number, On("in", "rough"), Is("low", 0.35f), Is("high", 0.6f)),
            Node("rough", "add", Wire.Number, On("in1", "up", "outg"), On("in2", "edge")),
            Node("up", "separate3", null, On("in", "facing")),
            Node("facing", "normal", null, Is("space", 1)),
            Node("edge", "fractal3d", Wire.Number, On("position", "scaled"), Is("amplitude", 0.35f)),
            Scaled(8)),
    ];

    /// <summary>What a new material starts with: the object as it is, taken apart, so that any part of it can be replaced.</summary>
    public static ShaderNetwork Start(string id, string name) => Make(
        name,
        Surface(On("base_color", "own", "color"), On("metalness", "own", "metalness"), On("specular_roughness", "own", "roughness"), On("normal", "own", "normal")),
        Node("own", NodeKinds.Own, null)) with
    { Id = id };

    private static ShaderNetwork Make(string name, params ShaderNode[] nodes)
    {
        var needsPlace = nodes.SelectMany(node => node.Inputs).Any(input => input.From == "place") && nodes.All(node => node.Id != "place");
        return NodeLayout.Arrange(new ShaderNetwork(
            $"ready-{name.ToLowerInvariant().Replace(' ', '-')}",
            name,
            [Node("material", NodeKinds.Material, null, On("surfaceshader", "surface")), .. nodes, .. needsPlace ? new[] { Node("place", "position", null) } : []]));
    }

    private static ShaderNode Surface(params NodeInput[] inputs) => Node("surface", NodeKinds.Surface, null, inputs);

    /// <summary>The point on the object, larger so that patterns get finer.</summary>
    private static ShaderNode Scaled(params float[] by) => Node("scaled", "multiply", Wire.Vector, On("in1", "place"), Is("in2", by));

    private static ShaderNode Node(string id, string kind, Wire? type, params NodeInput[] inputs) => new(id, kind) { Type = type, Inputs = inputs };

    private static NodeInput Is(string name, params float[] value) => new(name) { Value = value };

    private static NodeInput On(string name, string from, string? output = null) => new(name) { From = from, Output = output };
}
