using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Library;

/// <summary>Reads and rewrites binary glTF files, as far as this app needs to.</summary>
public static class Glb
{
    private const uint Magic = 0x46546C67;
    private const uint JsonChunk = 0x4E4F534A;
    private const uint BinaryChunk = 0x004E4942;
    private const int HeaderLength = 12;
    private const int ChunkHeaderLength = 8;

    /// <summary>
    /// Returns the same surface without its texture: the images go, while the
    /// shape and its texture coordinates stay.
    /// </summary>
    /// <exception cref="InvalidDataException">The file isn't a GLB this app can read.</exception>
    public static byte[] WithoutTextures(ReadOnlySpan<byte> glb)
    {
        var (document, binary) = Read(glb);
        document["materials"] = new JsonArray(new JsonObject
        {
            ["name"] = "Plain",
            ["pbrMetallicRoughness"] = new JsonObject
            {
                // Linear values: the same mid grey as the viewer's plain look.
                ["baseColorFactor"] = new JsonArray(0.34, 0.34, 0.34, 1),
                ["metallicFactor"] = 0,
                ["roughnessFactor"] = 0.75,
            },
        });
        foreach (var primitive in Items(document["meshes"]).SelectMany(mesh => Items(mesh["primitives"])))
        {
            primitive["material"] = 0;
        }

        foreach (var name in new[] { "textures", "images", "samplers" })
        {
            document.Remove(name);
        }

        RemoveExtension(document, "extensionsUsed");
        RemoveExtension(document, "extensionsRequired");
        return Write(document, KeepUsedViews(document, binary));
    }

    /// <summary>The description at the start of the file.</summary>
    /// <exception cref="InvalidDataException">The file isn't a GLB this app can read.</exception>
    public static JsonObject Describe(ReadOnlySpan<byte> glb) => Read(glb).Document;

    /// <summary>
    /// Whether it doesn't say how images lie on some of its surfaces, and whether it has images of bumps there, which need that. The
    /// engine would make something up then.
    /// </summary>
    /// <param name="glb">The file. What isn't one needs nothing.</param>
    /// <param name="isBumpy">Whether a material has such an image that isn't in this file, by its name.</param>
    public static (bool IsMissing, bool IsNeeded) Tangents(ReadOnlySpan<byte> glb, Func<string, bool> isBumpy)
    {
        const int Start = HeaderLength + ChunkHeaderLength;
        if (glb.Length < Start || BinaryPrimitives.ReadUInt32LittleEndian(glb[(HeaderLength + 4)..]) != JsonChunk
            || BinaryPrimitives.ReadUInt32LittleEndian(glb[HeaderLength..]) is var length && length > glb.Length - Start)
        {
            return default;
        }

        try
        {
            var document = JsonNode.Parse(glb.Slice(Start, (int)length));
            var bumpy = (document?["materials"] as JsonArray ?? []).Select(material => material?["normalTexture"] is not null || (material?["name"]?.GetValue<string>() is { } name && isBumpy(name))).ToArray();
            var missing = (document?["meshes"] as JsonArray ?? []).SelectMany(mesh => mesh?["primitives"] as JsonArray ?? []).Where(part => part?["attributes"]?["TANGENT"] is null).ToArray();
            return (missing.Length > 0, missing.Any(part => part?["material"]?.GetValue<int>() is { } number && number >= 0 && number < bumpy.Length && bumpy[number]));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return default;
        }
    }

