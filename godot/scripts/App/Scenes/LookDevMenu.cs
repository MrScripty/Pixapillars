using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The way to the scenes from everywhere but the projects: the scenes there
/// are and a new one. Without any scene yet it goes straight to a new one.
/// </summary>
public static class LookDevMenu
{
    /// <summary>Asks which scene to open. The images are put in the chosen one.</summary>
    public static void Open(Studio studio, PopoverLayer popovers, Control anchor, IReadOnlyList<GalleryImage> images, Action<Project, Scene, IReadOnlyList<(GalleryImage Image, PictureGroup? Group)>> chosen)
    {
        var book = studio.Book;
        if (book.Projects.All(project => project.Scenes.Count == 0))
        {
            Start();
            return;
        }

        var list = new VBoxContainer().Gap(1);
        var fresh = new MenuRow(new Choice(string.Empty, "New scene", images.Count == 0 ? null : $"With {Words.Count(images.Count, "image", "images")}"), icon: "plus");
        fresh.Pressed += Start;
        list.AddChild(fresh);
        foreach (var project in book.Projects.Where(project => project.Scenes.Count > 0).OrderByDescending(project => project == book.Current))
        {
            list.AddChild(Layouts.Pad(Layouts.Text(project.Name, 12, Palette.Muted), 10, 8, 10, 4));
            foreach (var scene in project.Scenes.OrderByDescending(scene => scene.CreatedAt))
            {
                var row = new MenuRow(new Choice(scene.Id, images.Count == 0 ? scene.Name : $"Add to {scene.Name}"), icon: "scene");
                row.Pressed += () =>
                {
                    popovers.Close();
                    chosen(project, scene, WithGroups(project));
                };
                list.AddChild(row);
            }
        }

        popovers.Open(anchor, list, fresh, GroupMenu.Width);

        async void Start()
        {
            popovers.Close();
            var (project, scene) = await book.StartSceneAsync();
            chosen(project, scene, WithGroups(project));
        }

        // Its group gives an object the look of that group; the open one says which is meant if it is in several.
        (GalleryImage Image, PictureGroup? Group)[] WithGroups(Project project) => images
            .Select(image => (image, project.Groups.Where(group => group.Contains(image.Id)).OrderByDescending(group => group == studio.Open).FirstOrDefault()))
            .ToArray();
    }
}
