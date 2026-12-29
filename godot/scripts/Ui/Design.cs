using Godot;

namespace Pixapillars.Ui;

/// <summary>
/// Colours. The greys are exactly neutral so they never tint how an image is
/// judged; the safelight amber is kept for the main action, focus and images
/// being made.
/// </summary>
public static class Palette
{
    public static readonly Color Wall = new("222222");
    public static readonly Color Panel = new("2c2c2c");
    public static readonly Color Raised = new("393939");
    public static readonly Color Lifted = new("474747");
    public static readonly Color Line = new("404040");
    public static readonly Color Text = new("f3f3f3");
    public static readonly Color Muted = new("adadad");
    public static readonly Color Faint = new("8a8a8a");
    public static readonly Color Safelight = new("ffb224");
    public static readonly Color OnSafelight = new("241700");
    public static readonly Color Leaf = new("8bd450");
    public static readonly Color OnLeaf = new("12230a");
    public static readonly Color Working = new("7db7ff");
    public static readonly Color Looking = new("d39bff");
    public static readonly Color Danger = new("ff8a75");
}

/// <summary>Motion follows one curve: quick to answer, soft to settle.</summary>
public static class Motion
{
    public const float Quick = 22;
    public const float Smooth = 13;
    private static readonly Lazy<bool> ReducedSetting = new(() => DisplayServer.AccessibilityShouldReduceAnimation() == 1);

    /// <summary>Whether the desktop asks apps to avoid animation.</summary>
    public static bool Reduced => ReducedSetting.Value;

    public static float Approach(float value, float target, double delta, float speed)
    {
        if (Reduced || Math.Abs(target - value) < 0.002f)
        {
            return target;
        }

        return Mathf.Lerp(value, target, 1 - MathF.Exp(-speed * (float)delta));
    }

    public static Rect2 Approach(Rect2 value, Rect2 target, double delta, float speed)
    {
        if (Reduced || (value.Position.DistanceSquaredTo(target.Position) < 0.05f && value.Size.DistanceSquaredTo(target.Size) < 0.05f))
        {
            return target;
        }

        var weight = 1 - MathF.Exp(-speed * (float)delta);
        return new Rect2(value.Position.Lerp(target.Position, weight), value.Size.Lerp(target.Size, weight));
    }
}

public static class Fonts
{
    private static readonly Lazy<FontFile> Family = new(() => new FontFile
    {
        Data = Godot.FileAccess.GetFileAsBytes("res://assets/fonts/Figtree.ttf"),
        Hinting = TextServer.Hinting.Light,
        Fallbacks = [new SystemFont { FontNames = ["Noto Sans", "sans-serif"] }],
    });

    public static Font Regular { get; } = Weight(420);

    public static Font Medium { get; } = Weight(540);

    public static Font Strong { get; } = Weight(660);

    private static FontVariation Weight(int weight)
    {
        var tags = TextServerManager.GetPrimaryInterface();
        return new FontVariation
        {
            BaseFont = Family.Value,
            VariationOpentype = new Godot.Collections.Dictionary { [tags.NameToTag("wght")] = weight },

            // Digits of one width keep counters and timers from jittering.
            OpentypeFeatures = new Godot.Collections.Dictionary { [tags.NameToTag("tnum")] = 1 },
        };
    }
}

public static class Boxes
{
    public static StyleBoxFlat Round(Color color, int radius, float horizontal = 0, float vertical = 0) => new()
    {
        BgColor = color,
        CornerRadiusTopLeft = radius,
        CornerRadiusTopRight = radius,
        CornerRadiusBottomLeft = radius,
        CornerRadiusBottomRight = radius,
        CornerDetail = 8,
        ContentMarginLeft = horizontal,
        ContentMarginRight = horizontal,
        ContentMarginTop = vertical,
        ContentMarginBottom = vertical,
    };

    public static StyleBoxFlat Outline(Color color, int radius, int width, float horizontal = 0, float vertical = 0)
    {
        var box = Round(Colors.Transparent, radius, horizontal, vertical);
        box.DrawCenter = false;
        box.BorderColor = color;
        box.SetBorderWidthAll(width);
        return box;
    }

    public static void DrawFocusRing(this Control control, float strength, int radius)
    {
        if (strength <= 0.01f)
        {
            return;
        }

        control.DrawStyleBox(
            Outline(Palette.Safelight with { A = strength }, radius, 2),
            new Rect2(Vector2.Zero, control.Size));
    }
}

