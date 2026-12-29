using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pixapillars.Agents;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Tracking;

namespace Pixapillars.Tests;

/// <summary>What agents can ask for, and how.</summary>
public static class AgentTests
{
    private const string Meta = """
        "_meta": {"io.modelcontextprotocol/protocolVersion": "2026-07-28", "io.modelcontextprotocol/clientCapabilities": {}, "io.modelcontextprotocol/clientInfo": {"name": "tester", "version": "1"}}
        """;

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("agents can't approve, resolve or delete", NoWayAround),
        ("what agents are told is what is checked", FormsAreSchemas),
        ("arguments that aren't right are refused with a reason", Refusals),
        ("a client of today needs no handshake", Modern),
        ("a client of before shakes hands", Legacy),
        ("messages that make no sense don't end the server", Nonsense),
        ("what was cancelled isn't answered", Cancelled),
        ("lines are read in pieces, and long ones passed over", Lines),
        ("a call goes through the door and back", Door),
        ("only one app opens the door, and a socket left behind is no problem", OneDoor),
        ("a caller that hangs up stops the work", HangUp),
        ("changes say what something is to be", Orders),
        ("all changes are made or none", AllOrNone),
        ("a change for one shot leaves the others alone", ForOneShot),
        ("objects and cameras get keys at a frame", AtFrame),
        ("a change says whether kept versions can undo it", CanBeUndone),
        ("half a character is refused and doesn't end the server", HalfCharacters),
        ("what a report calls something is what a change takes", ReportFits),
        ("agents see the conditions of rules and what they do", ReportRules),
    ];

    private static Scene Two => new("s", "Courtyard", DateTimeOffset.UnixEpoch)
    {
        Pieces =
        [
            SceneTests.Shape("a", "g"), SceneTests.Shape("b"),
            new Piece("l", "Lamp", PieceKind.Lamp, new Placement(new Triple(0, 1, 0), default, 0.1f)) { Lamp = Lamp.Default },
        ],
        Shots = [new Shot("1", "Front", Viewpoint.Default), new Shot("2", "Side", Viewpoint.Default with { Turn = 90 })],
    };

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private static Scene Apply(Scene scene, string? shot, int frame, string changes)
    {
        var id = 0;
        var asked = Json(changes);
        SceneOrders.Form.Check(asked, "changes");
        return SceneOrders.Apply(scene, shot, frame, asked, key => key == "asset" ? new AssetPick(new PictureName("w", "i"), PieceKind.Shape, "Vase") : null, () => $"new{id++}").Scene;
    }

    private static string Refused(Action work)
    {
        try
        {
            work();
        }
        catch (AgentException error)
        {
            return error.Message;
        }

        throw new InvalidOperationException("this should have been refused");
    }

    private static Task NoWayAround()
    {
        Check.True(!AgentTools.Statuses.Values.Contains(Progress.Approved), "no status approves");
        var status = AgentTools.Find(AgentTools.SetStatus).Form;
        Refused(() => status.Check(Json("""{"project": "p", "shot": "s", "status": "approved"}"""), "The input"));
        Check.True(!AgentTools.All.Any(tool => tool.Name.Contains("approve") || tool.Name.Contains("resolve") || tool.Name.Contains("delete")), "no tool does it");
        Check.Equal(AgentTools.All.Count, AgentTools.All.Select(tool => tool.Name).Distinct().Count(), "tools with a name of their own");
        return Task.CompletedTask;
    }

    private static Task FormsAreSchemas()
    {
        foreach (var tool in AgentTools.All)
        {
            var schema = tool.ToJson()["inputSchema"]!;
            Check.Equal("object", (string?)schema["type"], $"{tool.Name} takes an object");
            Check.Equal(false, (bool?)schema["additionalProperties"], $"{tool.Name} takes nothing unknown");
            foreach (var field in tool.Form.All)
            {
                Check.True(schema["properties"]![field.Name] is not null, $"{tool.Name} tells about {field.Name}");
            }
        }

        var size = new Amount(Placement.Smallest, Placement.Largest).ToJson();
        Check.Equal(0.02, (double)size["minimum"]!, "limits have few digits");
        return Task.CompletedTask;
    }

    private static Task Refusals()
    {
        var form = AgentTools.Find(AgentTools.ChangeScene).Form;
        void No(string changes, string part)
        {
            var message = Refused(() => form.Check(Json($$"""{"project": "p", "shot": "s", "changes": {{changes}}}"""), "The input"));
            Check.True(message.Contains(part, StringComparison.Ordinal), $"<{message}> should name <{part}>");
        }

        No("[]", "1 to 200");
        No("""[{"look": {}, "light": {}}]""", "exactly one");
        No("""[{"explode": {}}]""", "explode");
        No("""[{"look": {"gloss": 2}}]""", "The input.changes[0].look.gloss should be a number from -1 to 1");
        No("""[{"look": {"gloss": "NaN"}}]""", "number");
        No("""[{"look": {"paint": "#ff0000"}}]""", "six hexadecimal");
        No("""[{"place": {"position": [0, 0, 0]}}]""", "needs \"object\"");
        No("""[{"place": {"object": "a", "position": [0, 0]}}]""", "three numbers");
        No("""[{"shot": {"length": 2.5}}]""", "whole");
        No("""[{"look": {"gloss": 1, "gloss": 0}}]""", "twice");
        Refused(() => form.Check(Json("""{"shot": "s", "changes": [{"light": {"sun": 1}}]}"""), "The input"));
        Refused(() => form.Check(Json("[]"), "The input"));
        return Task.CompletedTask;
    }

    private static async Task<JsonNode[]> TalkAsync(string lines, Func<AgentCall, CancellationToken, Task<JsonObject>>? call = null)
    {
        using var output = new MemoryStream();
        await new McpServer("1.2.3", AgentTools.All, call ?? ((asked, _) => Task.FromResult(AgentWire.Say($"{asked.Client} {asked.Tool}")))).RunAsync(new MemoryStream(Encoding.UTF8.GetBytes(lines)), output);
        return Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!).ToArray();
    }

    private static JsonNode Of(JsonNode[] answers, int id) => answers.Single(answer => answer["id"] is JsonValue value && value.TryGetValue<int>(out var number) && number == id);

    private static async Task Modern()
    {
        var answers = await TalkAsync($$$"""
            {"jsonrpc": "2.0", "id": 1, "method": "server/discover", "params": { {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 2, "method": "tools/list", "params": { {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "list_projects", "arguments": {}, {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 4, "method": "tools/call", "params": {"name": "list_projects", "arguments": {"x": 1}, {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 5, "method": "tools/call", "params": {"name": "approve", "arguments": {}, {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 6, "method": "tools/list", "params": {"_meta": {"io.modelcontextprotocol/protocolVersion": "2099-01-01", "io.modelcontextprotocol/clientCapabilities": {} } } }
            {"jsonrpc": "2.0", "id": 7, "method": "tools/list", "params": {"_meta": {"io.modelcontextprotocol/protocolVersion": "2026-07-28"} } }
            {"jsonrpc": "2.0", "id": 8, "method": "tools/list"}

            """);
        Check.Equal("2026-07-28", (string?)Of(answers, 1)["result"]!["supportedVersions"]![0], "the version");
        Check.Equal("complete", (string?)Of(answers, 1)["result"]!["resultType"], "the kind of result");
        Check.Equal(AgentTools.All.Count, Of(answers, 2)["result"]!["tools"]!.AsArray().Count, "all tools");
        Check.True(Of(answers, 2)["result"]!["ttlMs"] is not null && Of(answers, 2)["result"]!["cacheScope"] is not null, "how long the list is good for");
        Check.Equal("tester list_projects", (string?)Of(answers, 3)["result"]!["content"]![0]!["text"], "the call");
        Check.Equal("1.2.3", (string?)Of(answers, 3)["result"]!["_meta"]!["io.modelcontextprotocol/serverInfo"]!["version"], "who answered");
        Check.Equal(true, (bool?)Of(answers, 4)["result"]!["isError"], "wrong arguments are for the agent to put right");
        Check.Equal(-32602, (int?)Of(answers, 5)["error"]!["code"], "a tool that isn't there");
        Check.Equal(-32022, (int?)Of(answers, 6)["error"]!["code"], "a version that isn't known");
        Check.Equal("2026-07-28", (string?)Of(answers, 6)["error"]!["data"]!["supported"]![0], "the version to use instead");
        Check.Equal(-32602, (int?)Of(answers, 7)["error"]!["code"], "capabilities are needed");
        Check.Equal(-32602, (int?)Of(answers, 8)["error"]!["code"], "no version and no handshake");
    }

    private static async Task Legacy()
    {
        var answers = await TalkAsync("""
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "older", "version": "1"}}}
            {"jsonrpc": "2.0", "method": "notifications/initialized"}
            {"jsonrpc": "2.0", "id": 2, "method": "tools/list"}
            {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "list_projects"}}
            {"jsonrpc": "2.0", "id": 4, "method": "ping"}
            {"jsonrpc": "2.0", "id": 5, "method": "resources/list"}

            """);
        Check.Equal(5, answers.Length, "an answer to each request and none to the notification");
        Check.Equal("2025-06-18", (string?)Of(answers, 1)["result"]!["protocolVersion"], "the version that was asked for");
        Check.Equal(AgentTools.All.Count, Of(answers, 2)["result"]!["tools"]!.AsArray().Count, "all tools");
        Check.True(Of(answers, 2)["result"]!["resultType"] is null, "nothing that is only known since later");
        Check.Equal("older list_projects", (string?)Of(answers, 3)["result"]!["content"]![0]!["text"], "the call");
        Check.True(Of(answers, 4)["result"] is JsonObject, "a sign of life");
        Check.Equal(-32601, (int?)Of(answers, 5)["error"]!["code"], "a method that isn't there");
        var other = await TalkAsync("""{"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "1999-01-01"}}""" + "\n");
        Check.Equal("2025-11-25", (string?)other[0]["result"]!["protocolVersion"], "the newest one with a handshake");
    }

    private static async Task Nonsense()
    {
        var answers = await TalkAsync("""
            {"jsonrpc": "2.0", "id": 1,
            [1, 2]
            {"id": 1, "method": "ping"}
            {"jsonrpc": 2, "id": 1, "method": "ping"}
            {"jsonrpc": "2.0", "id": null, "method": "ping"}
            {"jsonrpc": "2.0", "id": 1.5, "method": "ping"}
            {"jsonrpc": "2.0", "id": "x"}
            {"jsonrpc": "2.0", "id": "x", "result": {}}
            {"jsonrpc": "2.0", "method": "notifications/cancelled", "params": 3}

            """ + new string('a', AgentWire.LongestQuestion + 1) + "\n" + """
            {"jsonrpc": "2.0", "id": "last", "method": "ping"}

            """);
        Check.Equal(8, answers.Count(answer => answer["error"] is not null), "what is wrong is said");
        Check.Equal(-32700, (int?)answers.First(answer => answer["error"] is not null)["error"]!["code"], "what isn't JSON");
        Check.Equal("last", (string?)answers.Single(answer => answer["result"] is not null)["id"], "it still answers");
    }

    private static async Task HalfCharacters()
    {
        const string Half = "\\ud83d";
        var answers = await TalkAsync($$$"""
            {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "clientInfo": {"name": "{{{Half}}}"} }}
            {"jsonrpc": "2.0", "id": "{{{Half}}}", "method": "ping"}
            {"jsonrpc": "2.0", "id": 2, "method": "{{{Half}}}"}
            {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "reply", "arguments": {"project": "p", "note": 1, "text": "{{{Half}}}"}, {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 4, "method": "tools/call", "params": {"name": "reply", "arguments": {"{{{Half}}}": 1}, {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 5, "method": "tools/list", "params": { {{{Meta}}} }}

            """);
        Check.Equal(5, answers.Count(answer => answer["error"] is not null), "each is refused");
        Check.Equal(5, (int?)answers.Single(answer => answer["result"] is not null)["id"], "it still answers");
        Refused(() => AgentWire.Read(Encoding.UTF8.GetBytes($$"""{"version": 1, "tool": "reply", "client": "x", "arguments": {"text": "{{Half}}"} }""")));
    }

    private static Task CanBeUndone()
    {
        // The second object shows in neither shot.
        var scene = Two with { Pieces = Two.Pieces.Select(piece => piece.Id == "b" ? piece with { Hidden = true } : piece).ToArray() };
        bool Can(string changes)
        {
            var next = Apply(scene, "1", 0, changes);
            return SceneOrders.CanBeBroughtBack(scene, next, scene.Shots.Where(shot => ShotStill.Print(scene, shot) != ShotStill.Print(next, next.FindShot(shot.Id)!)).ToArray());
        }

        Check.True(Can("""[{"look": {"object": "a", "gloss": 0.5}}]"""), "a look");
        Check.True(Can("""[{"remove": {"object": "a"}}]"""), "an object that shows");
        Check.True(!Can("""[{"remove": {"object": "b"}}]"""), "an object that doesn't");
        Check.True(!Can("""[{"remove": {"object": "b"}}, {"look": {"object": "a", "gloss": 0.5}}]"""), "both at once");
        Check.True(!Can("""[{"shot": {"action": "Something else"}}]"""), "words");
        return Task.CompletedTask;
    }

    private static async Task Cancelled()
    {
        var wasStopped = false;
        var answers = await TalkAsync($$$"""
            {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": "list_projects", {{{Meta}}} }}
            {"jsonrpc": "2.0", "id": 1, "method": "tools/list", "params": { {{{Meta}}} }}
            {"jsonrpc": "2.0", "method": "notifications/cancelled", "params": {"requestId": 1}}
            {"jsonrpc": "2.0", "id": 2, "method": "ping"}

            """, async (_, cancel) =>
        {
            using var note = cancel.Register(() => wasStopped = true);
            await Task.Delay(Timeout.Infinite, cancel);
            return [];
        });
        Check.True(wasStopped, "the work is stopped");
        Check.Equal(2, answers.Length, "the answers");
        Check.Equal(-32600, (int?)Of(answers, 1)["error"]!["code"], "two requests can't have one id");
    }

    private static async Task Lines()
    {
        var reader = new LineReader(new Drops(Encoding.UTF8.GetBytes("one\n\ntoo long a line\nfour\nrest")), 6);
        Check.Equal("one", Encoding.UTF8.GetString((await reader.NextAsync(default))!.Value.Bytes.Span), "the first");
        Check.Equal(0, (await reader.NextAsync(default))!.Value.Bytes.Length, "an empty one");
        Check.True((await reader.NextAsync(default))!.Value.IsTooLong, "one that is too long");
        Check.Equal("four", Encoding.UTF8.GetString((await reader.NextAsync(default))!.Value.Bytes.Span), "the one after it");
        Check.True(await reader.NextAsync(default) is null, "the end");
    }

    private static async Task WithSocketAsync(Func<string, Task> body)
    {
        var folder = Directory.CreateTempSubdirectory("pixa").FullName;
        try
        {
            await body(Path.Combine(folder, "inner", "a.sock"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task Door() => WithSocketAsync(async path =>
    {
        using var door = new AgentDoor(path, (call, _) => call.Tool == "no" ? throw new AgentException("Not now.") : Task.FromResult(AgentWire.Say($"{call.Client}: {call.Arguments.GetProperty("é").GetInt32()}")));
        door.Open();
        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "only the user can use it");
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!), "only the user can enter");
        }

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(number => AgentLine.CallAsync(path, new AgentCall("yes", Json($$"""{"é": {{number}}}"""), "tester"), default)));
        Check.Equal("tester: 7", (string?)answers[7]["content"]![0]!["text"], "each gets its own answer");
        var refused = await AgentLine.CallAsync(path, new AgentCall("no", Json("{}"), "tester"), default);
        Check.Equal((true, "Not now."), ((bool)refused["isError"]!, (string?)refused["content"]![0]!["text"]), "a refusal with its reason");
        door.Dispose();
        Check.True(!File.Exists(path), "nothing is left behind");
        await Check.Throws<AgentException>(() => AgentLine.CallAsync(path, new AgentCall("yes", Json("{}"), "tester"), default), "it is closed");
    });

    private static Task OneDoor() => WithSocketAsync(path =>
    {
        static Task<JsonObject> Nothing(AgentCall call, CancellationToken cancel) => Task.FromResult(AgentWire.Say("ok"));
        using var first = new AgentDoor(path, Nothing);
        first.Open();
        using var second = new AgentDoor(path, Nothing);
        Refused(second.Open);
        Check.True(File.Exists(path), "the first one still has it");
        first.Dispose();

        // As if the app had crashed.
        using (var gone = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            gone.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        }

        File.WriteAllText(path, string.Empty);
        second.Open();
        Check.True(second.IsOpen, "the next one can open");
        return Task.CompletedTask;
    });

    private static Task HangUp() => WithSocketAsync(async path =>
    {
        var stopped = new TaskCompletionSource();
        using var door = new AgentDoor(path, async (_, cancel) =>
        {
            using var note = cancel.Register(stopped.SetResult);
            await Task.Delay(Timeout.Infinite, cancel);
            return [];
        });
        door.Open();
        using var leaving = new CancellationTokenSource(100);
        await Check.Throws<OperationCanceledException>(() => AgentLine.CallAsync(path, new AgentCall("yes", Json("{}"), "tester"), leaving.Token), "the caller gives up");
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    });

    private static Task Orders()
    {
        var scene = Apply(Two, "1", 0, """
            [
                {"look": {"object": "a", "gloss": 0.4, "paint": "FF8800"}},
                {"look": {"object": "a", "metal": 1}},
                {"look": {"group": "g", "glow": 2}},
                {"look": {"varnish": 0.5}},
                {"place": {"object": "b", "position": [1, 2, 3], "size": 2}},
                {"lamp": {"object": "lamp", "strength": 9, "aimAt": [0, 0, 0]}},
                {"light": {"sun": 1, "backdrop": "102030"}},
                {"camera": {"lens": 85, "turn": -30}},
                {"color": {"contrast": 1.2}},
                {"color": {"object": "a", "saturation": 0}},
                {"add": {"asset": "asset", "position": [4, 0, 0]}},
                {"addLamp": {"kind": "spot", "position": [0, 0, 2], "aimAt": [1, 0, 0], "strength": 3}},
                {"addLamp": {"kind": "tube", "position": [0, 0, 2], "falloff": 2, "diffuse": 0, "shine": 2, "shadow": 0.5, "image": "asset"}},
                {"light": {"diffuse": 0.5, "shine": 1, "shadow": 0, "sunColor": "FF0000", "fillColor": "ffffff"}},
                {"shot": {"action": "It rains", "length": 48}}
            ]
            """);
        var look = scene.Find("a")!.Look;
        Check.Equal((0.4f, "ff8800", 1f), (look.Gloss!.Value, look.Paint!, look.Metal!.Value), "a look adds up");
        Check.Equal(0f, look.Grade!.Saturation, "the colors of an object");
        Check.Equal((2f, 0.5f), (scene.GroupLooks["g"].Glow!.Value, scene.Look.Varnish!.Value), "wider looks");
        Check.Equal((new Triple(1, 3, -2), 2f), (scene.Find("b")!.Placement.Position, scene.Find("b")!.Placement.Size), "a place in the axes the user sees");
        Check.Equal(9f, scene.Find("l")!.Lamp!.Strength, "a lamp by its name");
        Check.Equal((1f, "102030", 1.2f), (scene.Light.Sun, scene.Light.BackdropColor, scene.Grade.Contrast), "light and color");
        Check.Equal((85f, -30f, Viewpoint.Default.Tilt), (scene.FindShot("1")!.View.Lens, scene.FindShot("1")!.View.Turn, scene.FindShot("1")!.View.Tilt), "the camera keeps what isn't named");
        Check.Equal(Viewpoint.Default with { Turn = 90 }, scene.FindShot("2")!.View, "the other camera");
        Check.Equal(("Vase", LampKind.Spot, 3f), (scene.Find("new0")!.Name, scene.Find("new1")!.Lamp!.Kind, scene.Find("new1")!.Lamp!.Strength), "what was added");
        Check.Equal(Lamp.Of(LampKind.Tube) with { Falloff = 2, Diffuse = 0, Shine = 2, Shadow = 0.5f, Picture = new PictureName("w", "i") }, scene.Find("new2")!.Lamp, "all a lamp can do");
        Check.Equal(1f, scene.Find("new2")!.Placement.Size, "a tube has a size");
        Check.Equal((0.5f, null, 0f, "ff0000", null), (scene.Light.SunDiffuse, scene.Light.SunShine, scene.Light.SunShadow, scene.Light.SunColor, scene.Light.SurroundColor), "the main light, where the usual is as if never set");
        Check.True(Apply(scene, "1", 0, """[{"lamp": {"object": "new2", "image": "none"}}]""").Find("new2")!.Lamp!.Picture is null, "without its image");
        Refused(() => Apply(scene, "1", 0, """[{"lamp": {"object": "new2", "image": "gone"}}]"""));
        Check.Equal((48, "It rains"), (scene.FindShot("1")!.Length, scene.FindShot("1")!.Action), "the shot");
        Check.Equal((Two.View, (string?)null, 0), (scene.View, scene.OpenShot, scene.Playhead), "what the user looks at stays");
        scene = Apply(scene, "1", 0, """[{"look": {"object": "a", "clear": true, "gloss": 0.1}}, {"remove": {"object": "b"}}]""");
        Check.Equal(Look.Unset with { Gloss = 0.1f }, scene.Find("a")!.Look, "a look that starts again");
        Check.True(scene.Find("b") is null, "what was removed");
        scene = Apply(scene, "1", 0, """[{"look": {"object": "a", "material": "marble"}}, {"look": {"material": "Wood"}}, {"look": {"group": "g", "material": "own"}}]""");
        Check.Equal(("Marble", "Wood", ReadyMade.AsInFile), (scene.Find("a")!.Look.Material!.Name, scene.Look.Material!.Name, scene.GroupLooks["g"].Material), "materials by their names");
        Check.True(Apply(scene, "1", 0, """[{"look": {"object": "a", "material": "none"}}]""").Find("a")!.Look.Material is null, "back to the wider one");
        Refused(() => Apply(scene, "1", 0, """[{"look": {"material": "Cheese"}}]"""));
        return Task.CompletedTask;
    }

    private static Task AllOrNone()
    {
        var message = Refused(() => Apply(Two, "1", 0, """[{"look": {"object": "a", "gloss": 0.4}}, {"look": {"object": "nobody", "gloss": 0.4}}]"""));
        Check.True(message.Contains("Nothing was changed. look (change 2)", StringComparison.Ordinal) && message.Contains("nobody", StringComparison.Ordinal), message);
        Refused(() => Apply(Two, "1", 0, """[{"look": {"object": "l", "gloss": 0.4}}]"""));
        Refused(() => Apply(Two, "1", 0, """[{"lamp": {"object": "a", "strength": 1}}]"""));
        Refused(() => Apply(Two, "1", 0, """[{"add": {"asset": "other"}}]"""));
        Refused(() => Apply(Two, "1", 0, """[{"look": {"group": "other", "gloss": 1}}]"""));
        Refused(() => Apply(Two, null, 0, """[{"camera": {"lens": 85}}]"""));
        var twins = Two with { Pieces = [.. Two.Pieces, Two.Pieces[0] with { Id = "c" }] };
        Refused(() => Apply(twins, "1", 0, $$"""[{"look": {"object": "{{Two.Pieces[0].Name.ToUpperInvariant()}}", "gloss": 1} }]"""));
        return Task.CompletedTask;
    }

    private static Task ForOneShot()
    {
        string Print(Scene scene, string shot) => ShotStill.Print(scene, scene.FindShot(shot)!);
        var before = (One: Print(Two, "1"), Other: Print(Two, "2"));
        foreach (var changes in new[]
        {
            """[{"place": {"object": "a", "position": [3, 0, 0], "for": "shot"}}]""",
            """[{"place": {"object": "a", "hidden": true, "for": "shot"}}]""",
            """[{"add": {"asset": "asset", "for": "shot"}}]""",
            """[{"addLamp": {"kind": "bulb", "position": [0, 0, 1], "for": "shot"}}]""",
            """[{"shot": {"ownLooks": true}}, {"look": {"object": "a", "paint": "000000"}}]""",
            """[{"shot": {"ownLight": true}}, {"light": {"sun": 0}}, {"lamp": {"object": "l", "strength": 1}}]""",
            """[{"shot": {"ownColor": true}}, {"color": {"contrast": 0.5}}]""",
            """[{"camera": {"distance": 9}}]""",
        })
        {
            var scene = Apply(Two, "1", 0, changes);
            Check.True(Print(scene, "1") != before.One, $"the shot looks different: {changes}");
            Check.Equal(before.Other, Print(scene, "2"), $"the other doesn't: {changes}");
        }

        Check.True(Print(Apply(Two, "1", 0, """[{"look": {"object": "a", "paint": "000000"}}]"""), "2") != before.Other, "a change to the scene is for all");
        return Task.CompletedTask;
    }

    private static Task AtFrame()
    {
        var scene = Apply(Two, "1", 24, """[{"place": {"object": "a", "position": [3, 0, 0], "for": "frame"}}, {"camera": {"distance": 9, "for": "frame"}}]""");
        var shot = scene.FindShot("1")!;
        Check.Equal("0 24", string.Join(' ', shot.Moves["a"].Select(key => key.Frame)), "it moves from where it stood");
        Check.Equal((new Triple(3, 0, 0), 9f), (shot.Moves["a"][1].Placement.Position, shot.ViewAt(24).Distance), "to where it is to be");
        Check.Equal(Two.Find("a")!.Placement, scene.Find("a")!.Placement, "in the scene it stands still");
        Refused(() => Apply(scene, "1", 0, """[{"place": {"object": "a", "position": [0, 0, 0], "for": "shot"}}]"""));
        Refused(() => Apply(scene, "1", 0, """[{"camera": {"distance": 3}}]"""));
        scene = Apply(scene, "1", 24, """[{"place": {"object": "a", "position": [5, 0, 0]}}]""");
        Check.Equal(5f, scene.FindShot("1")!.Moves["a"][1].Placement.Position.X, "what moves gets its key also without a word");
        return Task.CompletedTask;
    }

    private static Task ReportRules()
    {
        var scene = Two with
        {
            Rules =
            [
                new LookRule("1", "rim", Look.Unset) { Also = [new RuleTest("spot", RuleField.Kind, true)], TakesAny = true, Light = new LightChange { Brightness = 2, TurnsOff = true, Shadow = 0.5f } },
                new LookRule("2", "a", new Look { Gloss = 0.5f }),
                new LookRule("3", "b", new Look { Gloss = 1 }) { IsOff = true },
            ],
        };
        Check.Equal(
            """[{"conditions":[{"in":"anything","not":false,"words":"rim"},{"in":"kind","not":true,"words":"spot"}],"needs":"any","changesLights":{"timesAsBright":0,"shadow":0.5}},{"conditions":[{"in":"anything","not":false,"words":"a"}],"needs":"all","look":{"gloss":0.5}}]""",
            SceneReport.Of(scene, scene.FindShot("1")!, 0, _ => null, _ => null)["rules"]!.ToJsonString(),
            "rules");
        return Task.CompletedTask;
    }

    private static Task ReportFits()
    {
        var scene = Apply(Two, "1", 0, """[{"look": {"object": "a", "gloss": 0.4, "metal": 0.2}}, {"place": {"object": "b", "position": [1, 2, 3], "turn": [10, 20, 30], "stretch": [1, 2, 3]}}, {"color": {"hue": 20}}, {"light": {"shadow": 0.5}}, {"lamp": {"object": "l", "falloff": 1, "shine": 0, "image": "asset"}}]""");
        var report = SceneReport.Of(scene, scene.FindShot("1")!, 0, _ => "asset", _ => "Pots");
        var b = report["objects"]![1]!;
        Check.Equal("[1,2,3] [10,20,30] [1,2,3]", $"{b["position"]!.ToJsonString()} {b["turn"]!.ToJsonString()} {b["stretch"]!.ToJsonString()}", "places in the axes the user sees");
        string Without(JsonNode node, params string[] names) => new JsonObject(node.AsObject().Where(pair => !names.Contains(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, pair.Value?.DeepClone()))).ToJsonString();
        string WithObject(JsonNode node, string id) => $$"""{"object": "{{id}}", {{node.ToJsonString().TrimStart('{')}}""";
        var again = $$"""
            [
                {"light": {{report["light"]!.ToJsonString()}} },
                {"camera": {{report["camera"]!.ToJsonString()}} },
                {"color": {{report["color"]!.ToJsonString()}} },
                {"look": {{WithObject(report["objects"]![0]!["look"]!, "a")}} },
                {"place": {{WithObject(JsonNode.Parse(Without(b, "id", "name", "kind", "asset", "group", "look"))!, "b")}} },
                {"lamp": {{WithObject(JsonNode.Parse(Without(report["lamps"]![0]!, "id", "name", "kind", "position", "turn", "size"))!, "l")}} }
            ]
            """;
        Check.Equal(ShotStill.Print(scene, scene.FindShot("1")!), ShotStill.Print(Apply(scene, "1", 0, again), scene.FindShot("1")!), "sent back as it was, it changes nothing");
        return Task.CompletedTask;
    }

    /// <summary>Gives a byte at a time.</summary>
    private sealed class Drops(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..1], cancellationToken);
    }
}
