using Godot;
using Pixapillars.Infrastructure;
using Pixapillars.Models;

namespace Pixapillars.Controllers;

public partial class MainController
{
    private Control? BuildImageTileControl(ImageRecord image)
    {
        var tile = new PanelContainer
        {
            CustomMinimumSize = new Vector2(FeedLayout.TileWidth, FeedLayout.TileHeight),
            TooltipText = image.LocalPath,
            FocusMode = FocusModeEnum.All,
            MouseDefaultCursorShape = CursorShape.PointingHand,
        };

        var content = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        content.AddThemeConstantOverride("separation", ImageTileContentGap);

        var thumbnailTexture = LoadThumbnailTexture(image);
        var thumbnail = new TextureRect
        {
            CustomMinimumSize = new Vector2(0.0f, FeedLayout.ThumbnailHeight),
            Texture = thumbnailTexture,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        content.AddChild(thumbnail);

        var label = new Label
        {
            Text = BuildImageTileText(image, thumbnailTexture != null),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        label.AddThemeFontSizeOverride("font_size", TileFontSize);
        content.AddChild(label);

        tile.AddChild(content);
        tile.GuiInput += inputEvent => HandleImageTileInput(inputEvent, image.Id);
        return tile;
    }

    private void HandleImageTileInput(InputEvent inputEvent, string imageId)
    {
        if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            HandleImageSelected(imageId);
        }
    }

    private Texture2D? LoadThumbnailTexture(ImageRecord image)
    {
        var resolvedThumbnailPath = ImageDisplayPathResolver.ResolveThumbnailOrFallback(image);
        if (resolvedThumbnailPath == null)
        {
            return null;
        }

        if (_thumbnailCache.TryGetValue(resolvedThumbnailPath, out var cachedTexture))
        {
            return cachedTexture;
        }

        var thumbnailImage = Image.LoadFromFile(resolvedThumbnailPath);
        if (thumbnailImage == null || thumbnailImage.IsEmpty())
        {
            return null;
        }

        var texture = ImageTexture.CreateFromImage(thumbnailImage);
        _thumbnailCache[resolvedThumbnailPath] = texture;
        return texture;
    }

    private static string BuildImageTileText(ImageRecord image, bool thumbnailAvailable)
    {
        var selectedPrefix = string.Empty;
        var displayName = BuildPreviewText(Path.GetFileName(image.LocalPath), ImageTileNamePreviewLength);
        var thumbnailSuffix = thumbnailAvailable ? string.Empty : "\nthumbnail unavailable";
        var heartSuffix = image.IsHearted ? "\nhearted" : string.Empty;
        var groupSuffix = image.GroupIds.Count == 0
            ? string.Empty
            : $"\n{image.GroupIds.Count} group(s)";
        return $"{selectedPrefix}{displayName}{thumbnailSuffix}{heartSuffix}{groupSuffix}";
    }
}
