using System.Text.Json;
using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.Tests;

public static class BrushTests
{
    private const int Size = 100;

    public static IEnumerable<(string, Func<Task>)> All =>
    [
        ("a brush cuts away and brings back", CutsAndKeeps),
        ("a stroke drawn in parts is the same as one drawn at once", DrawsInParts),
        ("a stroke that matches colors leaves other colors alone", MatchesColor),
        ("a stroke may leave the image", LeavesImage),
        ("an enlarged mask shows the same", Enlarges),
        ("the path of a brush survives being written", PathRoundTrip),
        ("a damaged path is refused", RefusesPath),
        ("strokes survive a restart, and a project without them still opens", Persists),
        ("a stroke can be undone by itself", Undone),
    ];

    private static Mask Whole() => MaskBrush.Enlarge(null, Size, Size);

    private static BrushStroke Line(bool keeps, float size = 0.1f, bool matches = false) =>
        new(keeps, size, matches, StrokePath.From(0.2f, 0.5f).To(0.5f, 0.5f).To(0.8f, 0.5f));

    private static Task CutsAndKeeps()
    {
        var mask = Whole();
        MaskBrush.Draw(mask, null, [Line(keeps: false)]);
        Check.True(!mask.Shows(0.35f, 0.5f) && !mask.Shows(0.5f, 0.58f), "along the line and to its sides");
        Check.True(mask.Shows(0.5f, 0.62f) && mask.Shows(0.05f, 0.5f), "not beyond");
        MaskBrush.Draw(mask, null, [new BrushStroke(true, 0.05f, false, StrokePath.From(0.5f, 0.5f))]);
        Check.True(mask.Shows(0.5f, 0.5f) && !mask.Shows(0.35f, 0.5f), "one dab brings back its place");
        return Task.CompletedTask;
    }

    private static Task DrawsInParts()
    {
        var (whole, parts) = (Whole(), Whole());
        var stroke = Line(keeps: false);
        MaskBrush.Draw(whole, null, [stroke]);
        var first = stroke with { Path = StrokePath.From(0.2f, 0.5f) };
        var second = stroke with { Path = first.Path.To(0.5f, 0.5f) };
        MaskBrush.Draw(parts, null, [first]);
        MaskBrush.Draw(parts, null, [second], 1);
        MaskBrush.Draw(parts, null, [stroke], 2);
        Check.True(whole.Values.SequenceEqual(parts.Values), "the same values");
        var dab = new BrushStroke(true, 0.2f, false, StrokePath.From(0.5f, 0.6f));
        var together = Whole();
        MaskBrush.Draw(together, null, [stroke, dab, second]);
        MaskBrush.Draw(whole, null, [dab]);
        MaskBrush.Draw(whole, null, [second]);
        Check.True(whole.Values.SequenceEqual(together.Values), "several at once keep their order");
        Check.True(stroke.Continues(second) && second.Continues(first) && !first.Continues(second), "each goes on from the one before");
        Check.True(!(stroke with { Size = 0.2f }).Continues(second), "another size is another stroke");
        return Task.CompletedTask;
    }

    private static Task MatchesColor()
    {
        // Grey, with a dark bar across the way.
        var rgb = new byte[Size * Size * 3];
        Array.Fill(rgb, (byte)150);
        for (var y = 0; y < Size; y++)
        {
            rgb.AsSpan(((y * Size) + 45) * 3, 30).Fill(30);
        }

        var mask = Whole();
        MaskBrush.Draw(mask, rgb, [Line(keeps: false, matches: true)]);
        Check.True(!mask.Shows(0.3f, 0.5f) && !mask.Shows(0.7f, 0.5f), "grey goes on both sides");
        Check.True(mask.Shows(0.5f, 0.5f), "the bar stays");
        return Task.CompletedTask;
    }

    private static Task LeavesImage()
    {
        var mask = Whole();
        MaskBrush.Draw(mask, new byte[Size * Size * 3], [new BrushStroke(false, 0.1f, true, StrokePath.From(-0.3f, -9).To(0.02f, 0.02f).To(3, 0.02f))]);
        Check.True(!mask.Shows(0.9f, 0.02f) && mask.Shows(0.5f, 0.5f), "the edge is cut");
        return Task.CompletedTask;
    }

