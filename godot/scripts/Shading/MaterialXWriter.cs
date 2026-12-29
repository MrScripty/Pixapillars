using System.Globalization;
using System.Xml;

namespace Pixapillars.Shading;

/// <summary>Writes a material as a MaterialX file.</summary>
public static class MaterialXWriter
{
    /// <summary>The version whose names and formulas the nodes have.</summary>
    private const string Version = "1.39";

    /// <summary>What is written on nodes that stand for what an object has of its own. Other programs pass over it.</summary>
    internal const string OwnMark = "pixapillars_own";

    /// <summary>How far apart places are in the app that are one apart in the file.</summary>
    private const float Step = 280;

    /// <param name="to">Where it goes.</param>
    /// <param name="graph">What the material is made of.</param>
    /// <param name="name">What it is called for people.</param>
    /// <param name="pathOf">The path of an image as it is written, seen from the file.</param>
    public static void Write(Stream to, FileGraph graph, string name, Func<string, string> pathOf)
    {
        using var xml = XmlWriter.Create(to, new XmlWriterSettings { Indent = true });
        xml.WriteStartDocument();
        xml.WriteStartElement("materialx");
        xml.WriteAttributeString("version", Version);
        xml.WriteAttributeString("colorspace", "lin_rec709");

        // Programs expect patterns in a group of their own, and surfaces outside of it.
        var patterns = graph.Nodes.Where(node => !node.IsSurface).ToArray();
        var inside = patterns.Select(node => node.Name).ToHashSet(StringComparer.Ordinal);
        var group = $"{graph.Name}_patterns";
        var wanted = graph.Nodes.Where(node => node.IsSurface).SelectMany(node => node.Inputs).Where(input => input.From is { } from && inside.Contains(from))
            .Select(input => (Node: input.From!, input.Output)).Distinct().ToArray();
        string NameOf((string Node, string Output) made) => made.Output == "out" ? $"{made.Node}_out" : $"{made.Node}_{made.Output}";
        if (patterns.Length > 0)
        {
            xml.WriteStartElement("nodegraph");
            xml.WriteAttributeString("name", group);
            foreach (var node in patterns)
            {
                WriteNode(node, _ => null);
            }

            foreach (var made in wanted)
            {
                var source = patterns.First(node => node.Name == made.Node);
                xml.WriteStartElement("output");
                xml.WriteAttributeString("name", NameOf(made));
                xml.WriteAttributeString("type", source.Outputs.First(output => output.Name == made.Output).Type);
                xml.WriteAttributeString("nodename", made.Node);
                if (source.Outputs.Count > 1)
                {
                    xml.WriteAttributeString("output", made.Output);
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
        }

        foreach (var node in graph.Nodes.Where(node => node.IsSurface))
        {
            WriteNode(node, input => inside.Contains(input.From!) ? NameOf((input.From!, input.Output)) : null);
        }

        xml.WriteStartElement("surfacematerial");
        xml.WriteAttributeString("name", graph.Name);
        xml.WriteAttributeString("type", "material");
        xml.WriteAttributeString("uiname", name);
        xml.WriteStartElement("input");
        xml.WriteAttributeString("name", "surfaceshader");
        xml.WriteAttributeString("type", FileGraph.SurfaceType);
        xml.WriteAttributeString("nodename", graph.Surface);
        xml.WriteEndElement();
        xml.WriteEndElement();
        xml.WriteEndElement();

        void WriteNode(FileNode node, Func<FileInput, string?> outside)
        {
            xml.WriteStartElement(node.Category);
            xml.WriteAttributeString("name", node.Name);
            xml.WriteAttributeString("type", node.Type);
            if (node.Own is { } own)
            {
                xml.WriteAttributeString(OwnMark, own);
            }

            if (node.Origin is { } origin)
            {
                xml.WriteAttributeString("xpos", Number(origin.X / Step));
                xml.WriteAttributeString("ypos", Number(origin.Y / Step));
                if (origin.Label is { } label)
                {
                    xml.WriteAttributeString("uiname", label);
                }
            }

            foreach (var input in node.Inputs)
            {
                xml.WriteStartElement("input");
                xml.WriteAttributeString("name", input.Name);
                xml.WriteAttributeString("type", input.Type);
                if (input.From is not null && outside(input) is { } output)
                {
                    xml.WriteAttributeString("nodegraph", group);
                    xml.WriteAttributeString("output", output);
                }
                else if (input.From is { } from)
                {
                    xml.WriteAttributeString("nodename", from);
                    if (graph.Nodes.First(made => made.Name == from).Outputs.Count > 1)
                    {
                        xml.WriteAttributeString("output", input.Output);
                    }
                }
                else if (input.Image is { } image)
                {
                    xml.WriteAttributeString("value", pathOf(image));
                    if (input.IsForScreens)
                    {
                        xml.WriteAttributeString("colorspace", "srgb_texture");
                    }
                }
                else
                {
                    xml.WriteAttributeString("value", input.Word ?? string.Join(", ", (input.Numbers ?? []).Select(Number)));
                }

                xml.WriteEndElement();
            }

            xml.WriteEndElement();
        }
    }

    private static string Number(float value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
}