public static class AppTheme
{
    public static Theme Build()
    {
        var theme = new Theme { DefaultFont = Fonts.Regular, DefaultFontSize = 14 };
        var clear = new ImageTexture();
        clear.SetImage(Image.CreateEmpty(18, 18, false, Image.Format.Rgba8));

        theme.SetColor("font_color", "Label", Palette.Text);

        foreach (var type in new[] { "LineEdit", "TextEdit" })
        {
            var vertical = type == "LineEdit" ? 7 : 12;
            theme.SetStylebox("normal", type, Boxes.Round(Palette.Raised, 9, 12, vertical));
            theme.SetStylebox("read_only", type, Boxes.Round(Palette.Raised with { A = 0.5f }, 9, 12, vertical));
            theme.SetStylebox("focus", type, Boxes.Outline(Palette.Safelight, 9, 2, 12, vertical));
            theme.SetColor("font_color", type, Palette.Text);
            theme.SetColor("font_placeholder_color", type, Palette.Faint with { A = 1 });
            theme.SetColor("caret_color", type, Palette.Safelight);
            theme.SetColor("selection_color", type, Palette.Safelight with { A = 0.32f });
            theme.SetColor("font_selected_color", type, Palette.Text);
        }

        theme.SetConstant("line_spacing", "TextEdit", 5);
        theme.SetConstant("caret_width", "TextEdit", 2);
        theme.SetConstant("caret_width", "LineEdit", 2);

        foreach (var type in new[] { "VScrollBar", "HScrollBar" })
        {
            var track = Boxes.Round(Colors.Transparent, 3, 3, 3);
            theme.SetStylebox("scroll", type, track);
            theme.SetStylebox("scroll_focus", type, track);
            theme.SetStylebox("grabber", type, Boxes.Round(Palette.Lifted, 3, 3, 3));
            theme.SetStylebox("grabber_highlight", type, Boxes.Round(Palette.Faint, 3, 3, 3));
            theme.SetStylebox("grabber_pressed", type, Boxes.Round(Palette.Muted, 3, 3, 3));
        }

        theme.SetStylebox("panel", "ScrollContainer", new StyleBoxEmpty());
        theme.SetStylebox("focus", "ScrollContainer", new StyleBoxEmpty());
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled", "focus", "hover_pressed" })
        {
            theme.SetStylebox(state, "Button", new StyleBoxEmpty());
        }

        // The slider draws itself; these only reserve its shape.
        foreach (var part in new[] { "slider", "grabber_area", "grabber_area_highlight" })
        {
            theme.SetStylebox(part, "HSlider", new StyleBoxEmpty());
        }

        foreach (var part in new[] { "grabber", "grabber_highlight", "grabber_disabled" })
        {
            theme.SetIcon(part, "HSlider", clear);
        }

        theme.SetStylebox("panel", "TooltipPanel", Boxes.Round(new Color("121212"), 7, 10, 6));
        theme.SetColor("font_color", "TooltipLabel", Palette.Text);
        theme.SetFontSize("font_size", "TooltipLabel", 13);

        theme.SetStylebox("panel", "PopupMenu", Boxes.Round(Palette.Raised, 9, 6, 6));
        theme.SetStylebox("hover", "PopupMenu", Boxes.Round(Palette.Lifted, 6, 6, 4));
        return theme;
    }
}

public static class Layouts
{
    public static Label Text(string text, int size = 14, Color? color = null, Font? font = null)
    {
        var label = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeFontOverride("font", font ?? Fonts.Regular);
        label.AddThemeColorOverride("font_color", color ?? Palette.Text);
        return label;
    }

    public static Label Paragraph(string text, int size = 14, Color? color = null)
    {
        var label = Text(text, size, color ?? Palette.Muted);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.AddThemeConstantOverride("line_spacing", 4);
        return label;
    }

    public static T Gap<T>(this T box, int separation)
        where T : BoxContainer
    {
        box.AddThemeConstantOverride("separation", separation);
        return box;
    }

    public static T With<T>(this T parent, params Control[] children)
        where T : Control
    {
        foreach (var child in children)
        {
            parent.AddChild(child);
        }

        return parent;
    }

    public static T Grow<T>(this T control, bool horizontal = true, bool vertical = false)
        where T : Control
    {
        if (horizontal)
        {
            control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        if (vertical)
        {
            control.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        }

        return control;
    }

    public static MarginContainer Pad(Control child, int left, int top, int right, int bottom)
    {
        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        margin.AddThemeConstantOverride("margin_left", left);
        margin.AddThemeConstantOverride("margin_top", top);
        margin.AddThemeConstantOverride("margin_right", right);
        margin.AddThemeConstantOverride("margin_bottom", bottom);
        margin.AddChild(child);
        return margin;
    }

    public static T Fill<T>(this T control)
        where T : Control
    {
        control.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        return control;
    }
}

public static class Words
{
    public static string Count(int number, string singular, string plural) =>
        number == 1 ? $"1 {singular}" : $"{number:N0} {plural}";

    public static string Duration(double seconds) => seconds switch
    {
        < 1 => "under a second",
        < 90 => $"{Math.Round(seconds):0} s",
        < 600 => $"{Math.Floor(Math.Round(seconds) / 60):0} min {Math.Round(seconds) % 60:0} s",
        < 5400 => $"{Math.Round(seconds / 60):0} min",
        _ => $"{seconds / 3600:0.#} h",
    };

    public static string When(DateTimeOffset moment)
    {
        var local = moment.LocalDateTime;
        var days = (DateTime.Now.Date - local.Date).Days;
        return days switch
        {
            0 => $"Today {local:t}",
            1 => "Yesterday",
            < 7 => $"{days} days ago",
            _ => local.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture),
        };
    }
}
