using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;
using Pixapillars.Usd;

namespace Pixapillars.App;

/// <summary>What the scene has to do with its USD file: where that is, and what of it isn't shown as it is there.</summary>
public static class UsdSheet
{
    public const float Width = 440;
    private const float ListHeight = 320;
    private const int MostPaths = 60;

    /// <summary>In this order, with what they are called.</summary>
    private static readonly IReadOnlyList<(string Kind, string Title)> Kinds =
    [
        ("gone", "Missing"), ("left out", "Not shown"), ("moving", "Moves in the file"), ("approximated", "Shown in another way"), ("choice", "Choices in the file"),
    ];

    public static void Open(Studio studio, PopoverLayer popovers, Control anchor)
    {
        var desk = studio.Desk;
        if (desk.Whole is not { } scene || desk.Project is not { } project)
        {
            return;
        }

        var box = new VBoxContainer().Gap(12);
        if (studio.Usd.OriginOf(scene) is not { } origin)
        {
            box.With(Layouts.Text("USD", 15, font: Fonts.Strong), Layouts.Paragraph("What was known about the file of this scene is gone. The scene itself is whole."));
            popovers.Open(anchor, Layouts.Pad(box, 8, 8, 8, 8), null, Width);
            return;
        }

        var isThere = File.Exists(origin.File);
        var name = Layouts.Text(Path.GetFileName(origin.File), 15, font: Fonts.Strong);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        name.TooltipText = origin.File;
        name.MouseFilter = Control.MouseFilterEnum.Pass;
        var folder = UiButton.OfIcon("folder", "Show the file");
        folder.Pressed += () => OS.ShellShowInFileManager(origin.File);
        folder.Disabled = !isThere;
        var moment = origin.Frame is { } frame ? $" What moves is shown at frame {frame:0.##}." : string.Empty;
        box.With(
            new HBoxContainer().Gap(8).With(name.Grow(), folder),
            Layouts.Paragraph(isThere ? $"The file is only read, never changed.{moment}" : "The file isn't there any more. The scene has its own copies of what it shows.", 13));

        box.AddChild(Differences(origin, desk, popovers));
        var again = new UiButton("Open again with every part by itself", "cube") { Disabled = !isThere };
        again.TooltipText = "Makes another scene in which each mesh is an object, also in what the file calls one whole";
        again.Pressed += () =>
        {
            popovers.Close();
            _ = studio.Usd.OpenAsync(origin.File, project, byPart: true);
        };
        box.AddChild(again);
        popovers.Open(anchor, Layouts.Pad(box, 8, 8, 8, 8), null, Width);
    }

    /// <summary>What isn't shown as it is in the file. What is said of several prims is said once.</summary>
    private static Control Differences(UsdOrigin origin, SceneDesk desk, PopoverLayer popovers)
    {
        if (origin.Missing.Count == 0)
        {
            return Layouts.Paragraph("Everything in it is shown as it is there.", 13);
        }

        var list = new VBoxContainer().Gap(4);
        foreach (var (kind, title) in Kinds)
        {
            var words = origin.Missing.Where(note => note.Kind == kind).GroupBy(note => note.Words).ToArray();
            if (words.Length == 0)
            {
                continue;
            }

            list.AddChild(Layouts.Pad(Layouts.Text(title, 13, Palette.Muted, Fonts.Medium), 0, 8, 0, 0));
            foreach (var group in words)
            {
                list.AddChild(Entry(group.Key, group.Select(note => note.Path).ToArray(), desk, popovers));
            }
        }

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true };
        scroll.AddChild(Layouts.Pad(list, 0, 0, 10, 0).Grow());
        scroll.CustomMinimumSize = new Vector2(0, Math.Min(ListHeight, 60 + (origin.Missing.DistinctBy(note => note.Words).Count() * 44)));
        return new VBoxContainer().Gap(4).With(Layouts.Text("What differs from the file", 14, font: Fonts.Medium), Layouts.Paragraph("All of this stays in the file.", 13), scroll);
    }

    private static Control Entry(string words, IReadOnlyList<string> paths, SceneDesk desk, PopoverLayer popovers)
    {
        var pieces = desk.Scene!.Pieces.Where(piece => piece.Prim is { } prim && paths.Any(path => IsIn(path, prim) || IsIn(prim, path))).ToArray();
        var text = Layouts.Paragraph(words.EndsWith('.') ? words : $"{words}.", 13, Palette.Text);
        var where = Layouts.Paragraph(paths.Count == 1 ? paths[0] : $"{paths[0]} and {paths.Count - 1} more", 12);
        where.AutowrapMode = TextServer.AutowrapMode.Off;
        where.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        where.TooltipText = string.Join('\n', paths.Take(MostPaths)) + (paths.Count > MostPaths ? $"\nand {paths.Count - MostPaths} more" : string.Empty);
        where.MouseFilter = Control.MouseFilterEnum.Pass;
        var row = new HBoxContainer().Gap(8).With(new VBoxContainer().Gap(1).With(text, where).Grow());
        if (pieces.Length > 0 && pieces.Length < desk.Scene.Pieces.Count)
        {
            var select = UiButton.OfIcon("target", pieces.Length == 1 ? $"Select {pieces[0].Name}" : $"Select these {pieces.Length} objects");
            select.Pressed += () =>
            {
                popovers.Close();
                for (var index = 0; index < pieces.Length; index++)
                {
                    desk.Select(pieces[index].Id, index > 0);
                }
            };
            row.AddChild(select);
        }

        return row;

        static bool IsIn(string inner, string outer) => inner == outer || inner.StartsWith(outer + "/", StringComparison.Ordinal);
    }
}
