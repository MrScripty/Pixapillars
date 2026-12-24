using System.Text;
using Pixapillars.Library;

namespace Pixapillars.Tests;

public static class ModelFileTests
{
    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a GLB with everything inside is whole", () => With("a.glb", Samples.Glb(), path => Check.True(ModelFile.Check(path), "whole"))),
        ("a glTF may use files beside it", Beside),
        ("a glTF may not use files elsewhere", Elsewhere),
        ("a missing texture is named", Missing),
        ("other files and damaged ones are turned away", Damaged),
    ];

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