    private static (JsonObject Document, byte[] Binary) Read(ReadOnlySpan<byte> glb)
    {
        if (glb.Length < HeaderLength + ChunkHeaderLength
            || BinaryPrimitives.ReadUInt32LittleEndian(glb) != Magic
            || BinaryPrimitives.ReadUInt32LittleEndian(glb[4..]) != 2)
        {
            throw new InvalidDataException("The 3D model isn't a GLB file.");
        }

        JsonObject? document = null;
        byte[] binary = [];
        var rest = glb[HeaderLength..];
        while (rest.Length >= ChunkHeaderLength)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(rest);
            var type = BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]);
            rest = rest[ChunkHeaderLength..];
            if (length > rest.Length)
            {
                throw new InvalidDataException("The 3D model file is cut short.");
            }

            var content = rest[..(int)length];
            rest = rest[(int)length..];
            if (type == JsonChunk && document is null)
            {
                try
                {
                    document = JsonNode.Parse(content) as JsonObject;
                }
                catch (JsonException error)
                {
                    throw new InvalidDataException("The 3D model's description can't be read.", error);
                }
            }
            else if (type == BinaryChunk)
            {
                binary = content.ToArray();
            }
        }

        return (document ?? throw new InvalidDataException("The 3D model has no description."), binary);
    }

    /// <summary>Copies the parts of the data that accessors still refer to, and points them at the new places.</summary>
    private static byte[] KeepUsedViews(JsonObject document, byte[] binary)
    {
        var views = Items(document["bufferViews"]).ToArray();
        var kept = new JsonArray();
        var places = new Dictionary<int, int>();
        using var data = new MemoryStream();
        foreach (var accessor in Items(document["accessors"]))
        {
            if (accessor["sparse"] is not null)
            {
                throw new InvalidDataException("The 3D model stores its shape in a way Pixapillars can't rewrite.");
            }

            if (Index(accessor["bufferView"]) is not { } old)
            {
                continue;
            }

            if (!places.TryGetValue(old, out var place))
            {
                if (old >= views.Length)
                {
                    throw new InvalidDataException("The 3D model refers to data it doesn't have.");
                }

                var view = (JsonObject)views[old].DeepClone();
                var offset = Index(view["byteOffset"]) ?? 0;
                var length = Index(view["byteLength"]) ?? 0;
                if ((long)offset + length > binary.Length)
                {
                    throw new InvalidDataException("The 3D model refers to data it doesn't have.");
                }

                data.SetLength(Align(data.Length));
                data.Position = data.Length;
                view["byteOffset"] = data.Position;
                data.Write(binary, offset, length);
                place = places[old] = kept.Count;
                kept.Add((JsonNode)view);
            }

            accessor["bufferView"] = place;
        }

        data.SetLength(Align(data.Length));
        document["bufferViews"] = kept;
        document["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length });
        return data.ToArray();
    }

    private static byte[] Write(JsonObject document, byte[] binary)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(document);
        var jsonLength = (int)Align(json.Length);
        var glb = new byte[HeaderLength + ChunkHeaderLength + jsonLength + ChunkHeaderLength + binary.Length];
        var target = glb.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(target, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(target[4..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(target[8..], glb.Length);
        BinaryPrimitives.WriteInt32LittleEndian(target[12..], jsonLength);
        BinaryPrimitives.WriteUInt32LittleEndian(target[16..], JsonChunk);
        target.Slice(20, jsonLength).Fill((byte)' ');
        json.CopyTo(target[20..]);
        target = target[(20 + jsonLength)..];
        BinaryPrimitives.WriteInt32LittleEndian(target, binary.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(target[4..], BinaryChunk);
        binary.CopyTo(target[ChunkHeaderLength..]);
        return glb;
    }

    private static void RemoveExtension(JsonObject document, string list)
    {
        const string WebpTextures = "EXT_texture_webp";
        var left = (document[list] as JsonArray ?? [])
            .Select(item => (string?)item)
            .Where(name => name != WebpTextures)
            .Select(name => (JsonNode?)name)
            .ToArray();
        document.Remove(list);
        if (left.Length > 0)
        {
            document[list] = new JsonArray(left);
        }
    }

    private static IEnumerable<JsonObject> Items(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonObject>();

    private static int? Index(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) && number >= 0 ? number : null;

    private static long Align(long length) => (length + 3) & ~3L;
}
