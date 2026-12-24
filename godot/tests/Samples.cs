using System.Buffers.Binary;
using System.Text;
using Pixapillars.Generation;
using Pixapillars.Library;
using Pixapillars.Pumas;

namespace Pixapillars.Tests;

public static class Samples
{
    public static byte[] ServedModels => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "served-models-0.9.0.json"));

    /// <summary>What Pumas 0.9.0 really said with a decision, an embedding and a 3D model loaded.</summary>
    public static byte[] ServedJobs => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "served-models-jobs-0.9.0.json"));

    /// <summary>The events of one real 3D model.</summary>
    public static string ShapeEvents => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "mesh-events-0.9.0.sse"));

    public static ImageModel Flux3 => (ImageModel)PumasContract.ParseServedModels(ServedModels).Models.Single();

    public static ShapeModel Trellis => PumasContract.ParseServedModels(ServedJobs).Models.OfType<ShapeModel>().Single();

    public static ReadingModel Reader(ModelJob job) =>
        PumasContract.ParseServedModels(ServedJobs).Models.OfType<ReadingModel>().First(model => model.Job == job && model.Available);

    public static PicturePlan Pictures => new(Flux3, "a red kite", GenerationSettings.DefaultsFor(Flux3), SeedMode.Sequence, 10);

    public static RunPlan Plan(int? limit = null) => new(Pictures, null) { Limit = limit };

    public static ShapePlan Shapes => new(Trellis, ShapeSettings.DefaultsFor(Trellis));

    /// <summary>A run that works through pictures that are there: into 3D models, or into changed versions.</summary>
    public static RunPlan Through(PicturePlan? pictures, ShapePlan? shapes, params string[] sources) => new(pictures, shapes) { Sources = sources };

    public static ImageRequest Request => new("pixapillars:1", Flux3, "a red kite", 1024, 768, 7, 8, 1, "euler", "simple");

    /// <summary>The smallest bytes the app accepts as a PNG: signature and header.</summary>
    public static byte[] Png(int width, int height)
    {
        var png = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52 }.CopyTo(png, 0);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        return png;
    }

    /// <summary>One triangle with a texture, as a GLB.</summary>
    public static byte[] Glb()
    {
        var binary = new byte[36 + 24 + 12 + 8];
        for (var index = 0; index < binary.Length; index++)
        {
            binary[index] = (byte)index;
        }

        var json = Encoding.UTF8.GetBytes("""
            {"asset":{"version":"2.0"},"extensionsUsed":["EXT_texture_webp"],
            "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1},"indices":2,"material":0}]}],
            "materials":[{"pbrMetallicRoughness":{"baseColorTexture":{"index":0}}}],"textures":[{"source":0}],
            "images":[{"bufferView":1,"mimeType":"image/webp"}],"samplers":[{}],
            "accessors":[{"bufferView":0,"count":3},{"bufferView":2,"count":3},{"bufferView":3,"count":3}],
            "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":8},
            {"buffer":0,"byteOffset":44,"byteLength":24},{"buffer":0,"byteOffset":68,"byteLength":12}],"buffers":[{"byteLength":80}]}
            """);
        Array.Resize(ref json, (json.Length + 3) & ~3);
        json.AsSpan().Replace((byte)0, (byte)' ');
        using var glb = new MemoryStream();
        using var writer = new BinaryWriter(glb);
        writer.Write(0x46546C67u);
        writer.Write(2u);
        writer.Write(12 + 8 + json.Length + 8 + binary.Length);
        writer.Write(json.Length);
        writer.Write(0x4E4F534Au);
        writer.Write(json);
        writer.Write(binary.Length);
        writer.Write(0x004E4942u);
        writer.Write(binary);
        return glb.ToArray();
    }

    public static GalleryShape Shape(string file) => new(
        file, 100, 200, 300, 7, "TRELLIS.2", new ShapeSettings(1024, "auto", null, "webp"), 95, DateTimeOffset.Now);

    public static GalleryImage Image(int number, uint seed = 1) => new(
        $"image{number}",
        number,
        $"{number:D5}-{seed}.png",
        64,
        32,
        seed,
        "FLUX.3 Image Klein",
        new GenerationSettings(64, 32, 8, 1, "euler", null),
        1.5,
        DateTimeOffset.Now);

    public static string TemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pixapillars-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
