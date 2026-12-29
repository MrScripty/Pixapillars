using Godot;

namespace Pixapillars.Ui;

/// <summary>Line icons drawn for this app on a 24-unit grid, rendered at the size they are shown.</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Shapes = new(StringComparer.Ordinal)
    {
        ["lock"] = "<rect x='6' y='11' width='12' height='8.500' rx='2'/><path d='M8.500 11V8.500a3.500 3.500 0 0 1 7 0V11'/>",
        ["unlock"] = "<rect x='6' y='11' width='12' height='8.500' rx='2'/><path d='M8.500 11V8a3.500 3.500 0 0 1 6.800-1.200'/>",
        ["dice"] = "<rect x='5' y='5' width='14' height='14' rx='3'/><g fill='#fff' stroke='none'><circle cx='9' cy='9' r='1.300'/><circle cx='15' cy='9' r='1.300'/><circle cx='12' cy='12' r='1.300'/><circle cx='9' cy='15' r='1.300'/><circle cx='15' cy='15' r='1.300'/></g>",
        ["play"] = "<path d='M8 5.5v13l10.5-6.5z' fill='#fff'/>",
        ["stop"] = "<rect x='6.5' y='6.5' width='11' height='11' rx='2' fill='#fff'/>",
        ["pause"] = "<rect x='7' y='6' width='3.500' height='12' rx='1' fill='#fff' stroke='none'/><rect x='13.500' y='6' width='3.500' height='12' rx='1' fill='#fff' stroke='none'/>",
        ["record"] = "<circle cx='12' cy='12' r='5.500' fill='#fff' stroke='none'/>",
        ["key"] = "<path d='M12 5l7 7-7 7-7-7z'/>",
        ["key-before"] = "<path d='M14.500 7l5 5-5 5-5-5zM5.500 7v10'/>",
        ["key-after"] = "<path d='M9.500 7l5 5-5 5-5-5zM18.500 7v10'/>",
        ["cut"] = "<circle cx='7' cy='7' r='2.300'/><circle cx='7' cy='17' r='2.300'/><path d='M9 8.500L19 17M9 15.500L19 7'/>",
        ["sound"] = "<path d='M5 10v4h3l4 3.500v-11L8 10z' fill='#fff'/><path d='M15 9.500a3.500 3.500 0 0 1 0 5M17.300 7.200a6.800 6.800 0 0 1 0 9.600'/>",
        ["film"] = "<rect x='4.500' y='6' width='15' height='12' rx='2'/><path d='M8.500 6v12M15.500 6v12M4.500 12h4M15.500 12h4'/>",
        ["pen"] = "<path d='M5 19l1-4L15.500 5.500l3 3L9 18zM13.500 7.500l3 3'/>",
        ["fit"] = "<path d='M5 7v10M19 7v10M8 12h8M10 9.500L7.500 12l2.500 2.500M14 9.500l2.500 2.500-2.500 2.500'/>",
        ["chevron"] = "<path d='M7 10l5 5 5-5'/>",
        ["check"] = "<path d='M5.5 12.5l4.5 4.5 8.5-9.5'/>",
        ["close"] = "<path d='M6.5 6.5l11 11M17.5 6.5l-11 11'/>",
        ["heart"] = "<path d='M12 19.5C5.5 15.2 4 12 4 9.2A4.2 4.2 0 0 1 12 7.4a4.2 4.2 0 0 1 8 1.8c0 2.800-1.500 6-8 10.300z'/>",
        ["heart-full"] = "<path d='M12 19.5C5.5 15.2 4 12 4 9.2A4.2 4.2 0 0 1 12 7.4a4.2 4.2 0 0 1 8 1.8c0 2.800-1.500 6-8 10.300z' fill='#fff'/>",
        ["folder"] = "<path d='M4 7.500a2 2 0 0 1 2-2h3.500l2 2.500H18a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z'/>",
        ["trash"] = "<path d='M5 7.500h14M9.500 7.500V5h5v2.500M7 7.500l.8 11.500h8.400L17 7.500M10.500 11v5M13.500 11v5'/>",
        ["left"] = "<path d='M14.500 6l-6 6 6 6'/>",
        ["right"] = "<path d='M9.500 6l6 6-6 6'/>",
        ["swap"] = "<path d='M7 8h11l-3-3M17 16H6l3 3'/>",
        ["reuse"] = "<path d='M5 12a7 7 0 0 1 12-4.900L19 9M19 5v4h-4M19 12a7 7 0 0 1-12 4.900L5 15M5 19v-4h4'/>",
        ["copy"] = "<rect x='9' y='9' width='10' height='10' rx='2'/><path d='M6 15a1 1 0 0 1-1-1V7a2 2 0 0 1 2-2h7a1 1 0 0 1 1 1'/>",
        ["grid-small"] = "<path d='M5 5h3v3H5zM10.500 5h3v3h-3zM16 5h3v3h-3zM5 10.500h3v3H5zM10.500 10.500h3v3h-3zM16 10.500h3v3h-3zM5 16h3v3H5zM10.500 16h3v3h-3zM16 16h3v3h-3z' fill='#fff' stroke='none'/>",
        ["grid-large"] = "<path d='M5 5h6v6H5zM13 5h6v6h-6zM5 13h6v6H5zM13 13h6v6h-6z' fill='#fff' stroke='none'/>",
        ["search"] = "<circle cx='11' cy='11' r='5.500'/><path d='M15.200 15.200L19.500 19.500'/>",
        ["settings"] = "<path d='M4.500 8h8M17.500 8h2M4.500 16h2M11.500 16h8'/><circle cx='15' cy='8' r='2.500'/><circle cx='9' cy='16' r='2.500'/>",
        ["cube"] = "<path d='M12 4l7 4v8l-7 4-7-4V8zM5 8l7 4 7-4M12 12v8'/>",
        ["cube-full"] = "<path d='M12 4l7 4v8l-7 4-7-4V8z' fill='#fff'/><path d='M5 8l7 4 7-4M12 12v8' stroke='#222'/>",
        ["tag"] = "<path d='M5 5.500h6.500l7.500 7.500-6 6L5 11.500z'/><circle cx='8.700' cy='9' r='1' fill='#fff'/>",
        ["edit"] = "<path d='M5.500 18.500l.8-3.800L15.500 5.500l3 3-9.200 9.200z'/>",
        ["rename"] = "<path d='M4.500 17.500L8.500 7l4 10.500M6 14h5M17 6v12M15 6h4M15 18h4'/>",
        ["minus"] = "<path d='M6 12h12'/>",
        ["more"] = "<g fill='#fff' stroke='none'><circle cx='6.500' cy='12' r='1.600'/><circle cx='12' cy='12' r='1.600'/><circle cx='17.500' cy='12' r='1.600'/></g>",
        ["plus"] = "<path d='M12 6v12M6 12h12'/>",
        ["undo"] = "<path d='M8 5.500L4.500 9 8 12.500M5 9h8.500a5 5 0 0 1 0 10H9'/>",
        ["redo"] = "<path d='M16 5.500L19.500 9 16 12.500M19 9h-8.500a5 5 0 0 0 0 10H15'/>",
        ["eye"] = "<path d='M3.500 12S6.500 6.500 12 6.500 20.500 12 20.500 12 17.500 17.500 12 17.500 3.500 12 3.500 12z'/><circle cx='12' cy='12' r='2.500'/>",
        ["eye-off"] = "<path d='M5 8.500S7.500 13 12 13s7-4.500 7-4.500M7 12l-1.800 2.500M12 13v3M17 12l1.800 2.500'/>",
        ["lamp"] = "<path d='M9.500 16.500c0-2-2.500-3-2.500-6a5 5 0 0 1 10 0c0 3-2.500 4-2.500 6zM10 19.500h4'/>",
        ["spot"] = "<path d='M9.500 4.500h5l1 5h-7zM8.500 9.500L5 19.500M15.500 9.500L19 19.500'/>",
        ["panel"] = "<path d='M5 5.500h14v6H5zM7 14.500v3M12 14.500v5M17 14.500v3'/>",
        ["disc"] = "<ellipse cx='12' cy='8' rx='7.500' ry='3.500'/><path d='M7 14.500v3M12 14.500v5M17 14.500v3'/>",
        ["tube"] = "<rect x='3.500' y='10' width='17' height='4' rx='2'/><path d='M7 6.500v-2M12 6.500v-2M17 6.500v-2M7 17.500v2M12 17.500v2M17 17.500v2'/>",
        ["image"] = "<rect x='4.500' y='5.500' width='15' height='13' rx='2'/><path d='M5 16l4-4 3 3 3-3.500 4 4.500'/><circle cx='9' cy='9' r='.8'/>",
        ["scene"] = "<path d='M4 17.500l5-3 11 3M4 17.500V6.500l5 3v5M9 9.500l11-3v11'/>",
        ["camera"] = "<rect x='3.500' y='8' width='11.500' height='9' rx='2'/><path d='M15 11.500l5-2.500v7l-5-2.500'/>",
        ["compare"] = "<rect x='4.500' y='5.500' width='15' height='13' rx='2'/><path d='M12 4v16'/><path d='M12 5.500h5.500a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H12z' fill='#fff'/>",
        ["brush"] = "<path d='M19.500 4.500L11 13M9 12.500a3 3 0 0 1 2.500 3c0 2.500-2 4-6.500 4 1.200-1 1.200-2 1.200-3.500A3 3 0 0 1 9 12.500z'/>",
        ["target"] = "<circle cx='12' cy='12' r='6.500'/><path d='M12 3.500v4M12 16.500v4M3.500 12h4M16.500 12h4'/>",
        ["progress-todo"] = "<circle cx='12' cy='12' r='6.500' stroke-dasharray='2.800 2.300'/>",
        ["progress-doing"] = "<circle cx='12' cy='12' r='6.500'/><path d='M12 5.500a6.500 6.500 0 0 1 0 13z' fill='#fff' stroke='none'/>",
        ["progress-review"] = "<circle cx='12' cy='12' r='6.500'/><circle cx='12' cy='12' r='2.600' fill='#fff' stroke='none'/>",
        ["progress-approved"] = "<circle cx='12' cy='12' r='7.300' fill='#fff' stroke='none'/><path d='M8.700 12.300l2.400 2.400 4.300-4.900' stroke='#1c1c1c' stroke-width='2'/>",
        ["note"] = "<path d='M5 6.500h14v9.500h-7l-3.500 3v-3H5z'/>",
        ["history"] = "<path d='M5 12a7 7 0 1 0 2.200-5.100L5 9M5 5v4h4M12 8.500V12l2.500 1.800'/>",
        ["up"] = "<path d='M12 18V6.500M6.500 12L12 6.500l5.500 5.500'/>",
    };

    private static readonly Dictionary<(string, int), Texture2D> Cache = [];

    public static void DrawIcon(this Control control, string name, Vector2 center, float size, Color color)
    {
        var scale = control.GetTree().Root.ContentScaleFactor;
        var texture = Get(name, Math.Max(1, (int)MathF.Round(size * scale)));
        control.DrawTextureRect(texture, new Rect2(center - new Vector2(size / 2, size / 2), size, size), false, color);
    }

    private static Texture2D Get(string name, int pixels)
    {
        if (Cache.TryGetValue((name, pixels), out var cached))
        {
            return cached;
        }

        var svg = "<svg xmlns='http://www.w3.org/2000/svg' width='24' height='24' viewBox='0 0 24 24' fill='none' "
            + $"stroke='#fff' stroke-width='1.700' stroke-linecap='round' stroke-linejoin='round'>{Shapes[name]}</svg>";
        using var image = new Image();
        image.LoadSvgFromString(svg, pixels / 24f);
        return Cache[(name, pixels)] = ImageTexture.CreateFromImage(image);
    }
}
