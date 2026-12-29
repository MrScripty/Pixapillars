using Godot;
using Pixapillars.Shading;

namespace Pixapillars.App;

/// <summary>The shaders of materials made of nodes. Those that only differ in values share one, since making one takes a while.</summary>
internal static class NetworkShaders
{
    private const int Most = 64;
    private static readonly Dictionary<string, Shader> Made = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> Order = new();
    private static readonly Dictionary<(ShaderNetwork, bool, bool), WrittenShader> Written = [];

    /// <summary>Writes a network as a shader, unless that was just done for another surface.</summary>
    public static WrittenShader Write(ShaderNetwork network, bool isBumpy, bool isRich)
    {
        if (!Written.TryGetValue((network, isBumpy, isRich), out var written))
        {
            if (Written.Count >= Most)
            {
                Written.Clear();
            }

            Written[(network, isBumpy, isRich)] = written = ShaderWriter.Write([network], isBumpy, isRich);
        }

        return written;
    }

    public static Shader Of(WrittenShader written)
    {
        if (!Made.TryGetValue(written.Text, out var shader))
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
