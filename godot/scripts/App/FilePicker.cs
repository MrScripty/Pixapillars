using Godot;

namespace Pixapillars.App;

/// <summary>Asks for files with the desktop's own window, or a simple one where there is none.</summary>
public sealed partial class FilePicker : Control
{
    private readonly FileDialog _dialog;

    public FilePicker(string title, (string Name, IReadOnlyList<string> Extensions) kind, bool several = false)
    {
        Visible = false;
        _dialog = new FileDialog
        {
            Title = title,
            ModeOverridesTitle = false,
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = several ? FileDialog.FileModeEnum.OpenFiles : FileDialog.FileModeEnum.OpenFile,
            UseNativeDialog = true,
            CurrentDir = OS.GetSystemDir(OS.SystemDir.Documents),
            Filters = [$"{string.Join(", ", kind.Extensions.Select(extension => $"*{extension}"))} ; {kind.Name}"],
        };
        AddChild(_dialog);
        _dialog.FileSelected += path => Chosen?.Invoke([path]);
        _dialog.FilesSelected += paths => Chosen?.Invoke(paths);
    }

    public event Action<IReadOnlyList<string>>? Chosen;

    public void Ask() => _dialog.PopupCenteredClamped(new Vector2I(900, 620));
}
