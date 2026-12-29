using Godot;
using Pixapillars.Shading;

namespace Pixapillars.App;

/// <summary>The shaders of materials made of nodes. Those that only differ in values share one, since making one takes a while.</summary>
internal static class NetworkShaders
{
    private const int Most = 64;
    private static readonly Dictionary<string, Shader> Made = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> Order = new();
    private static readonly Dictionary<(ShaderNetwork? File, ShaderNetwork? Look, bool IsBumpy, bool IsRich, bool HasHome), WrittenShader> Written = [];

    /// <summary>Writes networks as a shader, unless that was just done for another surface.</summary>
    /// <param name="file">The one that came with the object.</param>
    /// <param name="look">The one it was given here, which comes on top.</param>
    /// <param name="isBumpy">Whether the object has an image of its bumps.</param>
    /// <param name="isRich">Whether the object has holes, glass or light of its own.</param>
    /// <param name="hasHome">Whether it knows where its points are in its file.</param>
    public static WrittenShader Write(ShaderNetwork? file, ShaderNetwork? look, bool isBumpy, bool isRich, bool hasHome)
    {
        var key = (file, look, isBumpy, isRich, hasHome);
        if (!Written.TryGetValue(key, out var written))
        {
            if (Written.Count >= Most)
            {
                Written.Clear();
            }

            Written[key] = written = ShaderWriter.Write([.. new[] { file, look }.OfType<ShaderNetwork>()], isBumpy, isRich, file is not null, hasHome);
        }

        return written;
    }

    public static Shader Of(WrittenShader written)
    {
        if (Made.TryGetValue(written.Text, out var shader))
        {
            // The one that wasn't needed for the longest time goes first.
            Order.Remove(written.Text);
            Order.AddLast(written.Text);
        }
        else
        {
            Made[written.Text] = shader = new Shader { Code = written.Text };
            Order.AddLast(written.Text);
            if (Order.Count > Most)
            {
                // Materials that still use it keep it.
                Made.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
        }

        return shader;
    }

    public static Variant Of(ShaderValue value) => value.Numbers switch
    {
        [var one] => one,
        [var x, var y] => new Vector2(x, y),
        [var x, var y, var z] => new Vector3(x, y, z),
        _ => default,
    };
}
