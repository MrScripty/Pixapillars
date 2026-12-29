using Godot;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>One node of a material as it is drawn: what comes out of it, and what goes in with the values that aren't wired.</summary>
public sealed partial class NodeCard : GraphNode
{
    private const float Width = 236;
    private const float RowHeight = 27;

    /// <summary>A port, drawn large so that it stays round when the nodes are seen from near.</summary>
    private static readonly Lazy<Texture2D> Dot = new(() =>
    {
        const string shape = "<svg xmlns='http://www.w3.org/2000/svg' width='12' height='12'><circle cx='6' cy='6' r='5' fill='#fff' stroke='#222' stroke-width='1.500'/></svg>";
        return DpiTexture.CreateFromString(shape);
    });

    private readonly PopoverLayer _popovers;
    private readonly List<Row> _rows = [];
    private readonly List<string> _inputs = [];
    private readonly List<string?> _outputs = [];

    /// <param name="outputs">What others take from it. Only needed for a kind that isn't known.</param>
    public NodeCard(ShaderNode node, IEnumerable<string?> outputs, PopoverLayer popovers)
    {
        (Node, _popovers) = (node, popovers);
        var kind = NodeKinds.Find(node.Kind);
        IsKnown = kind is not null;
        kind ??= new NodeKind(
            node.Kind,
            node.Kind,
            string.Empty,
            [],
            [.. node.Inputs.Select(input => new NodeSlot(input.Name, input.Name, Wire.Color))],
            [.. outputs.Append(null).Distinct().Select(output => new NodeOutput(output ?? "out", Wire.Color, string.Empty))]);
        Kind = kind;
        CustomMinimumSize = new Vector2(Width, 0);
        Resizable = false;
        AccessibilityName = node.Label ?? kind.Label;
        Decorate();

        var bar = GetTitlebarHBox();
        foreach (var child in bar.GetChildren().OfType<Control>())
        {
            child.Visible = false;
        }

        var title = Layouts.Text(node.Label ?? kind.Label, 13, font: Fonts.Strong).Grow();
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        bar.AddChild(Layouts.Pad(title, 4, 4, 0, 4).Grow());
        if ((IsKnown ? kind.Approximation : "This kind of node isn't known here, so what it does is left out. It stays in the material here, but isn't written into files.") is { } note)
        {
            var mark = Layouts.Text(IsKnown ? "≈" : "?", 16, IsKnown ? Palette.Safelight : Palette.Danger, Fonts.Strong);
            mark.MouseFilter = MouseFilterEnum.Stop;
            mark.CustomMinimumSize = new Vector2(20, 0);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            mark.TooltipText = mark.AccessibilityName = IsKnown ? $"Shown approximately. {note}" : note;
            bar.AddChild(mark);
        }

        if (kind.Types.Count > 1)
        {
            var works = new Dropdown(popovers, "Works with") { CustomMinimumSize = new Vector2(0, 26) };
            works.Show(kind.Types.Select(type => new Choice($"{type}", NameOf(type))).ToArray(), $"{kind.TypeOf(node)}", string.Empty);
            works.Chosen += type => Edit(old => old with { Type = Enum.Parse<Wire>(type) == kind.Types[0] ? null : Enum.Parse<Wire>(type) });
            AddRow(works);
        }

        foreach (var output in kind.Outputs)
        {
            var type = output.Type ?? kind.TypeOf(node);
            var label = Layouts.Text(kind.Outputs.Count == 1 ? NameOf(type) : Words(output), 13, Palette.Muted);
            label.HorizontalAlignment = HorizontalAlignment.Right;
            AddRow(label, output: type);
            _outputs.Add(output == kind.Outputs[0] ? null : output.Name);
        }

        foreach (var slot in kind.Inputs)
        {
            var type = slot.Type ?? kind.TypeOf(node);
            var row = new Row(this, slot, type);
            _rows.Add(row);
            if (slot.IsFixed || slot.IsImage)
            {
                AddRow(row);
            }
            else
            {
                AddRow(row, input: type);
                _inputs.Add(slot.Name);
            }
        }

        Update(node);
        GuiInput += @event =>
        {
            if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } press)
            {
                MenuAsked?.Invoke(this, press.GlobalPosition);
                AcceptEvent();
            }
        };
    }

    public ShaderNode Node { get; private set; }

    public NodeKind Kind { get; }

    public bool IsKnown { get; }

    /// <summary>A change of the node, with what kind of change it is when many of it follow each other.</summary>
    public event Action<string, Func<ShaderNode, ShaderNode>, string?>? Edited;

    /// <summary>A drag of a number begins, or ends, perhaps with everything as before.</summary>
    public event Action? Held;

    public event Action<bool>? LetGo;

    /// <summary>The user wants to choose an image for an input.</summary>
    public event Action<string, string, Control>? ImageAsked;

    public event Action<NodeCard, Vector2>? MenuAsked;

    /// <summary>The input that a port stands for. Ports are counted without the rows that have none.</summary>
    public string InputAt(int port) => _inputs[port];

    /// <summary>Null for the usual output.</summary>
    public string? OutputAt(int port) => _outputs[port];

    public int PortOf(NodeInput input) => _inputs.IndexOf(input.Name);

    public int PortOf(string? output) => _outputs.IndexOf(output) is >= 0 and var port ? port : Kind.Outputs.ToList().FindIndex(made => made.Name == output);

    /// <summary>Whether another version of the node has the same rows and ports.</summary>
    public bool CanShow(ShaderNode node) => node.Kind == Node.Kind && node.Type == Node.Type && node.Label == Node.Label
        && (IsKnown || node.Inputs.Select(input => input.Name).SequenceEqual(Node.Inputs.Select(input => input.Name)));

    public void Update(ShaderNode node)
    {
        Node = node;
        foreach (var row in _rows)
        {
            row.Update();
        }

        ResetSize();
    }

    public static Color ColorOf(Wire type) => type switch
    {
        Wire.Number => new Color("c4c4c4"),
        Wire.Place => new Color("8fd3a8"),
        Wire.Vector => new Color("86a8ff"),
        Wire.Color => new Color("f0cf5a"),
        _ => new Color("f08f6a"),
    };

    public static string NameOf(Wire type) => type switch
    {
        Wire.Number => "Number",
        Wire.Place => "Place",
        Wire.Vector => "Vector",
        Wire.Color => "Color",
        _ => "Surface",
    };

    private static string Words(NodeOutput output) => output.Name switch
    {
        "out" => NameOf(output.Type ?? Wire.Surface),
        "outr" => "Red",
        "outg" => "Green",
        "outb" => "Blue",
        "outx" => "X",
        "outy" => "Y",
        var name => char.ToUpperInvariant(name[0]) + name[1..].Replace('_', ' '),
    };

    private void Edit(Func<ShaderNode, ShaderNode> change, string? kind = null) => Edited?.Invoke(Node.Id, change, kind);

    private void AddRow(Control row, Wire? input = null, Wire? output = null)
    {
        row.CustomMinimumSize = new Vector2(row.CustomMinimumSize.X, Math.Max(row.CustomMinimumSize.Y, RowHeight));
        AddChild(row);
        SetSlot(
            GetChildCount() - 1,
            input is not null,
            (int)(input ?? Wire.Number),
            ColorOf(input ?? Wire.Number),
            output is not null,
            (int)(output ?? Wire.Number),
            ColorOf(output ?? Wire.Number));
    }

    private void Decorate()
    {
        StyleBoxFlat Body(Color border)
        {
            var box = Boxes.Round(Palette.Panel, 9, 14, 6);
            (box.CornerRadiusTopLeft, box.CornerRadiusTopRight, box.BorderColor) = (0, 0, border);
            (box.BorderWidthLeft, box.BorderWidthRight, box.BorderWidthBottom, box.ContentMarginBottom) = (1, 1, 1, 9);
            return box;
        }

        StyleBoxFlat Head(Color border)
        {
            var box = Boxes.Round(Palette.Raised, 9, 10, 2);
            (box.CornerRadiusBottomLeft, box.CornerRadiusBottomRight, box.BorderColor) = (0, 0, border);
            (box.BorderWidthLeft, box.BorderWidthRight, box.BorderWidthTop) = (1, 1, 1);
            return box;
        }

        AddThemeStyleboxOverride("panel", Body(Palette.Line));
        AddThemeStyleboxOverride("panel_selected", Body(Palette.Safelight));
        AddThemeStyleboxOverride("panel_focus", new StyleBoxEmpty());
        AddThemeStyleboxOverride("titlebar", Head(Palette.Line));
        AddThemeStyleboxOverride("titlebar_selected", Head(Palette.Safelight));
        AddThemeStyleboxOverride("slot", new StyleBoxEmpty());
        AddThemeConstantOverride("separation", 3);
        AddThemeConstantOverride("port_h_offset", 0);
        AddThemeIconOverride("port", Dot.Value);
    }

    /// <summary>One input with its name and, unless something is wired to it, its value.</summary>
    private sealed partial class Row : HBoxContainer
    {
        private readonly NodeCard _card;
        private readonly NodeSlot _slot;
        private readonly Wire _type;
        private readonly Control? _value;
        private readonly Action<ShaderNode> _show = _ => { };

        public Row(NodeCard card, NodeSlot slot, Wire type)
        {
            (_card, _slot, _type) = (card, slot, type);
            this.Gap(4);
            var label = Layouts.Text(slot.Label, 13, Palette.Muted).Grow();
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.CustomMinimumSize = new Vector2(40, 0);
            AddChild(label);
            (_value, _show) = !card.IsKnown || type == Wire.Surface ? (null, _show)
                : slot.IsImage ? Image()
                : slot.Choices is { } choices ? Choices(choices)
                : slot.Given != Given.Nothing ? (Layouts.Text(slot.Given switch { Given.Place => "Place on object", Given.Point => "Point", _ => "The object's" }, 12, Palette.Faint), _show)
                : type == Wire.Color ? Color()
                : Numbers();
            if (_value is not null)
            {
                AddChild(_value);
            }
        }

        public void Update()
        {
            if (_value is not null)
            {
                _value.Visible = _card.Node.Find(_slot.Name)?.From is null;
                _show(_card.Node);
            }
        }

        private (Control, Action<ShaderNode>) Image()
        {
            var choose = new UiButton("Choose image", null, height: 26);
            choose.Pressed += () => _card.ImageAsked?.Invoke(_card.Node.Id, _slot.Name, choose);
            return (choose, node =>
            {
                var file = node.Find(_slot.Name)?.Image;
                choose.Show(file is null ? "Choose image" : Short(file), null, ButtonKind.Filled);
                choose.TooltipText = file ?? "An image file, or an image of the project";
            }
            );
        }

        /// <summary>The name without the part of its fingerprint.</summary>
        private static string Short(string file)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            name = name.LastIndexOf('-') is > 0 and var end ? name[..end] : name;
            return name.Length > 14 ? $"{name[..13]}…" : name;
        }

        private (Control, Action<ShaderNode>) Choices(IReadOnlyList<string> choices)
        {
            var field = new Dropdown(_card._popovers, _slot.Label) { CustomMinimumSize = new Vector2(112, 26) };
            field.Chosen += value => _card.Edit(node => NetworkEdits.Set(node, _slot, [float.Parse(value, System.Globalization.CultureInfo.InvariantCulture)]));
            return (field, node => field.Show(
                choices.Select((choice, index) => new Choice($"{index}", choice)).ToArray(),
                $"{Math.Clamp((int)NetworkEdits.ValueOf(node, _slot)[0], 0, choices.Count - 1)}",
                string.Empty));
        }

        private (Control, Action<ShaderNode>) Color()
        {
            // Materials count light, and screens show it with a curve.
            var swatch = new Swatch(_card._popovers, _slot.Label) { CustomMinimumSize = new Vector2(60, 24) };
            swatch.Changed += hex =>
            {
                var color = new Color(hex).SrgbToLinear();
                _card.Edit(node => NetworkEdits.Set(node, _slot, [Round(color.R), Round(color.G), Round(color.B)]), _slot.Name);
            };
            return (swatch, node =>
            {
                var value = NetworkEdits.ValueOf(node, _slot);
                swatch.Show(new Color(Math.Clamp(value[0], 0, 1), Math.Clamp(value[1], 0, 1), Math.Clamp(value[2], 0, 1)).LinearToSrgb());
                swatch.TooltipText = string.Join("  ", value.Select(number => number.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture)));
            }
            );
        }

        private (Control, Action<ShaderNode>) Numbers()
        {
            var count = _type switch { Wire.Number => 1, Wire.Place => 2, _ => 3 };
            var box = new HBoxContainer().Gap(3);
            var fields = new NumberField[count];
            for (var place = 0; place < count; place++)
            {
                var at = place;
                var name = count == 1 ? _slot.Label : $"{_slot.Label} {"XYZ"[place]}";
                var field = fields[place] = new NumberField(name, _slot.IsWhole ? 0 : 3, count == 1 ? 76 : 44) { PerPixel = _slot.IsWhole ? 0.05 : Math.Max(0.002, (_slot.High - _slot.Low) / 300) };
                field.CustomMinimumSize = new Vector2(field.CustomMinimumSize.X, 24);
                field.AddThemeFontSizeOverride("font_size", 12);
                field.AddThemeConstantOverride("minimum_character_width", 0);
                field.AddThemeStyleboxOverride("normal", Boxes.Round(Palette.Raised, 7, 5, 2));
                field.AddThemeStyleboxOverride("focus", Boxes.Outline(Palette.Safelight, 7, 2, 5, 2));
                if (_slot.IsWhole)
                {
                    field.DragRange = (_slot.Low, _slot.High);
                }

                field.DragStarted += () => _card.Held?.Invoke();
                field.DragEnded += cancelled => _card.LetGo?.Invoke(cancelled);
                field.Entered += number =>
                {
                    var value = (float)Math.Clamp(_slot.IsWhole ? Math.Clamp(Math.Round(number), _slot.Low, _slot.High) : number, -1e6, 1e6);
                    _card.Edit(node => NetworkEdits.Set(node, _slot, NetworkEdits.ValueOf(node, _slot).Select((old, index) => index == at ? value : old).ToArray()), $"{_slot.Name} {at}");
                };
                box.AddChild(field);
            }

            return (box, node =>
            {
                var value = NetworkEdits.ValueOf(node, _slot);
                for (var place = 0; place < count; place++)
                {
                    fields[place].Value = value[place];
                }
            }
            );
        }

        private static float Round(float number) => MathF.Round(number, 5);
    }
}
