using System.Globalization;

namespace Pixapillars.Shading;

/// <summary>Writes the nodes of a material as USD has them, in its text form. The material around them is written by others.</summary>
public static class UsdShadeWriter
{
    /// <summary>The group in the material that has the nodes.</summary>
    private const string Group = "MaterialX";

    /// <summary>What belongs to the name of the material, so that programs know which nodes these are.</summary>
    public static string Schema(string indent) => $" (\n{indent}    prepend apiSchemas = [\"MaterialXConfigAPI\"]\n{indent})";

    /// <summary>What the material itself says: where its surface comes from.</summary>
    public static void WriteOutput(TextWriter to, FileGraph graph, string path, string indent) =>
        to.Write($"{indent}uniform string config:mtlx:version = \"1.39\"\n{indent}token outputs:mtlx:surface.connect = <{path}/{Group}.outputs:surface>\n");

    /// <param name="to">Where it goes.</param>
    /// <param name="graph">What the material is made of.</param>
    /// <param name="path">The path of the material.</param>
    /// <param name="indent">What each line begins with.</param>
    /// <param name="given">The values of the inputs that depend on the object.</param>
    /// <param name="pathOf">The path of an image as it is written, seen from the file.</param>
    public static void Write(TextWriter to, FileGraph graph, string path, string indent, IReadOnlyDictionary<string, IReadOnlyList<float>> given, Func<string, string> pathOf)
    {
        var (inside, inner) = ($"{indent}    ", $"{indent}        ");
        to.Write($"{indent}def NodeGraph \"{Group}\"\n{indent}{{\n");
        foreach (var name in graph.Nodes.SelectMany(node => node.Inputs).Select(input => input.Given).OfType<string>().Distinct().Order(StringComparer.Ordinal))
        {
            to.Write($"{inside}float3 inputs:{name} = {Numbers(given[name])}\n");
        }

        to.Write($"{inside}token outputs:surface.connect = <{path}/{Group}/{graph.Surface}.outputs:out>\n");
        foreach (var node in graph.Nodes)
        {
            var mark = node.Own is { } part ? $"string {MaterialXWriter.OwnMark} = \"{part}\"" : node.IsBetween ? $"bool {MaterialXWriter.BetweenMark} = 1" : null;
            var own = mark is null ? string.Empty : $" (\n{inner}customData = {{\n{inner}    {mark}\n{inner}}}\n{inside})";
            to.Write($"{inside}def Shader \"{node.Name}\"{own}\n{inside}{{\n{inner}uniform token info:id = \"{node.Definition}\"\n");
            foreach (var input in node.Inputs)
            {
                to.Write($"{inner}{TypeOf(input.Type)} inputs:{input.Name}");
                to.Write(input switch
                {
                    { From: { } from } => $".connect = <{path}/{Group}/{from}.outputs:{input.Output}>\n",
                    { Given: { } name } => $".connect = <{path}/{Group}.inputs:{name}>\n",
                    { Image: { } image } => $" = @{pathOf(image)}@{(input.IsForScreens ? $" (\n{inner}    colorSpace = \"srgb_texture\"\n{inner})" : string.Empty)}\n",
                    { Word: { } word } => $" = {(input.Type == "string" ? $"\"{word}\"" : word is "true" ? "1" : word is "false" ? "0" : word)}\n",
                    _ => $" = {Numbers(input.Numbers ?? [])}\n",
                });
            }

            foreach (var (name, type) in node.Outputs)
            {
                to.Write($"{inner}{TypeOf(type)} outputs:{name}\n");
            }

            to.Write($"{inside}}}\n");
        }

        to.Write($"{indent}}}\n");
    }

    private static string TypeOf(string type) => type switch
    {
        "color3" => "color3f",
        "color4" => "color4f",
        "vector2" => "float2",
        "vector3" => "float3",
        "integer" => "int",
        "boolean" => "bool",
        "filename" => "asset",
        FileGraph.SurfaceType => "token",
        _ => type,
    };

    private static string Numbers(IReadOnlyList<float> numbers) => numbers.Count == 1 ? Number(numbers[0]) : $"({string.Join(", ", numbers.Select(Number))})";

    private static string Number(float value) => float.IsFinite(value) && value != 0 ? value.ToString("G9", CultureInfo.InvariantCulture) : "0";
}
