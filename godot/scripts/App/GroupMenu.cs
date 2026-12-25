using Godot;
using Pixapillars.Library;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>
/// The floating list for putting images in groups. A check marks groups that
/// have all of them already; choosing such a group takes them out again.
/// </summary>
public static class GroupMenu
{
    public const float Width = 280;

    public static void Open(Studio studio, PopoverLayer popovers, Control anchor, IReadOnlyList<GalleryImage> images, Action? done = null)
    {
        var book = studio.Book;
        if (!book.Groups.Any())
        {
            AskForGroup();
            return;
        }

        var list = new VBoxContainer().Gap(1);
        var fresh = new MenuRow(new Choice(string.Empty, "New group"), icon: "plus");
        fresh.Pressed += AskForGroup;
        list.AddChild(fresh);
        foreach (var project in book.Projects.Where(project => project.Groups.Count > 0).OrderByDescending(project => project == book.Current))
        {
            list.AddChild(Layouts.Pad(Layouts.Text(project.Name, 12, Palette.Muted), 10, 8, 10, 4));
            foreach (var group in project.Groups)
            {
                var isIn = images.All(image => group.Contains(image.Id));
                var row = new MenuRow(new Choice(group.Id, group.Name), isIn);
                row.Pressed += () =>
                {
                    popovers.Close();
                    _ = isIn ? book.TakeOutAsync([group], images) : book.AddAsync(group, images);
                    done?.Invoke();
                };
                list.AddChild(row);
            }
        }

        popovers.Open(anchor, list, fresh, Width);

        void AskForGroup()
        {
            var form = new NameForm(
                $"Add {Words.Count(images.Count, "image", "images")}",
                ProjectStore.LongestName,
                async names =>
                {
                    popovers.Close();
                    var project = await book.CreateProjectAsync(names[0]);
                    await book.AddAsync(await book.CreateGroupAsync(project, names[1]), images);
                    done?.Invoke();
                    return null;
                },
                ("Project", book.Current?.Name ?? string.Empty, "Castle game"),
                ("Group", string.Empty, "Furniture"));
            popovers.Open(anchor, Layouts.Pad(form, 8, 8, 8, 8), form.First, Width);
        }
    }
}
