using Pixapillars.Library;
using Pixapillars.Scenes;

namespace Pixapillars.App;

/// <summary>Finds what the scenes of a project only name.</summary>
public sealed class SceneSource(Studio studio, Func<Project?> project) : ISceneSource
{
    public GalleryImage? Find(PictureName name) => studio.Walls.FirstOrDefault(wall => wall.Id == name.Wall)?.Find(name.Image);

    public PieceText TextOf(Piece piece)
    {
        var image = piece.Picture is { } name ? Find(name) : null;
        return new PieceText(piece.Name, GroupName(piece.Group), image?.Prompt ?? piece.Block?.Prompt, image?.Labels.Select(label => label.Label).ToArray());
    }

    public string? GroupName(string? id) => project()?.Groups.FirstOrDefault(group => group.Id == id)?.Name;
}