    private static Task Enlarges()
    {
        var small = new Mask([0, 255, 0, 255], 2, 2);
        var large = MaskBrush.Enlarge(small, 64, 64);
        for (var x = 0.01f; x < 1; x += 0.02f)
        {
            Check.True(Math.Abs(small.At(x, 0.5f) - large.At(x, 0.5f)) < 3, $"at {x}");
        }

        Check.Equal((2048, 1024), MaskBrush.SizeFor(4096, 2048), "a large image");
        Check.Equal((1024, 768), MaskBrush.SizeFor(1024, 768), "another");
        return Task.CompletedTask;
    }

    private static Task PathRoundTrip()
    {
        var stroke = Line(keeps: true) with { Path = StrokePath.From(-0.25f, 1.25f).To(0.123f, 0.456f) };
        var again = JsonSerializer.Deserialize<BrushStroke>(JsonSerializer.Serialize(stroke))!;
        Check.True(again.Continues(stroke) && stroke.Continues(again), "the same stroke");
        Check.True(Math.Abs(again.Path[1].X - 0.123f) < 0.0001f && Math.Abs(again.Path[0].X + 0.25f) < 0.0001f, "exact enough");
        return Task.CompletedTask;
    }

    private static Task RefusesPath()
    {
        foreach (var damaged in new[] { null, string.Empty, "AAA=", "not base64!", new string('A', 400_000) })
        {
            Check.True(StrokePath.Read(damaged) is null, damaged?[..Math.Min(12, damaged.Length)] ?? "nothing");
        }

        return Task.CompletedTask;
    }

    private static Task Persists() => ProjectTests.InProjects(async (root, _, walls, store) =>
    {
        var piece = SceneTests.Shape("a", "g") with { Kind = PieceKind.Picture, Cutout = 0.3f, Strokes = [Line(false), Line(true, 0.02f, true)] };
        var project = new Project("p1", "Castle game", DateTimeOffset.Now);
        project.Keep(new Scene("s", "Yard", DateTimeOffset.Now) { Pieces = [piece, SceneTests.Shape("b", "g")] });
        await store.SaveAsync(project, default);
        var again = (await store.LoadAsync(walls, default)).Projects.Single().Scenes.Single();
        Check.True(again.Pieces[0].Strokes.Count == 2 && again.Pieces[0].Strokes.Zip(piece.Strokes).All(pair => pair.First.Continues(pair.Second)), "strokes");
        Check.Equal(SceneTests.Shape("b", "g"), again.Pieces[1], "a piece without any");

        // As the version before wrote it.
        var path = Path.Combine(root, "p1.json");
        project.Keep(again with { Pieces = [again.Pieces[1]] });
        await store.SaveAsync(project, default);
        var text = (await File.ReadAllTextAsync(path)).Replace("\"schemaVersion\": 6", "\"schemaVersion\": 3").Replace("\"strokes\": [],", string.Empty);
        Check.True(!text.Contains("strokes"), "none written");
        await File.WriteAllTextAsync(path, text);
        Check.Equal(0, (await store.LoadAsync(walls, default)).Projects.Single().Scenes.Single().Pieces.Single().Strokes.Count, "opened without strokes");
    });

    private static Task Undone()
    {
        var piece = SceneTests.Shape("a", "g") with { Kind = PieceKind.Picture };
        var draft = new SceneDraft(new Scene("s", "Yard", DateTimeOffset.Now) { Pieces = [piece] });
        foreach (var stroke in new[] { Line(false), Line(true) })
        {
            draft.Begin();
            draft.Change(scene => scene.With(_ => true, piece => piece with { Strokes = [.. piece.Strokes, stroke with { Path = StrokePath.From(0, 0) }] }));
            draft.Change(scene => scene.With(_ => true, piece => piece with { Strokes = [.. piece.Strokes.SkipLast(1), stroke] }));
            draft.Settle();
        }

        draft.Undo();
        Check.True(draft.Scene.Pieces[0].Strokes.Count == 1 && !draft.Scene.Pieces[0].Strokes[0].Keeps, "the first is left");
        draft.Undo();
        Check.True(!draft.Scene.Pieces[0].IsCut, "none is left");
        return Task.CompletedTask;
    }
}
