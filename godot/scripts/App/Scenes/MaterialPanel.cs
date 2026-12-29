using Godot;
using Pixapillars.Scenes;
using Pixapillars.Shading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>The nodes of a material, to wire and change them while the scene shows what comes out.</summary>
public sealed partial class MaterialPanel : PanelContainer
{
    private const float LeastHeight = 160;
    private const float MostHeight = 900;
    private const float CopyOffset = 40;
    private const float Readable = 0.72f;

    /// <summary>What was copied, also to paste it into another material.</summary>
    private static IReadOnlyList<ShaderNode> _copied = [];
    private readonly Studio _studio;
    private readonly SceneDesk _desk;
    private readonly PopoverLayer _popovers;
    private readonly GraphEdit _graph = new();
    private readonly MaterialPreview _preview;
    private readonly Dropdown _choice;
    private readonly UiButton _add = new("Add node", "plus") { TooltipText = "Adds a node (Shift+A)" };
    private readonly UiButton _fit = UiButton.OfIcon("fit", "Show all nodes (Home)");
    private readonly UiButton _keep = new("Keep") { TooltipText = "Keeps this material to use it in other scenes" };
    private readonly UiButton _open = new("Open a MaterialX file…", "folder");
    private readonly FilePicker _materialFiles = new("Open a MaterialX file", ("MaterialX files", [MaterialFiles.Extension]));
    private readonly UiButton _more = UiButton.OfIcon("more", "More for this material");
    private readonly Label _notes = Layouts.Text(string.Empty, 13, Palette.Safelight);
    private readonly Control _empty;
    private readonly UiButton _new = new("New material", null, ButtonKind.Primary);
    private readonly HBoxContainer _work;
    private readonly FilePicker _files = new("Choose an image", ("Images", Textures.Extensions));

    /// <summary>Stands where the pointer was, for lists to open there.</summary>
    private readonly Control _spot = new() { Size = new Vector2(1, 1), MouseFilter = MouseFilterEnum.Ignore };
    private readonly Dictionary<string, NodeCard> _cards = new(StringComparer.Ordinal);
    private ShaderNetwork? _shown;
    private string? _id;
    private (string? Piece, string? Material) _picked;
    private (string Node, string Input) _wanted;
    private int _named;
    private bool _framed;

