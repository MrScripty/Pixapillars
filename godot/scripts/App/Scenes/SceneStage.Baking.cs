using Godot;
using Pixapillars.Scenes;
using Pixapillars.Shading;

namespace Pixapillars.App;

/// <summary>Another side of a stage: surfaces made of nodes, drawn as images for programs that don't know nodes.</summary>
public sealed partial class SceneStage
{
    private const int BakedSize = 1024;
    private static readonly StringName AslantName = "is_aslant";
    private static readonly Lazy<ShaderMaterial> Nothing = new(() => new ShaderMaterial { Shader = new Shader { Code = "shader_type spatial;\nrender_mode unshaded;\nvoid fragment() { discard; }\n" } });

    /// <summary>Whether a surface of an object looks different elsewhere, or from another side.</summary>
    internal bool DependsOnScene(Piece piece) => _bodies.TryGetValue(piece.Id, out var body)
        && body.Surfaces.Any(surface => surface.OfFile is { DependsOnScene: true } || surface.Dressed is { DependsOnScene: true });

    /// <summary>
    /// Draws the surfaces of an object that are made of nodes, by their numbers. The object must be shown. What a look changes on top isn't in it.
    /// </summary>
    /// <param name="onlyMean">Only the first that there is, without images.</param>
    internal async Task<IReadOnlyDictionary<int, BakedSurface>> BakeAsync(Piece piece, ShapeAsset shape, CanvasItem screen, CancellationToken cancellationToken, bool onlyMean = false)
    {
        var made = new Dictionary<int, BakedSurface>();
        if (!_bodies.TryGetValue(piece.Id, out var body) || body.Surfaces.All(surface => surface.Written is null || surface.Material.Shader == surface.Plain))
        {
            return made;
        }

        var room = new SubViewport { Size = new Vector2I(BakedSize, BakedSize), OwnWorld3D = true, TransparentBg = true, UseHdr2D = true, RenderTargetUpdateMode = UpdateMode.Disabled };
        room.AddChild(new Camera3D { Position = body.Root.GlobalPosition + new Vector3(0, 0, 2) });
        var shown = new MeshInstance3D { ExtraCullMargin = 16384 };
        room.AddChild(shown);
        AddChild(room);
        try
        {
            var number = 0;
            foreach (var (mesh, place) in shape.Parts)
            {
                for (var index = 0; index < mesh.GetSurfaceCount(); index++, number++)
                {
                    var surface = body.Surfaces[number];
                    if (surface.Written is not { } written || surface.Material.Shader == surface.Plain)
                    {
                        continue;
                    }

                    using var material = (ShaderMaterial)surface.Material.Duplicate();
                    material.Shader = NetworkShaders.Of(written.ForImages);
                    shown.Mesh = mesh;
                    shown.GlobalTransform = body.Root.GlobalTransform * place;
                    for (var other = 0; other < mesh.GetSurfaceCount(); other++)
                    {
                        shown.SetSurfaceOverrideMaterial(other, other == index ? material : Nothing.Value);
                    }

                    var data = mesh.SurfaceGetArrays(index);
                    var places = data[(int)Mesh.ArrayType.TexUV].AsVector2Array().Select(at => new System.Numerics.Vector2(at.X, at.Y)).ToArray();
                    var corners = data[(int)Mesh.ArrayType.Index].AsInt32Array();
                    corners = corners.Length > 0 ? corners : [.. Enumerable.Range(0, places.Length)];
                    var cut = (float)surface.Material.GetShaderParameter("cut").AsDouble();
                    var drawn = await DrawAsync(onlyMean);
                    var isLaidOut = !onlyMean && await Task.Run(() => BakedSurface.IsLaidOut(places, corners, drawn), cancellationToken);
                    if (!isLaidOut && !onlyMean)
                    {
                        drawn = await DrawAsync(isAslant: true);
                    }

                    if (await Task.Run(() => BakedSurface.Of(drawn, BakedSize, isLaidOut, cut), cancellationToken) is { } baked)
                    {
                        made[number] = baked;
                    }

                    if (onlyMean && made.Count > 0)
                    {
                        // The mean of one surface does for all.
                        return made;
                    }

                    async Task<DrawnSurface> DrawAsync(bool isAslant)
                    {
                        material.SetShaderParameter(AslantName, isAslant);
                        var pictures = new List<byte[]>();
                        for (var what = 1; what <= 5; what++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            material.SetShaderParameter(ShowsName, what);
                            await Frames.DrawnAsync(() =>
                            {
                                room.RenderTargetUpdateMode = UpdateMode.Once;
                                screen.QueueRedraw();
                            });
                            using var image = room.GetTexture().GetImage();
                            image.Convert(Image.Format.Rgbah);
                            pictures.Add(image.GetData());
                        }

                        return new DrawnSurface(pictures[0], pictures[1], pictures[2], pictures[3], pictures[4]);
                    }
                }
            }
        }
        finally
        {
            room.QueueFree();
        }

        return made;
    }
}
