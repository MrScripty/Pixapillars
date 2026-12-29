using System.Text;
using Pixapillars.Library;

namespace Pixapillars.Tests;

public static class ModelFileTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a model that has bumps without saying how they lie is known", Bumpy),
        ("a GLB with everything inside is whole", () => With("a.glb", Samples.Glb(), path => Check.True(ModelFile.Check(path), "whole"))),
        ("a glTF may use files beside it", Beside),
        ("a glTF may not use files elsewhere", Elsewhere),
        ("a missing texture is named", Missing),
        ("other files and damaged ones are turned away", Damaged),
    ];

    private static Task Bumpy()
    {
        static byte[] Of(string attributes, string material)
        {
            var json = Encoding.UTF8.GetBytes($$$"""{"meshes":[{"primitives":[{"attributes":{{{{attributes}}}},"material":0}]}],"materials":[{{{{material}}}}]}""");
            return [.. BitConverter.GetBytes(0x46546C67u), .. BitConverter.GetBytes(2u), .. BitConverter.GetBytes(20 + json.Length), .. BitConverter.GetBytes(json.Length), .. BitConverter.GetBytes(0x4E4F534Au), .. json];
        }

        const string Bumps = "\"normalTexture\":{\"index\":0}";
        Check.Equal((true, true), Glb.Tangents(Of("\"POSITION\":0", Bumps), _ => false), "an image and nothing about how it lies");
        Check.Equal((false, false), Glb.Tangents(Of("\"POSITION\":0,\"TANGENT\":1", Bumps), _ => false), "it says so");
        Check.Equal((true, false), Glb.Tangents(Of("\"POSITION\":0", "\"name\":\"usd-1\""), _ => false), "no bumps");
        Check.Equal((true, true), Glb.Tangents(Of("\"POSITION\":0", "\"name\":\"usd-1\""), name => name == "usd-1"), "bumps that are elsewhere");
        foreach (var damaged in new[] { [], new byte[30], Of("\"POSITION\":0", Bumps)[..^3], Of("\"POSITION\":0", "\"name\":1") })
        {
            Check.Equal((false, false), Glb.Tangents(damaged, _ => true), "a damaged file");
        }

        return Task.CompletedTask;
    }

    private static Task Beside() => With("a.gltf", Gltf("parts/skin%201.png"), path =>
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path)!, "parts"));
        File.WriteAllText(Path.Combine(folder.FullName, "skin 1.png"), "x");
        Check.True(!ModelFile.Check(path), "not whole");
    });

    private static Task Elsewhere()
    {
        foreach (var link in new[] { "../secret.png", "/etc/hostname", "file:///etc/hostname", "https://example.com/a.png", "%2e%2e/secret.png" })
        {
            With("a.gltf", Gltf(link), path => Refused(path, "outside"));
        }

        return Task.CompletedTask;
    }

    private static Task Missing() => With("a.gltf", Gltf("skin.png"), path => Refused(path, "skin.png"));

    private static Task Damaged()
    {
        With("a.gltf", Encoding.UTF8.GetBytes("{"), path => Refused(path, "glTF"));
        With("a.gltf", Encoding.UTF8.GetBytes("[]"), path => Refused(path, "glTF"));
        With("a.glb", [1, 2, 3], path => Refused(path, "GLB"));
        With("a.fbx", [], path => Refused(path, "empty"));
        return With("a.txt", [1], path => Refused(path, "Only"));
    }

    private static void Refused(string path, string reason)
    {
        try
        {
            ModelFile.Check(path);
        }
        catch (InvalidDataException error)
        {
            Check.True(error.Message.Contains(reason, StringComparison.Ordinal), $"{error.Message} says {reason}");
            return;
        }

        throw new InvalidOperationException("It was accepted.");
    }

    private static byte[] Gltf(string link) => Encoding.UTF8.GetBytes($$"""{"asset":{"version":"2.0"},"images":[{"uri":"{{link}}"},{"uri":"data:image/png;base64,AA=="}]}""");

    private static Task With(string name, byte[] content, Action<string> check)
    {
        var folder = Directory.CreateTempSubdirectory("pixapillars-model-");
        try
        {
            var path = Path.Combine(folder.FullName, name);
            File.WriteAllBytes(path, content);
            check(path);
            return Task.CompletedTask;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
