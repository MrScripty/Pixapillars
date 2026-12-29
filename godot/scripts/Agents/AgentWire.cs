using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pixapillars.Agents;

/// <summary>What an agent wants done.</summary>
/// <param name="Tool">The name of the tool.</param>
/// <param name="Arguments">An object. It hasn't to be checked before; the app does that.</param>
/// <param name="Client">What the agent calls itself. It proves nothing.</param>
public sealed record AgentCall(string Tool, JsonElement Arguments, string Client);

/// <summary>
/// How the helper program that agents start talks to the open app: over a
/// socket in a folder that only the user can enter. Each call has a connection
/// of its own with one line there and one line back.
/// </summary>
public static class AgentWire
{
    public const int LongestQuestion = 1024 * 1024;

    /// <summary>Pictures are large.</summary>
    public const int LongestAnswer = 48 * 1024 * 1024;
    public const string UnknownAgent = "Agent";
    private const int Version = 1;
    private const int LongestSocketPath = 100;

    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Where the app that keeps its files in a folder listens. It isn't in that folder, since the path of a socket has to be short.</summary>
    public static string SocketFor(string root)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)))), 0, 8).ToLowerInvariant();
        var folder = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } own ? Path.Combine(own, "pixapillars") : root;
        var path = Path.Combine(folder, $"{name}.sock");
        return Encoding.UTF8.GetByteCount(path) <= LongestSocketPath
            ? path
            : throw new AgentException("There is no folder with a short enough path for the connection. Set XDG_RUNTIME_DIR to one that only you can enter.");
    }

    public const string Unreadable = "Some text ends or begins in the middle of a character, such as an emoji. Write it whole.";

    public static byte[] Write(AgentCall call) => Line(new JsonObject
    {
        ["version"] = Version,
        ["tool"] = call.Tool,
        ["arguments"] = JsonNode.Parse(call.Arguments.GetRawText()),
        ["client"] = call.Client,
    });

    /// <summary>Whether all text in it can be read. JSON may hold half of a character that takes two, such as an emoji cut in the middle.</summary>
    public static bool IsReadable(JsonElement value)
    {
        try
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() is not null,
                JsonValueKind.Array => value.EnumerateArray().All(IsReadable),
                JsonValueKind.Object => value.EnumerateObject().All(field => field.Name is not null && IsReadable(field.Value)),
                _ => true,
            };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Reads a call. The arguments are only known to be an object.</summary>
    public static AgentCall Read(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!IsReadable(root))
            {
                throw new AgentException(Unreadable);
            }

            new Fields(
            [
                new Field("version", new Amount(1, int.MaxValue, IsWhole: true), IsNeeded: true),
                new Field("tool", new Words(100), IsNeeded: true),
                new Field("arguments", new Anything(), IsNeeded: true),
                new Field("client", new Words(200), IsNeeded: true),
            ]).Check(root, "The call");
            if (root.Whole("version") != Version)
            {
                throw new AgentException("The helper program and the app are from different versions of Pixapillars. Restart both.");
            }

            return new AgentCall(root.Text("tool")!, root.GetProperty("arguments").Clone(), root.Text("client")!);
        }
        catch (JsonException)
        {
            throw new AgentException("The call isn't JSON.");
        }
    }

    /// <summary>One message as a line of its own. JSON has no line breaks inside when it isn't indented.</summary>
    public static byte[] Line(JsonNode message)
    {
        using var stream = new MemoryStream();
        JsonSerializer.Serialize(stream, message, Json);
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    /// <summary>The answer to a call, in words.</summary>
    public static JsonObject Say(string text, bool isError = false) => Answer([TextPart(text)], isError);

    public static JsonObject Say(JsonNode data) => Say(data.ToJsonString(Json));

    public static JsonObject Answer(IEnumerable<JsonNode> parts, bool isError = false) =>
        new() { ["content"] = new JsonArray(parts.Cast<JsonNode?>().ToArray()), ["isError"] = isError };

    public static JsonObject TextPart(string text) => new() { ["type"] = "text", ["text"] = text };

    public static JsonObject PicturePart(byte[] picture, string kind) =>
        new() { ["type"] = "image", ["data"] = Convert.ToBase64String(picture), ["mimeType"] = kind };

    /// <summary>What an agent calls itself, as a name that can be shown.</summary>
    public static string Tidy(string? name)
    {
        var letters = string.Concat((name ?? string.Empty).Where(letter => !char.IsControl(letter) && !char.IsSurrogate(letter))).Trim();
        return letters.Length == 0 ? UnknownAgent : letters[..Math.Min(letters.Length, Tracking.Author.LongestName)].Trim();
    }

    /// <summary>The same for an identifier: small letters, digits and hyphens.</summary>
    public static string Slug(string name)
    {
        var letters = string.Concat(name.ToLowerInvariant().Select(letter => char.IsAsciiLetterOrDigit(letter) ? letter : '-')).Trim('-');
        return letters.Length == 0 ? "unnamed" : letters;
    }

    private sealed record Anything() : Form((string?)null)
    {
        public override void Check(JsonElement value, string at)
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                throw Wrong(at, "an object");
            }
        }

        protected override JsonObject Describe() => new() { ["type"] = "object" };
    }
}

/// <summary>A line that was read.</summary>
/// <param name="Bytes">Without the line break.</param>
/// <param name="IsTooLong">Whether it was longer than allowed. It was passed over, and there are no bytes.</param>
public readonly record struct ReadLine(ReadOnlyMemory<byte> Bytes, bool IsTooLong);

/// <summary>Reads lines without ever keeping more than one of the longest allowed.</summary>
public sealed class LineReader(Stream stream, int most)
{
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    /// <summary>Returns null at the end. What comes after the last line break isn't a line.</summary>
    public async Task<ReadLine?> NextAsync(CancellationToken cancel)
    {
        using var line = new MemoryStream();
        var isTooLong = false;
        while (true)
        {
            if (_start == _end)
            {
                (_start, _end) = (0, await stream.ReadAsync(_buffer, cancel));
                if (_end == 0)
                {
                    return null;
                }
            }

            var found = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var until = found < 0 ? _end : found;
            isTooLong |= line.Length + until - _start > most;
            if (!isTooLong)
            {
                line.Write(_buffer, _start, until - _start);
            }

            _start = found < 0 ? _end : found + 1;
            if (found >= 0)
            {
                return new ReadLine(isTooLong ? default : line.ToArray(), isTooLong);
            }
        }
    }
}