    public MaterialPanel(Studio studio, SceneAssets assets, PopoverLayer popovers)
    {
        (_studio, _desk, _popovers) = (studio, studio.Desk, popovers);
        AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Panel, 0));
        _choice = new Dropdown(popovers, "Material") { CustomMinimumSize = new Vector2(210, 36), TooltipText = "The material whose nodes are shown" };
        _choice.Chosen += id =>
        {
            _id = id;
            Refresh();
        };
        _preview = new MaterialPreview(assets) { CustomMinimumSize = new Vector2(196, 0) };
        _notes.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _notes.MouseFilter = MouseFilterEnum.Stop;
        _add.Pressed += () => OpenMenu(_add, null);
        _fit.Pressed += () => Fit();
        _keep.Pressed += () => _ = KeepAsync();
        _more.Pressed += OpenMore;
        _new.Pressed += StartNew;
        _open.Pressed += _materialFiles.Ask;
        _materialFiles.Chosen += paths => _ = OpenAsync(paths[0]);
        _files.Chosen += paths => _ = UseImageAsync(paths[0], _wanted);
        SetUpGraph();

        var grip = new Grip();
        _work = new HBoxContainer { CustomMinimumSize = new Vector2(0, 330) }.Gap(0).With(_graph.Grow(vertical: true), Layouts.Pad(_preview, 12, 0, 14, 0));
        _empty = Layouts.Pad(new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }.Gap(12).With(
            Layouts.Paragraph("Select a 3D object that has a material made of nodes, or start one here. It begins with the object as it is.", 14),
            new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center }.Gap(10).With(_new, _open)), 40, 20, 40, 20).Grow();
        ((Label)_empty.GetChild(0).GetChild(0)).HorizontalAlignment = HorizontalAlignment.Center;
        _empty.CustomMinimumSize = new Vector2(0, 160);
        grip.Dragged += by => _work.CustomMinimumSize = new Vector2(0, Math.Clamp(_work.Size.Y - by, LeastHeight, Math.Min(MostHeight, GetViewportRect().Size.Y * 0.7f)));
        var bar = new HBoxContainer().Gap(8).With(_choice, _add, _fit, _notes.Grow(), _keep, _more, _files, _materialFiles);
        AddChild(new VBoxContainer().Gap(0).With(grip, Layouts.Pad(bar, 14, 0, 14, 8), _work, _empty));
        _graph.AddChild(_spot);

        _desk.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>Goes to the nodes when they are first seen.</summary>
    public override void _Process(double delta)
    {
        if (!_framed && _shown is not null && _graph.IsVisibleInTree() && _graph.Size.X > 10 && _cards.Values.All(card => card.Size.Y > 40))
        {
            _framed = true;
            Fit(isReadable: true);
        }
    }

    /// <summary>Keys that mean something else in the scene are for the nodes while these are worked on.</summary>
    public override void _ShortcutInput(InputEvent @event)
    {
        if (_shown is null || !IsVisibleInTree() || @event is not InputEventKey { Pressed: true } key || !HasKeys)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.A when key is { ShiftPressed: true, CtrlPressed: false }:
                OpenMenu(null, null);
                break;
            case Key.A when key.CtrlPressed:
                Pick(_cards.Keys.ToHashSet());
                break;
            case Key.A when key.AltPressed:
                Pick(new HashSet<string>());
                break;
            case Key.X or Key.Delete when !key.CtrlPressed:
                Delete();
                break;
            case Key.D when key.CtrlPressed || key.ShiftPressed:
                Duplicate();
                break;
            case Key.C when key.CtrlPressed:
                Copy();
                break;
            case Key.V when key.CtrlPressed:
                Paste();
                break;
            case Key.Home or Key.F when !key.CtrlPressed:
                Fit();
                break;
            case Key.Escape:
                Pick(new HashSet<string>());
                break;
            case Key.G or Key.R or Key.S or Key.H or Key.D or Key.B or Key.I or Key.Slash when !key.CtrlPressed:
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    /// <summary>Whether keys go to the nodes.</summary>
    public bool HasKeys => GetViewport().GuiGetFocusOwner() is { } focus && (focus == _graph || _graph.IsAncestorOf(focus)) && !IsTyping(focus);

    /// <summary>Whether a place on the screen is over the nodes.</summary>
    public bool IsOver(Vector2 place) => _shown is not null && _graph.IsVisibleInTree() && _graph.GetGlobalRect().HasPoint(place);

    /// <summary>Lets keys go to the nodes.</summary>
    public void TakeKeys() => _graph.GrabFocus(true);

    /// <summary>Whether text is written into what has the keys.</summary>
    public static bool IsTyping(Control? focus) => focus is TextEdit || (focus is LineEdit field && field.IsEditing());

    private HashSet<string> Picked => _cards.Where(card => card.Value.Selected).Select(card => card.Key).ToHashSet();

    private void SetUpGraph()
    {
        _graph.ShowMenu = false;
        _graph.MinimapEnabled = false;
        _graph.RightDisconnects = true;
        _graph.SnappingEnabled = false;
        _graph.ShowGrid = true;
        _graph.GridPattern = GraphEdit.GridPatternEnum.Dots;
        _graph.PanningScheme = GraphEdit.PanningSchemeEnum.Zooms;
        _graph.ConnectionLinesThickness = 2.5f;
        _graph.ConnectionLinesCurvature = 0.45f;
        _graph.ZoomMin = 0.2f;
        _graph.ZoomMax = 1.6f;
        _graph.FocusMode = FocusModeEnum.All;
        _graph.AccessibilityName = "Nodes of the material";
        _graph.AddThemeStyleboxOverride("panel", Boxes.Round(Palette.Wall, 0));
        _graph.AddThemeStyleboxOverride("panel_focus", new StyleBoxEmpty());
        _graph.AddThemeColorOverride("grid_minor", Palette.Panel);
        _graph.AddThemeColorOverride("grid_major", Palette.Line);
        _graph.AddThemeColorOverride("selection_fill", Palette.Safelight with { A = 0.1f });
        _graph.AddThemeColorOverride("selection_stroke", Palette.Safelight with { A = 0.6f });
        foreach (var from in Enum.GetValues<Wire>())
        {
            foreach (var to in Enum.GetValues<Wire>().Where(to => from != to && NetworkEdits.Fits(from, to)))
            {
                _graph.AddValidConnectionType((int)from, (int)to);
            }
        }

        _graph.ConnectionRequest += (from, fromPort, to, toPort) =>
        {
            var (source, target) = (CardOf(from), CardOf(to));
            Connect(source.Node.Id, source.OutputAt((int)fromPort), target.Node.Id, target.InputAt((int)toPort));
        };
        _graph.DisconnectionRequest += (_, _, to, toPort) => Change(network => NetworkEdits.Disconnect(network, CardOf(to).Node.Id, CardOf(to).InputAt((int)toPort)));
        _graph.ConnectionToEmpty += (from, port, at) => OpenMenu(null, at, from: (CardOf(from), (int)port));
        _graph.ConnectionFromEmpty += (to, port, at) => OpenMenu(null, at, to: (CardOf(to), (int)port));
        _graph.EndNodeMove += Moved;
        _graph.NodeSelected += _ => ShowPreview();
        _graph.NodeDeselected += _ => Callable.From(ShowPreview).CallDeferred();
        _graph.PopupRequest += at => OpenMenu(null, at);
    }

    private NodeCard CardOf(StringName name) => _graph.GetNode<NodeCard>(new NodePath(name));

    private void Refresh()
    {
        if (!IsVisibleInTree() || _desk.Scene is not { } scene)
        {
            return;
        }

        // What is selected in the scene leads to its material, until another one is chosen here.
        var piece = _desk.Current;
        var its = piece is null ? null : scene.LookOf(piece, _desk.TextOf).Material;
        var picked = (piece?.Id, its?.Id);
        if (picked != _picked)
        {
            (_id, _picked) = (its?.Id ?? (piece?.Kind == PieceKind.Shape ? null : _id), picked);
        }

        var materials = scene.Materials.Where(material => material.Id != ReadyMade.AsInFile.Id).ToArray();
        var network = materials.FirstOrDefault(material => material.Id == _id) ?? (piece is null ? materials.FirstOrDefault() : null);
        if (network?.Id != _shown?.Id)
        {
            _framed = false;
        }

        _id = network?.Id;
        _choice.Show(materials.Select(material => new Choice(material.Id, material.Name)).ToArray(), network?.Id, "No material");
        _choice.Disabled = materials.Length == 0;
        _work.Visible = network is not null;
        _empty.Visible = network is null;
        _new.Disabled = piece?.Kind != PieceKind.Shape;
        _new.TooltipText = _new.Disabled ? "Select a 3D object first" : string.Empty;
        foreach (var button in new[] { _add, _fit, _keep, _more })
        {
            button.Disabled = network is null;
        }

        _keep.Disabled |= network is not null && _desk.KeptMaterials.Any(kept => kept == network);
        Show(network);
    }

    /// <summary>Draws the network, and leaves alone what is there already.</summary>
    private void Show(ShaderNetwork? network)
    {
        if (network == _shown)
        {
            return;
        }

        var isOther = network?.Id != _shown?.Id;
        _shown = network;
        if (network is null)
        {
            _notes.Text = string.Empty;
            Clear(_ => true);
            return;
        }

        var nodes = network.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        Clear(card => isOther || !nodes.TryGetValue(card.Node.Id, out var node) || !card.CanShow(node));
        foreach (var node in network.Nodes)
        {
            if (!_cards.TryGetValue(node.Id, out var card))
            {
                _cards[node.Id] = card = new NodeCard(node, network.Nodes.SelectMany(other => other.Inputs).Where(input => input.From == node.Id).Select(input => input.Output), _popovers) { Name = $"card{_named++}" };
                card.Edited += (id, change, kind) => Change(old => old.With(id, change), kind is null ? null : $"{id} {kind}");
                card.Held += _desk.Begin;
                card.LetGo += cancelled =>
                {
                    if (cancelled)
                    {
                        _desk.Cancel();
                    }
                    else
                    {
                        _desk.Settle();
                    }
                };
                card.ImageAsked += AskForImage;
                card.MenuAsked += OpenCardMenu;
                _graph.AddChild(card);
            }
            else
            {
                card.Update(node);
            }

            var place = new Vector2(node.X, node.Y);
            if (card.PositionOffset != place)
            {
                card.PositionOffset = place;
            }
        }

        Wire(network);
        var notes = NetworkShaders.Write(network, false, false).Notes;
        _notes.Text = notes.Count > 1 ? $"{notes[0]} And {notes.Count - 1} more." : notes.FirstOrDefault() ?? string.Empty;
        _notes.TooltipText = string.Join("\n", notes);
        ShowPreview();
    }

    private void Clear(Func<NodeCard, bool> isGone)
    {
        foreach (var card in _cards.Values.Where(isGone).ToArray())
        {
            foreach (var wire in _graph.GetConnectionList().Where(wire => wire["from_node"].AsStringName() == card.Name || wire["to_node"].AsStringName() == card.Name))
            {
                _graph.DisconnectNode(wire["from_node"].AsStringName(), wire["from_port"].AsInt32(), wire["to_node"].AsStringName(), wire["to_port"].AsInt32());
            }

            _cards.Remove(card.Node.Id);
            _graph.RemoveChild(card);
            card.QueueFree();
        }
    }

    private void Wire(ShaderNetwork network)
    {
        var wanted = new HashSet<(StringName, int, StringName, int)>();
        foreach (var card in _cards.Values)
        {
            foreach (var input in network.Find(card.Node.Id)!.Inputs)
            {
                if (input.From is { } from && _cards.TryGetValue(from, out var source) && card.PortOf(input) is >= 0 and var to && source.PortOf(input.Output) is >= 0 and var port)
                {
                    wanted.Add((source.Name, port, card.Name, to));
                }
            }
        }

        foreach (var wire in _graph.GetConnectionList())
        {
            var there = (wire["from_node"].AsStringName(), wire["from_port"].AsInt32(), wire["to_node"].AsStringName(), wire["to_port"].AsInt32());
            if (!wanted.Remove(there))
            {
                _graph.DisconnectNode(there.Item1, there.Item2, there.Item3, there.Item4);
            }
        }

        foreach (var (from, port, to, input) in wanted)
        {
            _graph.ConnectNode(from, port, to, input);
        }
    }

    private void ShowPreview()
    {
        if (_shown is { } network)
        {
            _preview.Show(network, Picked is { Count: 1 } one ? network.Find(one.First()) : null);
        }
    }

    /// <summary>Changes the material wherever the scene uses it. A ready-made one becomes one of the scene's own by that.</summary>
    private void Change(Func<ShaderNetwork, ShaderNetwork?> change, string? kind = null)
    {
        if (_shown is not { } before || change(before) is not { } after || after == before)
        {
            return;
        }

        if (!after.IsValid)
        {
            _studio.Say("That isn't possible in a material.");
            return;
        }

        if (ReadyMade.All.Any(ready => ready.Id == before.Id))
        {
            after = after with { Id = Guid.NewGuid().ToString("N"), Name = _desk.FreeMaterialName(before.Name) };

            // It is still the one that is worked on, so what is drawn of it stays.
            _shown = before with { Id = after.Id };
        }

        // The selected object leads here still, though its material is called something else now.
        _picked = (_picked.Piece, _picked.Material == before.Id ? after.Id : _picked.Material);
        _id = after.Id;
        _desk.Change(scene => scene.WithMaterial(before.Id, after), kind is null ? null : $"material {after.Id} {kind}");
    }

    private void Connect(string from, string? output, string to, string input)
    {
        if (_shown is not { } network)
        {
            return;
        }

        if (NetworkEdits.Connect(network, from, output, to, input) is { } wired)
        {
            Change(_ => wired);
        }
        else
        {
            _studio.Say(network.Needs(from, to) ? "That wire would go in a circle." : "That doesn't fit there.");
        }
    }

    private void Moved()
    {
        var places = _cards.Where(card => card.Value.Selected).ToDictionary(card => card.Key, card => card.Value.PositionOffset);
        Change(network => network with
        {
            Nodes = network.Nodes.Select(node => places.TryGetValue(node.Id, out var place) ? node with { X = MathF.Round(place.X), Y = MathF.Round(place.Y) } : node).ToArray(),
        });
    }

    private void Delete()
    {
        var picked = Picked.Where(id => _cards[id].Node.Kind != NodeKinds.Material).ToHashSet();
        if (picked.Count > 0)
        {
            Change(network => network.Without(picked));
        }
        else if (Picked.Count > 0)
        {
            _studio.Say("The material itself stays. Choose another one in the Look panel to take it off an object.");
        }
    }

    private void Duplicate() => Put(network => NetworkEdits.Duplicate(network, Picked, CopyOffset));

    private void Copy()
    {
        if (_shown is { } network && Picked is { Count: > 0 } picked)
        {
            _copied = network.Nodes.Where(node => picked.Contains(node.Id) && node.Kind != NodeKinds.Material).ToArray();
        }
    }

    private void Paste()
    {
        if (_copied.Count > 0)
        {
            // Where the user looks.
            var middle = (_graph.ScrollOffset + (_graph.Size / 2)) / _graph.Zoom;
            Put(network => NetworkEdits.Paste(network, _copied, MathF.Round(middle.X - _copied.Average(node => node.X) - 118), MathF.Round(middle.Y - _copied.Average(node => node.Y) - 80)));
        }
    }

    private void Put(Func<ShaderNetwork, (ShaderNetwork Network, IReadOnlyList<string> Ids)?> add)
    {
        if (_shown is { } network && add(network) is { } grown)
        {
            Change(_ => grown.Network);
            Pick(grown.Ids.ToHashSet());
        }
    }

    private void Pick(IReadOnlySet<string> ids)
    {
        foreach (var (id, card) in _cards)
        {
            card.Selected = ids.Contains(id);
        }

        ShowPreview();
    }

    /// <param name="isReadable">Whether the text has to stay readable. Then the end of a long network is shown, where the material comes out.</param>
    private void Fit(bool isReadable = false)
    {
        if (_cards.Count == 0)
        {
            return;
        }

        var area = _cards.Values.Select(card => new Rect2(card.PositionOffset, card.Size)).Aggregate((all, card) => all.Merge(card)).Grow(30);
        var zoom = Math.Clamp(Math.Min(_graph.Size.X / area.Size.X, _graph.Size.Y / area.Size.Y), _graph.ZoomMin, 1);
        zoom = isReadable ? Math.Max(zoom, Readable) : zoom;
        _graph.Zoom = zoom;
        var offset = (area.GetCenter() * zoom) - (_graph.Size / 2);
        _graph.ScrollOffset = offset with { X = Math.Max(offset.X, (area.End.X * zoom) - _graph.Size.X) };
    }

    /// <param name="anchor">Where the list opens, or null for where the pointer is.</param>
    /// <param name="at">Where the node goes in the graph as it is seen, or null for its middle or the pointer.</param>
    private void OpenMenu(Control? anchor, Vector2? at, (NodeCard Card, int Port)? from = null, (NodeCard Card, int Port)? to = null)
    {
        if (_shown is null)
        {
            return;
        }

        var pointer = _graph.GetLocalMousePosition();
        var seen = at ?? (anchor is null && new Rect2(Vector2.Zero, _graph.Size).HasPoint(pointer) ? pointer : _graph.Size / 2);
        var place = ((_graph.ScrollOffset + seen) / _graph.Zoom).Round();
        var given = from is { } source ? NetworkEdits.TypeOf(source.Card.Node, source.Card.OutputAt(source.Port)) : null;
        var asked = to is { } target && target.Card.Kind.Find(target.Card.InputAt(target.Port)) is { } slot ? NetworkEdits.TypeOf(target.Card.Node, slot) : (Wire?)null;
        _spot.GlobalPosition = _graph.GlobalPosition + seen;
        NodeMenu.Open(
            _popovers,
            anchor ?? _spot,
            kind => (from is null || (given is { } has && NetworkEdits.InputFor(kind, has) is not null)) && (to is null || (asked is { } needs && NetworkEdits.OutputFor(kind, needs) is not null)),
            kind => Put(network =>
            {
                if (NetworkEdits.Add(network, kind, place.X - (to is null ? 0 : 236), place.Y - 20, given ?? asked) is not { } added)
                {
                    _studio.Say($"A material can have {ShaderNetwork.MostNodes} nodes.");
                    return null;
                }

                var wired = from is { } start ? NetworkEdits.Connect(added.Network, start.Card.Node.Id, start.Card.OutputAt(start.Port), added.Id, NetworkEdits.InputFor(kind, given!.Value)!.Name)
                    : to is { } end ? NetworkEdits.Connect(added.Network, added.Id, NetworkEdits.OutputFor(kind, asked!.Value)!.Name, end.Card.Node.Id, end.Card.InputAt(end.Port))
                    : null;
                return (wired ?? added.Network, [added.Id]);
            }));
    }

    private void OpenCardMenu(NodeCard card, Vector2 at)
    {
        if (!card.Selected)
        {
            Pick(new HashSet<string> { card.Node.Id });
        }

        _spot.GlobalPosition = at;
        if (card.Node.Kind != NodeKinds.Material)
        {
            Sections.OpenList(_popovers, _spot, 220, [("Duplicate (Ctrl+D)", "copy", Duplicate), ("Delete (X)", "trash", Delete)]);
        }
    }

    private void OpenMore()
    {
        var network = _shown!;
        var entries = new List<(string, string, Action)>
        {
            ("Rename…", "rename", () => Callable.From(AskForName).CallDeferred()),
            ("Arrange nodes", "grid-large", () =>
            {
                Change(NodeLayout.Arrange);
                _framed = false;
            }),
        };
        entries.Add(("Open a MaterialX file…", "up", _materialFiles.Ask));
        entries.Add(("Save as a MaterialX file", "folder", () => _ = _studio.MaterialFiles.WriteAsync(network)));
        if (_desk.Selected.Any(piece => piece.Kind == PieceKind.Shape))
        {
            entries.Add(("Own copy for the selected", "copy", () => Separate(network)));
        }

        if (_desk.KeptMaterials.Any(kept => kept.Id == network.Id))
        {
            entries.Add(("Keep no longer", "trash", () => _desk.ForgetMaterial(network.Id)));
        }

        Sections.OpenList(_popovers, _more, 270, [.. entries]);
    }

    /// <summary>Gives the selected objects a material of their own that begins like this one.</summary>
    private void Separate(ShaderNetwork network)
    {
        var copy = network with { Id = Guid.NewGuid().ToString("N"), Name = _desk.FreeMaterialName(network.Name) };
        _id = copy.Id;
        _desk.ChangeLook(Reach.Object, look => look with { Material = copy });
    }

    /// <summary>Gives the material of a file to the selected objects. When there are several, or nothing is selected, they are kept to choose from.</summary>
    public Task OpenAsync(string path) => _studio.MaterialFiles.OpenAsync(path, found => _ = UseAsync(found));

    private async Task UseAsync(IReadOnlyList<ShaderNetwork> found)
    {
        if (_desk.Scene is not null && found.Count == 1 && _desk.Selected.Any(piece => piece.Kind == PieceKind.Shape))
        {
            var network = found[0] with { Name = _desk.FreeMaterialName(found[0].Name) };
            (_id, _framed) = (network.Id, false);
            _desk.ChangeLook(Reach.Object, look => look with { Material = network });
            return;
        }

        var kept = 0;
        foreach (var network in found)
        {
            if (!await _desk.KeepMaterialAsync(network))
            {
                return;
            }

            kept++;
        }

        _studio.Say(kept == 1 ? $"{found[0].Name} is kept. Choose it for an object under Look." : $"{kept} materials are kept. Choose them for objects under Look.");
    }

    /// <summary>Makes nodes of images that were dropped here.</summary>
    public async Task AddImagesAsync(IReadOnlyList<string> paths)
    {
        var place = ((_graph.ScrollOffset + _graph.GetLocalMousePosition()) / _graph.Zoom).Round();
        var material = _shown?.Id;
        try
        {
            var files = new List<string>();
            foreach (var path in paths)
            {
                files.Add(await _studio.Textures.AddAsync(path));
            }

            if (_shown?.Id == material)
            {
                Put(network => NetworkEdits.AddImages(network, files, place.X, place.Y));
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _studio.Say(error.Message);
        }
    }

    private void AskForName()
    {
        var form = new NameForm("Rename", ShaderNetwork.LongestName, names =>
        {
            _popovers.Close();
            Change(network => network with { Name = names[0] });
            return Task.FromResult<string?>(null);
        }, ("Name", _shown!.Name, "Name of the material"));
        _popovers.Open(_more, Layouts.Pad(form, 10, 8, 10, 10), form.First, GroupMenu.Width);
    }

    private void StartNew() => _desk.ChangeLook(Reach.Object, look => look with { Material = ReadyMade.Start(Guid.NewGuid().ToString("N"), _desk.FreeMaterialName("Material")) });

    private async Task KeepAsync()
    {
        if (_shown is { } network)
        {
            // What everyone has isn't kept again, but as one's own.
            if (ReadyMade.All.Any(ready => ready.Id == network.Id))
            {
                _studio.Say("Ready-made materials are in every scene already.");
                return;
            }

            if (await _desk.KeepMaterialAsync(network))
            {
                _studio.Say($"{network.Name} is kept. Every scene can use it now.");
            }
        }
    }

    private void AskForImage(string node, string input, Control anchor)
    {
        _wanted = (node, input);
        var used = _desk.Scene!.Materials.SelectMany(material => material.Images).Distinct().Take(12).ToArray();
        var list = new VBoxContainer().Gap(1);
        void Row(string label, string icon, Action action)
        {
            var row = new MenuRow(new Choice(label, label), icon: icon);
            row.Pressed += () =>
            {
                _popovers.Close();
                action();
            };
            list.AddChild(row);
        }

        Row("Choose a file…", "folder", _files.Ask);
        Row("An image of the project…", "image", () => Callable.From(() => PictureMenu.Open(_studio, _popovers, anchor, picture =>
        {
            if (_desk.Find(picture) is { } image)
            {
                _ = UseImageAsync(_studio.Store.ImagePath(image.Wall, image), (node, input));
            }
        })).CallDeferred());
        if (used.Length > 0)
        {
            list.AddChild(Layouts.Pad(Layouts.Text("In this scene", 12, Palette.Muted), 10, 8, 10, 4));
            foreach (var file in used)
            {
                Row(file, "image", () => UseImage(file, (node, input)));
            }
        }

        _popovers.Open(anchor, list, null, 280);
    }

    private void UseImage(string file, (string Node, string Input) at) => Change(network => network.With(at.Node, node => node.With(at.Input, new NodeInput(at.Input) { Image = file })));

    private async Task UseImageAsync(string path, (string Node, string Input) at)
    {
        var material = _shown?.Id;
        try
        {
            var file = await _studio.Textures.AddAsync(path);
            if (_shown?.Id == material)
            {
                UseImage(file, at);
            }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _studio.Say(error.Message);
        }
    }
}
