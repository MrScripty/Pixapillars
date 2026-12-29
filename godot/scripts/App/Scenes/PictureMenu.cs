using Godot;
using Pixapillars.Scenes;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Offers all images of the project, to choose one for the scene.</summary>
public static class PictureMenu
{
    private const int Columns = 4;
    private const float Edge = 60;

    public static void Open(Studio studio, PopoverLayer popovers, Control anchor, Action<PictureName> chosen)
    {
        var grid = new GridContainer { Columns = Columns };
        foreach (var image in studio.Desk.Project!.Images.Reverse())
        {
            var tile = new PictureTile(studio, image, Edge, asImage: true) { AccessibilityName = $"Image {image.Number}" };
            tile.Pressed += () =>
            {
                popovers.Close();
                chosen(new PictureName(image.Wall.Id, image.Id));
            };
            grid.AddChild(tile);
        }

        if (grid.GetChildCount() == 0)
        {
            popovers.Open(anchor, Layouts.Pad(Layouts.Paragraph("Add images to a group of this project first."), 8, 8, 8, 8), null, GroupMenu.Width);
            return;
        }

        popovers.Open(anchor, Layouts.Pad(grid, 6, 6, 6, 6), (Control)grid.GetChild(0), (Columns * (Edge + 4)) + 32);
    }
}
