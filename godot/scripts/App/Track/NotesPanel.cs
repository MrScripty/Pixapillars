using Godot;
using Pixapillars.Library;
using Pixapillars.Tracking;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>A place someone wants to write a note about.</summary>
public sealed record NoteDraft(NoteAnchor Anchor, string About);

/// <summary>
/// A list of notes with their replies, and the field to write a new one. It
/// stands beside the pins on a picture, or alone with all notes of a project.
/// </summary>
public sealed partial class NotesPanel : VBoxContainer
{
    /// <summary>The group of the fields that take Ctrl+Enter for themselves.</summary>
    public const string Sends = "sends-with-enter";
    private const float FieldHeight = 66;
    private const string Anyone = "anyone";
    private const string AgentLast = "agent";
    private const string PersonLast = "person";
    private readonly Studio _studio;
    private readonly Tracker _tracker;
    private readonly PopoverLayer _popovers;
    private readonly Segmented _state = new("Which notes", ("Open", null), ("Resolved", null), ("All", null)) { Selected = 0 };
    private readonly Dropdown _last;
    private readonly LineEdit _search = new() { PlaceholderText = "Search notes", AccessibilityName = "Search notes", ClearButtonEnabled = true, CustomMinimumSize = new Vector2(0, 36) };
    private readonly VBoxContainer _filters = new VBoxContainer().Gap(12);
    private readonly VBoxContainer _compose = new VBoxContainer().Gap(8);
    private readonly Label _composeAbout = Layouts.Text(string.Empty, 13, Palette.Muted);
    private readonly TextEdit _words = SetupPanel.PromptField("New note", "What should change here?", FieldHeight);
    private readonly VBoxContainer _cards = new VBoxContainer().Gap(8);
    private readonly Label _empty = Layouts.Paragraph(string.Empty, 14);
    private Project? _project;
    private Func<Note, bool> _isHere = _ => false;
    private string _whenEmpty = string.Empty;
    private NoteFilter _filter = new();
    private string _reply = string.Empty;
    private (string Message, string Text)? _edited;
    private string _shown = string.Empty;

    public NotesPanel(Studio studio, PopoverLayer popovers)
    {
        (_studio, _tracker, _popovers) = (studio, studio.Tracker, popovers);
        _last = new Dropdown(popovers, "Who wrote last") { CustomMinimumSize = new Vector2(150, 36) };
        _last.Show([new Choice(Anyone, "Anyone"), new Choice(AgentLast, "Agent wrote last"), new Choice(PersonLast, "Person wrote last")], Anyone, string.Empty);
        _last.Chosen += value =>
        {
            _last.Show([new Choice(Anyone, "Anyone"), new Choice(AgentLast, "Agent wrote last"), new Choice(PersonLast, "Person wrote last")], value, string.Empty);
            Use(_filter with { LastByAgent = value == Anyone ? null : value == AgentLast });
        };
        _state.Chosen += index => Use(_filter with { Resolved = index == 2 ? null : index == 1 });
        _search.TextChanged += text => Use(_filter with { Text = text });
        var pin = new UiButton("Pin note", "note", ButtonKind.Primary) { TooltipText = "Ctrl+Enter" };
        pin.Pressed += Pin;
        var cancel = new UiButton("Cancel", null, ButtonKind.Quiet);
        cancel.Pressed += () => Compose(null);
        SendsWith(_words, Pin, () => Compose(null));
        _composeAbout.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _compose.With(_composeAbout, _words, new HBoxContainer().Gap(6).With(pin, cancel));
        this.Gap(12).With(
            _filters.With(new HBoxContainer().With(_state.Grow()), new HBoxContainer().Gap(6).With(_search.Grow(), _last)),
            _empty,
            _cards);
        _compose.Visible = false;
        _tracker.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    /// <summary>The user wants to see what a note is about.</summary>
    public event Action<Note>? NoteChosen;

    /// <summary>A new note was pinned or given up.</summary>
    public event Action? DraftEnded;

    /// <summary>Whether that takes a button of its own, because it leads away from here.</summary>
    public bool HasGoTo { get; init; }

    /// <summary>The field for a new note, which stands wherever one is begun.</summary>
    public Control Composer => _compose;

    /// <summary>The note that is open in the list.</summary>
    public string? Selected { get; private set; }

    /// <summary>The place of the note that is being written.</summary>
    public NoteDraft? Draft { get; private set; }

    /// <summary>The notes in the list, in their order.</summary>
    public IReadOnlyList<Note> Notes { get; private set; } = [];

    /// <param name="project">Whose notes to show.</param>
    /// <param name="isHere">Which of them belong here.</param>
    /// <param name="whenEmpty">What to say when there are none.</param>
    public void Show(Project? project, Func<Note, bool> isHere, string whenEmpty)
    {
        if (project != _project)
        {
            Compose(null);
            Selected = null;
        }

        (_project, _isHere, _whenEmpty) = (project, isHere, whenEmpty);
        Refresh();
    }

    /// <summary>Asks for the words of a note at a place, or no more.</summary>
    public void Compose(NoteDraft? draft)
    {
        // Another place for the same words is only a better aim.
        var isNew = Draft is null;
        Draft = draft;
        _compose.Visible = draft is not null;
        if (draft is not null)
        {
            _composeAbout.Text = draft.About;
            Selected = null;
            Refresh();
            _words.GrabFocus();
        }

        if (isNew || draft is null)
        {
            _words.Clear();
        }

        if (!isNew && draft is null)
        {
            DraftEnded?.Invoke();
        }
    }

    /// <summary>Opens a note in the list, whatever the filter says.</summary>
    public void Choose(string id)
    {
        if (_project is not { } project || _tracker.Of(project).Notes.GetValueOrDefault(id) is not { } note)
        {
            return;
        }

        if (!_filter.Has(note))
        {
            _search.Clear();
            _state.Selected = 2;
            _last.Show([new Choice(Anyone, "Anyone"), new Choice(AgentLast, "Agent wrote last"), new Choice(PersonLast, "Person wrote last")], Anyone, string.Empty);
            _filter = new NoteFilter { Resolved = null };
        }

        Compose(null);
        Open(id);
        ScrollToOpen();
    }

    /// <summary>Brings the open card into view once its size is known.</summary>
    private async void ScrollToOpen()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        var index = Notes.ToList().FindIndex(note => note.Id == Selected);
        Node? above = GetParent();
        while (above is not (null or ScrollContainer))
        {
            above = above.GetParent();
        }

        if (above is ScrollContainer scroll && index >= 0 && index < _cards.GetChildCount())
        {
            scroll.EnsureControlVisible(_cards.GetChild<Control>(index));
        }
    }

