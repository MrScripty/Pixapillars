using System.Numerics;
using Pixapillars.Shading;

namespace Pixapillars.Scenes;

/// <summary>One surface of a 3D model: triangles that go around clockwise as seen from outside, as Godot has them, and texture places from the top left.</summary>
public sealed record UsdMesh(string Name, Vector3[] Points, Vector3[] Normals, Vector2[] Places, int[] Corners)
{
    /// <summary>In linear light, one per point, or none.</summary>
    public Vector3[] Colors { get; init; } = [];
}

/// <summary>A surface as its file describes it. Textures are files beside the scene; colors are in linear light.</summary>
public sealed record UsdSurface
{
    public string? Colors { get; init; }

    public Vector3 Tint { get; init; } = Vector3.One;

    /// <summary>Roughness in green and metal in blue.</summary>
    public string? Rough { get; init; }

    public float Roughness { get; init; } = 0.8f;

    public float Metallic { get; init; }

    public string? Bumps { get; init; }

    public float BumpDepth { get; init; } = 1;

    public bool HasPointColors { get; init; }

    /// <summary>Whether the alpha of the colors cuts holes.</summary>
    public bool IsCutOut { get; init; }

    /// <summary>What is less opaque than this is a hole. At 0 it is glass.</summary>
    public float Cut { get; init; } = 0.5f;

    public float Opacity { get; init; } = 1;

    /// <summary>A clear layer on top.</summary>
    public float Coat { get; init; }

    public float CoatRoughness { get; init; }

    /// <summary>The image of its own light, which has the color below.</summary>
    public string? Shine { get; init; }

    public Vector3 ShineColor { get; init; }

    /// <summary>Whether its images end at their rims instead of beginning again.</summary>
    public bool Ends { get; init; }

    /// <summary>Shows its colors whatever light falls on it.</summary>
    public bool IsUnlit { get; init; }
}

/// <summary>An object: a 3D model from its own file, with a surface for each of its meshes.</summary>
public sealed record UsdObject(string Id, string Name, string File, Matrix4x4 Place, IReadOnlyList<(string Mesh, UsdSurface Surface)> Surfaces, Look Look)
{
    public string? Group { get; init; }

    /// <summary>What meshes with a material made of nodes have beside their surface, which is for programs that don't know nodes.</summary>
    public IReadOnlyDictionary<string, UsdNodes> Nodes { get; init; } = new Dictionary<string, UsdNodes>();
}

/// <summary>A material made of nodes on one mesh.</summary>
/// <param name="Network">Its nodes. Their images are called as the file is to have them.</param>
/// <param name="Own">What the mesh is without it, which nodes can build on. Null when that is put in later.</param>
/// <param name="Home">From the points of the object to where they are for nodes.</param>
public sealed record UsdNodes(ShaderNetwork Network, UsdSurface? Own, Matrix4x4 Home);

public enum UsdLightKind
{
    Sun,
    Ball,
    Rectangle,
    Disc,
    Tube,
}

/// <summary>
/// A light that shines along its own -Z axis. The strength is Godot's: what a
/// white surface facing it gives back at a distance of one meter.
/// </summary>
public sealed record UsdLight(string Name, UsdLightKind Kind, Matrix4x4 Place, Vector3 Color, float Strength, LightLink Link)
{
    /// <summary>For a sun its width in degrees, for a ball its radius.</summary>
    public float Size { get; init; }

    /// <summary>The sides of a rectangle, the width and height of a disc, or the length and width of a tube.</summary>
    public Vector2 Sides { get; init; }

    /// <summary>For a spot: the whole angle of its cone in degrees.</summary>
    public float? Cone { get; init; }

    /// <summary>From a hard edge at 0 to one that fades at 1.</summary>
    public float Edge { get; init; }

    /// <summary>For a rectangle: the image it shines with, if it has one.</summary>
    public string? File { get; init; }

    /// <summary>How much of it surfaces scatter, and how much shows in what shines.</summary>
    public float Diffuse { get; init; } = 1;

    public float Specular { get; init; } = 1;

    public bool HasShadow { get; init; } = true;
}

/// <summary>What shines from all around.</summary>
public sealed record UsdDome(string File, float Strength, float Turn)
{
    /// <summary>In linear light.</summary>
    public Vector3 Color { get; init; } = Vector3.One;
}

public sealed record UsdCamera(string Name, Matrix4x4 Place, Viewpoint View);

/// <summary>A scene for other programs. Matrices are for row vectors, as System.Numerics and USD both have them.</summary>
public sealed record UsdStage(
    string Name,
    float Aspect,
    IReadOnlyList<UsdObject> Objects,
    IReadOnlyList<UsdLight> Lights,
    UsdDome? Dome,
    IReadOnlyList<UsdCamera> Cameras,
    Vector3? Floor);
