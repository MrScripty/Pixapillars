using Godot;
using Pixapillars.Library;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The user's projects, each with its groups, and what can be done with a whole one.</summary>
public partial class ProjectsPanel : VBoxContainer
{
    private const float Indent = 16;
    private readonly Studio _studio;
    private readonly PopoverLayer _popovers;
    private readonly FilePicker _usdFiles;
    private Project? _usdHome;
    private readonly VBoxContainer _rows = new VBoxContainer().Gap(4);
    private readonly Label _empty = Layouts.Paragraph(
        "A project collects the images you want to use, sorted into groups such as furniture or plants.\n\n"
        + "Select images on a wall, then choose Add to group. A group can be opened like a wall, turned into 3D models at once, copied to a folder or put in a scene.");

    public ProjectsPanel(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        _popovers = popovers;
        var fresh = new UiButton("New project", "plus");
        fresh.Pressed += () => Ask(fresh, "Create project", "Project", string.Empty, "Castle game", async name =>
        {
            _studio.Show(await _studio.Book.CreateProjectAsync(name));
            return null;
        });
        _usdFiles = new FilePicker("Open a USD file", ("USD files", UsdDesk.Extensions));
        _usdFiles.Chosen += paths => _ = _studio.Usd.OpenAsync(paths[0], _usdHome);
        var usd = new UiButton("Open a USD file", "scene") { TooltipText = "Makes a scene of it. The file itself is never changed." };
        usd.Pressed += () => AskForUsd(null);
        this.Gap(12).With(_empty, _rows, fresh, usd, _usdFiles);
        studio.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to work on a scene. A new one comes with the images to put in it.</summary>
    public event Action<Project, Scene, IReadOnlyList<(GalleryImage Image, PictureGroup? Group)>>? SceneOpened;

    /// <summary>The user wants to see how far everything in a project is.</summary>
    public event Action<Project>? TrackAsked;

    /// <summary>The user opened a group or project.</summary>
    public event Action? Opened;

    /// <summary>The user wants to describe a change to the images of the opened group or project.</summary>
    public event Action? ChangeAsked;

    private void AskForUsd(Project? project)
    {
        _usdHome = project;
        _usdFiles.Ask();
    }

    private void Refresh()
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        // Each project, then its groups, then its scenes.
        var lines = _studio.Book.Projects.SelectMany(project => project.Groups.Prepend<object>(project).Concat(project.Scenes.Select(scene => (project, scene)).Cast<object>())).ToArray();
        _empty.Visible = lines.Length == 0;
        while (_rows.GetChildCount() > lines.Length)
        {
            var last = _rows.GetChild(_rows.GetChildCount() - 1);
            _rows.RemoveChild(last);
            last.QueueFree();
        }

        while (_rows.GetChildCount() < lines.Length)
        {
            _rows.AddChild(new Line(this));
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var line = (Line)_rows.GetChild(index);
            if (lines[index] is (Project project, Scene scene))
            {
                line.Show(project, scene);
            }
            else
            {
                line.Show((IPictureSet)lines[index]);
            }
        }
    }

    private void Open(IPictureSet set)
    {
        _studio.Show(set);
        Opened?.Invoke();
    }

    private void OpenMenu(Control anchor, IPictureSet set)
    {
        var images = set.Images;
        var missing = images.Where(image => image.Shape is null).Reverse().ToArray();
        var cannotMake = _studio.CannotMakeShape ?? (images.Count == 0 ? "There are no images in it yet" : missing.Length == 0 ? "All images have one" : null);
        var noun = set is Project ? "project" : "group";
        var list = new VBoxContainer().Gap(1);
        if (set is Project project)
        {
            Add("New group", null, "plus", true, () => Ask(anchor, "Create group", "Group", string.Empty, "Furniture", async name =>
            {
                Open(await _studio.Book.CreateGroupAsync(project, name));
                return null;
            }));
        }

        if (set is Project whole)
        {
            Add("Shots and assets", "Status, versions and what uses what", "tag", true, () =>
            {
                _popovers.Close();
                TrackAsked?.Invoke(whole);
            });
        }

        var home = set as Project ?? ((PictureGroup)set).Project;
        Add(set is Project ? "New scene" : "Put in a new scene", set is Project ? "Combine objects, light and color" : "All of its images and 3D models", "scene", set is Project || images.Count > 0, () =>
            Ask(anchor, "Create scene", "Scene", set is Project ? string.Empty : NameOf(set), "Courtyard", async name =>
            {
                var scene = await _studio.Book.CreateSceneAsync(home, name);
                _popovers.Close();
                SceneOpened?.Invoke(home, scene, set is PictureGroup group ? group.Images.Select(image => (image, (PictureGroup?)group)).ToArray() : []);
                return null;
            }));
        if (set is Project forUsd)
        {
            Add("Open a USD file", "As a new scene", "scene", true, () =>
            {
                _popovers.Close();
                AskForUsd(forUsd);
            });
        }

        Add("Make 3D models", cannotMake ?? $"{Words.Count(missing.Length, "image", "images")} without one", "cube", cannotMake is null, () =>
        {
            _popovers.Close();
            Open(set);
            _ = _studio.MakeShapesAsync(missing);
        });
        Add("Change images", "Makes a new version of each", "edit", images.Count > 0, () =>
        {
            _popovers.Close();
            Open(set);
            ChangeAsked?.Invoke();
        });
        Add("Copy files to a folder", "PNG images and GLB 3D models", "folder", images.Count > 0, () =>
        {
            _popovers.Close();
            _ = _studio.Book.ExportAsync(set);
        });
        Add("Rename", null, "rename", true, () => Ask(anchor, "Rename", noun == "project" ? "Project" : "Group", NameOf(set), string.Empty, async name =>
            await _studio.Book.RenameAsync(set, name) ? null : $"There is already a {noun} with this name."));
        Add($"Delete {noun}", _studio.Book.CannotDelete(set), "trash", _studio.Book.CannotDelete(set) is null, () => Confirm(anchor, set, noun));
        _popovers.Open(anchor, list, null, GroupMenu.Width);

        void Add(string label, string? detail, string icon, bool enabled, Action chosen)
        {
            var row = new MenuRow(new Choice(label, label, detail, Enabled: enabled), icon: icon);
            row.Pressed += chosen;
            list.AddChild(row);
        }
    }