    private void Open(string? id)
    {
        (Selected, _reply, _edited) = (id, string.Empty, null);
        Refresh();
    }

    private void Use(NoteFilter filter)
    {
        _filter = filter;
        Refresh();
    }

    private void Pin()
    {
        if (Draft is { } draft && _project is { } project)
        {
            _tracker.Try(() =>
            {
                var id = Guid.NewGuid().ToString("N");
                _tracker.Put(project, _tracker.Of(project).AddNote(id, draft.Anchor, draft.About, _words.Text, _tracker.Me, DateTimeOffset.Now));
                Compose(null);
                Open(id);
                ScrollToOpen();
            });
        }
    }

    private void Refresh()
    {
        if (!IsVisibleInTree() || _project is not { } project)
        {
            return;
        }

        var here = _tracker.Of(project).Notes.Values.Where(_isHere).ToArray();
        Notes = here.Where(note => _filter.Has(note) || note.Id == Selected).OrderBy(note => note.Resolved is not null).ThenByDescending(note => note.Number).ToArray();
        _filters.Visible = here.Length > 0;
        _empty.Visible = Notes.Count == 0;
        _empty.Text = here.Length > 0 ? "No note fits this filter." : _whenEmpty;
        var me = _tracker.Me;
        var shown = string.Join('\n', Notes.Select(note => $"{note.Id} {note.Resolved?.At} {_tracker.HasChangedSince(project, note)} {string.Join(' ', note.Messages.Select(message => $"{message.Id}{message.Edited}{message.Deleted}{message.Text.GetHashCode(StringComparison.Ordinal)}"))}"))
            + $"\n{Selected} {_edited?.Message} {me.Id}";
        if (shown == _shown)
        {
            return;
        }

        _shown = shown;
        foreach (var old in _cards.GetChildren())
        {
            _cards.RemoveChild(old);
            old.QueueFree();
        }

        foreach (var note in Notes)
        {
            _cards.AddChild(note.Id == Selected ? OpenCard(project, note, me) : ClosedCard(project, note));
        }
    }

