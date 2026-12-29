using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Lays the board out on pages of A4 and saves them as one PDF or as images.</summary>
public sealed partial class BoardExport(Studio studio, SceneRenderer renderer, ShotPictures pictures, CanvasItem screen) : Node
{
    /// <summary>A4 across with 210 pixels to an inch.</summary>
    private static readonly Vector2I Paper = new(2456, 1737);
    private readonly SubViewport _desk = new() { RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Disable3D = true };

    public bool IsBusy { get; private set; }

    public override void _Ready() => AddChild(_desk);

    /// <summary>Saves the board of the open scene and shows where it is.</summary>
    public async Task ExportAsync(bool asPdf)
    {
        if (IsBusy || studio.Desk is not { Project: { } project, Whole: { Shots.Count: > 0 } scene })
        {
            return;
        }

        IsBusy = true;
        var page = new Page();
        try
        {
            studio.Say("Laying out the board…");
            while (!pictures.IsComplete)
            {
                if (studio.Desk.Whole?.Id != scene.Id)
                {
                    return;
                }

                await Frames.DrawnAsync(screen);
            }

            scene = studio.Desk.Whole!;
            _desk.Size = Paper;
            page.Size = Paper;
            _desk.AddChild(page);
            var layout = Page.LayoutOf(scene.FrameShape.Aspect);
            var perPage = layout.Columns * layout.Rows;
            var count = (scene.Shots.Count + perPage - 1) / perPage;
            var pages = new List<Image>();
            for (var index = 0; index < count; index++)
            {
                page.Show(scene, project.Name, pictures.Find, index, count);
                await Frames.DrawnAsync(() =>
                {
                    _desk.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                    screen.QueueRedraw();
                });
                pages.Add(_desk.GetTexture().GetImage());
            }

            var folder = renderer.Folder(project);
            var name = $"{scene.Name} board";
            var path = await Task.Run(() => asPdf ? SavePdf(folder, name, pages) : SaveImages(folder, name, pages));
            studio.Say($"The board was saved as {Path.GetFileName(path)}.");
            OS.ShellShowInFileManager(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            studio.Say($"The board couldn't be saved. {error.Message.TrimEnd('.')}.");
        }
        finally
        {
            page.QueueFree();
            _desk.Size = new Vector2I(2, 2);
            IsBusy = false;
        }
    }

    private static string SavePdf(string folder, string name, IReadOnlyList<Image> pages)
    {
        var path = Free(folder, name, ".pdf");
        using var file = new MemoryStream();
        PdfBook.Write(file, pages.Select(page => (page.SaveJpgToBuffer(0.92f), page.GetWidth(), page.GetHeight())).ToArray(), 841.89, 595.28);
        File.WriteAllBytes(path, file.ToArray());
        return path;
    }

    private static string SaveImages(string folder, string name, IReadOnlyList<Image> pages)
    {
        var first = Free(folder, name, ".png");
        for (var index = 0; index < pages.Count; index++)
        {
            File.WriteAllBytes(index == 0 ? first : Free(folder, name, ".png"), pages[index].SavePngToBuffer());
        }

        return first;
    }

    private static string Free(string folder, string name, string extension)
    {
        Directory.CreateDirectory(folder);
        name = AssetExport.SafeName(name);
        return Enumerable.Range(1, int.MaxValue - 1).Select(number => Path.Combine(folder, $"{name}-{number:000}{extension}")).First(path => !File.Exists(path));
    }

    /// <summary>One page of the board, dark on white.</summary>
    private sealed partial class Page : Control
    {
        private const float Border = 110;
        private const float Gap = 56;
        private const float Top = 210;
        private const float WordsHeight = 250;
        private static readonly Color Ink = new("1c1c1c");
        private static readonly Color Pale = new("6e6e6e");
        private Scene? _scene;
        private string _project = string.Empty;
        private Func<string, Texture2D?> _pictureOf = _ => null;
        private int _index;
        private int _count;

        public static (int Columns, int Rows, float Width) LayoutOf(float aspect)
        {
            // As many columns as give the pictures a good size, and the rows that fit then.
            var columns = aspect >= 1.2f ? 3 : aspect >= 0.8f ? 4 : 6;
            var width = (Paper.X - (2 * Border) - ((columns - 1) * Gap)) / columns;
            return (columns, Math.Max(1, (int)((Paper.Y - Top - 70) / ((width / aspect) + WordsHeight))), width);
        }

        public void Show(Scene scene, string project, Func<string, Texture2D?> pictureOf, int index, int count)
        {
            (_scene, _project, _pictureOf, _index, _count) = (scene, project, pictureOf, index, count);
            QueueRedraw();
        }

        public override void _Draw()
        {
            DrawRect(new Rect2(Vector2.Zero, Size), Colors.White);
            if (_scene is not { } scene)
            {
                return;
            }

            var timeline = new Timeline(scene);
            this.DrawText(scene.Name, Border, 1500, Fonts.Strong, 52, Ink, 100);
            this.DrawText($"{_project}, {Words.Count(scene.Shots.Count, "shot", "shots")}, {Timeline.Code(timeline.Length, scene.FrameRate)} at {scene.FrameRate} frames per second", Border, 1700, Fonts.Regular, 28, Pale, 158);
            var note = $"{DateTime.Now:d}     {_index + 1} / {_count}";
            var noteWidth = Fonts.Regular.GetStringSize(note, fontSize: 28).X;
            this.DrawText(note, Size.X - Border - noteWidth, noteWidth + 4, Fonts.Regular, 28, Pale, 100);

            var (columns, rows, width) = LayoutOf(scene.FrameShape.Aspect);
            var height = width / scene.FrameShape.Aspect;
            foreach (var placed in timeline.Shots.Skip(_index * columns * rows).Take(columns * rows))
            {
                var cell = placed.Index - (_index * columns * rows);
                DrawShot(placed, new Rect2(Border + (cell % columns * (width + Gap)), Top + (cell / columns * (height + WordsHeight)), width, height), scene.FrameRate);
            }
        }

        private void DrawShot(PlacedShot placed, Rect2 place, int rate)
        {
            var shot = placed.Shot;
            if (_pictureOf(shot.Id) is { } picture)
            {
                DrawTextureRect(picture, place, tile: false);
            }

            DrawRect(place, Pale, filled: false, width: 2);
            var y = place.End.Y + 34;
            var time = $"{shot.Length / (double)rate:0.0} s";
            var timeWidth = Fonts.Regular.GetStringSize(time, fontSize: 27).X;
            this.DrawText($"{placed.Index + 1}   {shot.Name}", place.Position.X, place.Size.X - timeWidth - 20, Fonts.Strong, 29, Ink, y);
            this.DrawText(time, place.End.X - timeWidth, timeWidth + 4, Fonts.Regular, 27, Pale, y);

            var at = new Vector2(place.Position.X, y + 24);
            foreach (var (words, color, lines) in new[] { (shot.Action, Ink, 3), (shot.Dialogue.Length > 0 ? $"“{shot.Dialogue}”" : string.Empty, Pale, 2) })
            {
                if (words.Length > 0)
                {
                    using var paragraph = new TextParagraph { Width = place.Size.X, MaxLinesVisible = lines, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
                    paragraph.AddString(words, Fonts.Regular, 26);
                    paragraph.Draw(GetCanvasItem(), at, color);
                    at.Y += paragraph.GetSize().Y + 6;
                }
            }
        }
    }
}