    private void OpenSceneMenu(Control anchor, Project project, Scene scene)
    {
        var list = new VBoxContainer().Gap(1);
        Add("Duplicate", "To try another version", "copy", () =>
        {
            _popovers.Close();
            _ = _studio.Book.DuplicateSceneAsync(project, scene);
        });
        Add("Rename", null, "rename", () => Ask(anchor, "Rename", "Scene", scene.Name, string.Empty, async name =>
            await _studio.Book.RenameSceneAsync(project, scene, name) ? null : "There is already a scene with this name."));
        Add("Delete scene", null, "trash", () => Confirm(anchor, "Delete scene", $"Delete {scene.Name}? Its images and 3D models stay.", () => _studio.Book.DeleteSceneAsync(project, scene)));
        _popovers.Open(anchor, list, null, GroupMenu.Width);

        void Add(string label, string? detail, string icon, Action chosen)
        {
            var row = new MenuRow(new Choice(label, label, detail), icon: icon);
            row.Pressed += chosen;
            list.AddChild(row);
        }
    }

    private void Confirm(Control anchor, IPictureSet set, string noun)
    {
        var scenes = set is Project { Scenes.Count: > 0 } project ? $" Its {Words.Count(project.Scenes.Count, "scene is", "scenes are")} deleted too." : string.Empty;
        Confirm(anchor, $"Delete {noun}", $"Delete {NameOf(set)}? The images and 3D models stay on their walls.{scenes}", () => _studio.Book.DeleteAsync(set));
    }

    private void Confirm(Control anchor, string action, string question, Func<Task> delete)
    {
        var button = new UiButton(action, "trash", ButtonKind.Danger);
        button.Pressed += () =>
        {
            _popovers.Close();
            _ = delete();
        };
        var content = new VBoxContainer().Gap(12).With(Layouts.Paragraph(question, 14, Palette.Text), button);
        _popovers.Open(anchor, Layouts.Pad(content, 8, 8, 8, 8), button, GroupMenu.Width);
    }

    /// <summary>Asks for one name; the answer returns what is wrong with it, or null.</summary>
    private void Ask(Control anchor, string action, string label, string text, string example, Func<string, Task<string?>> answer)
    {
        var form = new NameForm(
            action,
            ProjectStore.LongestName,
            async names =>
            {
                var problem = await answer(names[0]);
                if (problem is null)
                {
                    _popovers.Close();
                }

                return problem;
            },
            (label, text, example));
        _popovers.Open(anchor, Layouts.Pad(form, 8, 8, 8, 8), form.First, GroupMenu.Width);
    }

    private static string NameOf(IPictureSet set) => set is PictureGroup group ? group.Name : set.Title;

    /// <summary>A row and the button with what can be done to it.</summary>
    private sealed partial class Line : HBoxContainer
    {
        private readonly Control _indent = new() { CustomMinimumSize = new Vector2(Indent, 0) };
        private readonly SetRow _row;
        private (Project Project, Scene Scene)? _scene;

        public Line(ProjectsPanel panel)
        {
            _row = new SetRow(panel._studio, right: 40);
            _row.Pressed += () =>
            {
                if (_scene is { } open)
                {
                    panel.SceneOpened?.Invoke(open.Project, open.Scene, []);
                }
                else
                {
                    panel.Open(_row.Shown!);
                }
            };
            var more = UiButton.OfIcon("more", "More");
            more.Pressed += () =>
            {
                if (_scene is { } shown)
                {
                    panel.OpenSceneMenu(more, shown.Project, shown.Scene);
                }
                else
                {
                    panel.OpenMenu(more, _row.Shown!);
                }
            };
            (more.AnchorLeft, more.AnchorRight, more.AnchorTop, more.AnchorBottom) = (1, 1, 0.5f, 0.5f);
            (more.OffsetLeft, more.OffsetRight, more.OffsetTop, more.OffsetBottom) = (-42, -6, -18, 18);
            _row.AddChild(more);
            this.Gap(0).With(_indent, _row.Grow());
        }

        public void Show(IPictureSet set)
        {
            _scene = null;
            _indent.Visible = set is PictureGroup;
            _row.Show(set, NameOf(set), set is Project project ? Words.Count(project.Groups.Count, "group", "groups") : null);
        }

        public void Show(Project project, Scene scene)
        {
            _scene = (project, scene);
            _indent.Visible = true;
            _row.ShowScene(scene.Name, $"Scene, {Words.Count(scene.Pieces.Count, "object", "objects")}");
        }
    }
}