    private Control ClosedCard(Project project, Note note)
    {
        var button = new CardButton(false) { AccessibilityName = $"Note {note.Number} by {note.Opening.Name}: {note.Opening.Text}" };
        button.Pressed += () =>
        {
            Compose(null);
            Open(note.Id);
            if (!HasGoTo)
            {
                NoteChosen?.Invoke(note);
            }
        };
        var words = Layouts.Paragraph(note.Opening.Text, 14, Palette.Text);
        words.MaxLinesVisible = 3;
        words.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var replies = note.Messages.Count(message => !message.Deleted) - 1;
        var last = Layouts.Text(
            string.Join(". ", new[] { replies == 0 ? null : Words.Count(replies, "reply", "replies") + (note.Latest.IsAgent ? $", the last by {note.Latest.Name}" : string.Empty), State(project, note) }.OfType<string>()), 12, Palette.Muted);
        last.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        last.Visible = last.Text.Length > 0;
        return Quiet(new MarginContainer().With(button, Layouts.Pad(new VBoxContainer().Gap(4).With(Heading(note), words, last), 12, 10, 12, 10)));
    }

    private Control OpenCard(Project project, Note note, Author me)
    {
        var box = new VBoxContainer().Gap(10).With(Heading(note));
        foreach (var message in note.Messages.Where(message => !message.Deleted))
        {
            box.AddChild(Message(project, note, message, me));
        }

        if (State(project, note) is { } state)
        {
            box.AddChild(Layouts.Paragraph(state, 12));
        }

        var isLocked = _tracker.IsLocked(project);
        var reply = SetupPanel.PromptField("Reply", "Reply", 40);
        reply.Text = _reply;
        reply.Editable = !isLocked;
        reply.TextChanged += () => _reply = reply.Text;
        var send = new UiButton("Reply", null) { TooltipText = "Ctrl+Enter", Disabled = isLocked };
        send.Pressed += Send;
        SendsWith(reply, Send, () => Open(null));
        var isDone = note.Resolved is not null;
        var resolve = new UiButton(isDone ? "Open again" : "Resolve", isDone ? "undo" : "check") { Disabled = isLocked };
        resolve.Pressed += () => Change(project, track => track.Resolve(note.Id, !isDone, _tracker.Me, DateTimeOffset.Now));
        var row = new HBoxContainer().Gap(6).With(send, resolve);
        if (HasGoTo)
        {
            var go = new UiButton("Go to it", "target");
            go.Pressed += () => NoteChosen?.Invoke(note);
            row.AddChild(go);
        }

        var close = UiButton.OfIcon("up", "Fold the note");
        close.Pressed += () => Open(null);
        row.With(new Control().Grow(), close);
        box.With(reply, row);
        var panel = new PanelContainer { AccessibilityName = $"Note {note.Number}" };
        var frame = Boxes.Round(Palette.Wall, 10, 12, 10);
        frame.BorderColor = Palette.Lifted;
        frame.SetBorderWidthAll(1);
        panel.AddThemeStyleboxOverride("panel", frame);
        return panel.With(box);

        void Send()
        {
            // The field says a little late that it changed.
            if (reply.Text is var text && text.Trim().Length > 0)
            {
                Change(project, track =>
                {
                    var next = track.Reply(note.Id, Guid.NewGuid().ToString("N"), text, _tracker.Me, DateTimeOffset.Now);
                    _reply = string.Empty;
                    return next;
                });
            }
        }
    }

    private Control Message(Project project, Note note, NoteMessage message, Author me)
    {
        var name = Layouts.Text($"{message.Name}{(message.IsAgent ? " (agent)" : string.Empty)}", 13, Palette.Text, Fonts.Medium);
        var when = Layouts.Text(Words.When(message.When) + (message.Edited ? ", edited" : string.Empty), 12, Palette.Muted);
        when.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var head = new HBoxContainer().Gap(8).With(new Dot(new Color(message.Color)), name, when.Grow());
        var isMine = message.By == me.Id;
        if (!_tracker.IsLocked(project) && (isMine || message.IsAgent))
        {
            var more = UiButton.OfIcon("more", "Change or delete this message");
            more.CustomMinimumSize = new Vector2(28, 24);
            more.Pressed += () => Sections.OpenList(_popovers, more, 150, new (string, string?, Action)[]
            {
                ("Edit", "pen", () =>
                {
                    _edited = (message.Id, message.Text);
                    Refresh();
                }),
                ("Delete", "trash", () => Change(project, track => track.Delete(note.Id, message.Id, _tracker.Me))),
            }.Skip(isMine ? 0 : 1));
            head.AddChild(more);
        }

        var box = new VBoxContainer().Gap(4).With(head);
        if (_edited is not var (id, text) || id != message.Id)
        {
            return box.With(Layouts.Paragraph(message.Text, 14, Palette.Text));
        }

        var field = SetupPanel.PromptField("Message", string.Empty, FieldHeight);
        field.Text = text;
        field.TextChanged += () => _edited = (id, field.Text);
        SendsWith(field, Save, Leave);
        var save = new UiButton("Save") { TooltipText = "Ctrl+Enter" };
        save.Pressed += Save;
        var cancel = new UiButton("Cancel", null, ButtonKind.Quiet);
        cancel.Pressed += Leave;
        field.Ready += () => field.GrabFocus();
        return box.With(field, new HBoxContainer().Gap(6).With(save, cancel));

        void Save()
        {
            // When it can't be saved the words stay, and the user is told why.
            var words = field.Text;
            _edited = (id, words);
            Change(project, track =>
            {
                var next = track.Edit(note.Id, message.Id, words, _tracker.Me);
                _edited = null;
                return next;
            });
            Refresh();
        }

        void Leave()
        {
            _edited = null;
            Refresh();
        }
    }

    private static Control Heading(Note note)
    {
        var about = Layouts.Text(note.About, 12, Palette.Muted);
        about.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return new HBoxContainer().Gap(8).With(new Badge(note), about.Grow());
    }

    private string? State(Project project, Note note) =>
        note.Resolved is { } resolved ? $"Resolved by {resolved.Name}, {Words.When(DateTimeOffset.FromUnixTimeMilliseconds(resolved.At))}"
        : _tracker.HasChangedSince(project, note) switch { true => "Changed since the note", null => "What it was about is gone", _ => null };

    private void Change(Project project, Func<Track, Track> change) => _tracker.Try(() => _tracker.Put(project, change(_tracker.Of(project))));

    /// <summary>Ctrl+Enter sends what is in the field, and Escape leaves it.</summary>
    private static void SendsWith(TextEdit field, Action send, Action leave)
    {
        field.AddToGroup(Sends);
        field.GuiInput += @event =>
        {
            if (@event is InputEventKey { Pressed: true, Echo: false } key && (key is { CtrlPressed: true, Keycode: Key.Enter or Key.KpEnter } || key.Keycode == Key.Escape))
            {
                field.AcceptEvent();
                (key.Keycode == Key.Escape ? leave : send)();
            }
        };
    }

    /// <summary>Clicks go through what lies on a card to the card.</summary>
    private static MarginContainer Quiet(MarginContainer card)
    {
        foreach (var child in card.FindChildren("*", nameof(Control), recursive: true, owned: false).OfType<Control>().Where(child => child is not BaseButton))
        {
            child.MouseFilter = MouseFilterEnum.Ignore;
        }

        return card;
    }

    private sealed partial class CardButton : Button
    {
        private float _hover;

        public CardButton(bool isOpen) => (MouseDefaultCursorShape, ToggleMode) = (CursorShape.PointingHand, isOpen);

        public override void _Process(double delta)
        {
            var next = Motion.Approach(_hover, IsHovered() ? 1 : 0, delta, Motion.Quick);
            if (next != _hover)
            {
                _hover = next;
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            DrawStyleBox(Boxes.Round(Palette.Raised with { A = Mathf.Lerp(0.55f, 1, _hover) }, 10), new Rect2(Vector2.Zero, Size));
            this.DrawFocusRing(HasFocus(true) ? 1 : 0, 10);
        }
    }

    /// <summary>The number of a note, as on its pin.</summary>
    private sealed partial class Badge : Control
    {
        private readonly Note _note;

        public Badge(Note note) => (_note, CustomMinimumSize, SizeFlagsVertical) = (note, new Vector2(Math.Max(22, 12 + (8 * $"{note.Number}".Length)), 20), SizeFlags.ShrinkCenter);

        public override void _Draw() => NotePins.DrawBadge(this, new Rect2(Vector2.Zero, Size), _note);
    }

    private sealed partial class Dot : Control
    {
        private readonly Color _color;

        public Dot(Color color) => (_color, CustomMinimumSize) = (color, new Vector2(10, 18));

        public override void _Draw() => DrawCircle(Size / 2, 5, _color, antialiased: true);
    }
}
