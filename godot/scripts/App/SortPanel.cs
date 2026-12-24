using Godot;
using Pixapillars.Pumas;
using Pixapillars.Reading;
using Pixapillars.Ui;

namespace Pixapillars.App;

/// <summary>Questions a decision model answers about every image, and the answers as filters for the wall.</summary>
public partial class SortPanel : VBoxContainer
{
    private readonly Studio _studio;
    private readonly VBoxContainer _cards = new VBoxContainer().Gap(12);
    private readonly UiButton _label = new("Label images", "tag", ButtonKind.Primary, 40);
    private readonly UiButton _again = new("Label all again", null, ButtonKind.Quiet);
    private readonly Label _status = Layouts.Paragraph(string.Empty, 13);
    private readonly SwitchRow _automatic = new("Label new images as they are made");

    public SortPanel(Studio studio, PopoverLayer popovers)
    {
        _studio = studio;
        this.Gap(20);
        var add = new UiButton("Add a question", "plus", ButtonKind.Quiet);
        add.Pressed += () =>
        {
            var question = new LabelQuestion(Guid.NewGuid().ToString("N"), string.Empty, string.Empty);
            _studio.ChangePreferences(preferences => preferences with { Questions = [.. preferences.Questions, question] });
            CardOf(question.Id)?.Edit();
        };
        this.With(
            Layouts.Paragraph("A model looks at each image and answers your questions with one of the labels you give it. Choose a label to see only those images."),
            new VBoxContainer().Gap(8).With(_cards, add),
            new VBoxContainer().Gap(8).With(_label, _status, _again, _automatic),
            new VBoxContainer().Gap(8).With(
                Layouts.Text("Decision model", 14, Palette.Muted),
                new ModelPicker(studio, popovers, ModelJob.Labels, "Decision model")));
        _label.Pressed += () =>
        {
            if (_studio.Sorting.Reading is null)
            {
                _studio.Sorting.LabelAll(again: false);
            }
            else
            {
                _studio.Sorting.StopReading();
            }
        };
        _again.Pressed += () => _studio.Sorting.LabelAll(again: true);
        _automatic.Toggled += on => _studio.ChangePreferences(preferences => preferences with { LabelsNewPictures = on });
        studio.Changed += Refresh;
        VisibilityChanged += Refresh;
    }

    private Card? CardOf(string id) => _cards.GetChildren().OfType<Card>().FirstOrDefault(card => card.Id == id);

    private void Refresh()
    {
        if (!IsVisibleInTree())
        {
            return;
        }

        var questions = _studio.Preferences.Questions;
        foreach (var card in _cards.GetChildren().OfType<Card>().Where(card => questions.All(question => question.Id != card.Id)))
        {
            _cards.RemoveChild(card);
            card.QueueFree();
        }

        for (var index = 0; index < questions.Count; index++)
        {
            var card = CardOf(questions[index].Id);
            if (card is null)
            {
                card = new Card(_studio, questions[index].Id);
                _cards.AddChild(card);
            }

            card.Show(questions[index]);
        }

        RefreshAction();
    }

    private void RefreshAction()
    {
        var sorting = _studio.Sorting;
        var images = _studio.Open?.Images ?? [];
        var left = images.Count(sorting.LacksAnswer);
        var missing = _studio.Models.Missing(ModelJob.Labels);
        _automatic.SetPressedNoSignal(_studio.Preferences.LabelsNewPictures);
        _again.Visible = sorting.Reading is null && images.Count > 0 && left == 0 && sorting.Questions.Count > 0;
        _again.Disabled = missing is not null;
        if (sorting.Reading is { Job: ModelJob.Labels } reading)
        {
            _label.Show("Stop", "stop", ButtonKind.Filled);
            _label.Disabled = false;
            _status.Text = _studio.Models.LoadingFor == ModelJob.Labels ? _studio.Models.Loading!
                : reading.WaitingFor is { } reason ? $"{reason}, trying again"
                : $"Image {Math.Min(reading.Done + 1, reading.Total):N0} of {reading.Total:N0}";
        }
        else
        {
            _label.Show(left > 0 ? $"Label {Words.Count(left, "image", "images")}" : "Label images", "tag", ButtonKind.Primary);
            _label.Disabled = left == 0 || missing is not null || sorting.Questions.Count == 0;
            _status.Text = sorting.Problem ?? (sorting.Questions.Count == 0 ? "Add a question with at least two labels first"
                : images.Count == 0 ? "There are no images here yet"
                : missing ?? (left == 0 ? "Every image here is labelled" : string.Empty));
        }

        _status.Visible = _status.Text.Length > 0;
        _status.AddThemeColorOverride("font_color", sorting.Problem is null ? Palette.Muted : Palette.Danger);
    }

    /// <summary>One question: its labels with how many images have each, or the fields to change it.</summary>
    private sealed partial class Card : PanelContainer
    {
        private readonly Studio _studio;
        private readonly Label _title = Layouts.Paragraph(string.Empty, 15, Palette.Text);
        private readonly VBoxContainer _view = new VBoxContainer().Gap(6);
        private readonly VBoxContainer _rows = new VBoxContainer().Gap(1);
        private readonly VBoxContainer _editor = new VBoxContainer().Gap(10);
        private readonly LineEdit _text = new() { PlaceholderText = "Which season is it?", AccessibilityName = "Question", MaxLength = 400 };
        private readonly TextEdit _labels = new()
        {
            PlaceholderText = "Spring\nSummer\nAutumn: warm leaves\nWinter",
            WrapMode = TextEdit.LineWrappingMode.Boundary,
            ScrollFitContentHeight = true,
            CustomMinimumSize = new Vector2(0, 112),
            AccessibilityName = "Labels",
        };

        private readonly Label _problem = Layouts.Paragraph("A question needs some words and at least two labels.", 13, Palette.Danger);
        private readonly UiButton _done = new("Done");
        private LabelQuestion? _question;

        public Card(Studio studio, string id)
        {
            _studio = studio;
            Id = id;
            AddThemeStyleboxOverride("panel", Boxes.Round(new Color("333333"), 12, 14, 12));
            var edit = UiButton.OfIcon("edit", "Change this question");
            edit.Pressed += Edit;
            _view.With(new HBoxContainer().Gap(6).With(_title.Grow(), edit), _rows);

            var remove = new UiButton("Remove", null, ButtonKind.Danger);
            remove.Pressed += () => _studio.ChangePreferences(preferences => preferences with
            {
                Questions = preferences.Questions.Where(question => question.Id != Id).ToArray(),
            });
            _done.Pressed += Finish;
            _text.TextChanged += _ => Check();
            _text.TextSubmitted += _ => _labels.GrabFocus();
            _labels.TextChanged += Check;
            _labels.GuiInput += SkipTabs;
            _editor.With(
                Layouts.Text("Question", 13, Palette.Muted),
                _text,
                Layouts.Text("Labels, one on each line", 13, Palette.Muted),
                _labels,
                Layouts.Paragraph("After a colon you can describe what a label means.", 13),
                _problem,
                new HBoxContainer().Gap(8).With(_done.Grow(), remove));
            _editor.Visible = false;
            AddChild(new VBoxContainer().Gap(0).With(_view, _editor));
        }

        public string Id { get; }

        public void Edit()
        {
            _text.Text = _question!.Text;
            _labels.Text = _question.Labels;
            (_view.Visible, _editor.Visible) = (false, true);
            Check();
            _text.GrabFocus();
        }

        public void Show(LabelQuestion question)
        {
            _question = question;
            _title.Text = question.Text;
            var parsed = question.Parse();
            var key = parsed is null ? null : LabelQuestion.KeyOf(parsed);
            var labels = parsed?.Labels ?? [];
            var counts = (_studio.Open?.Images ?? [])
                .Select(image => key is null ? null : image.Answer(key)?.Label)
                .OfType<string>()
                .GroupBy(label => label, StringComparer.Ordinal)
                .ToDictionary(same => same.Key, same => same.Count(), StringComparer.Ordinal);
            var most = counts.Count == 0 ? 1 : counts.Values.Max();
            var chosen = key is null ? null : _studio.Sorting.Labels.GetValueOrDefault(key);
            while (_rows.GetChildCount() > labels.Count)
            {
                var last = _rows.GetChild(_rows.GetChildCount() - 1);
                _rows.RemoveChild(last);
                last.QueueFree();
            }

            while (_rows.GetChildCount() < labels.Count)
            {
                var row = new LabelRow();
                row.Pressed += () => _studio.Sorting.ToggleLabel(row.Question, row.Label);
                _rows.AddChild(row);
            }

            for (var index = 0; index < labels.Count; index++)
            {
                var (label, description) = labels[index];
                var count = counts.GetValueOrDefault(label);
                ((LabelRow)_rows.GetChild(index)).Show(key!, label, description, count, (float)count / most, chosen == label);
            }
        }

        private void Check()
        {
            var isUsable = new LabelQuestion(Id, _text.Text, _labels.Text).Parse() is not null;
            _problem.Visible = !isUsable && _text.Text.Trim().Length > 0 && _labels.Text.Trim().Length > 0;
            _done.Disabled = !isUsable;
        }

        private void Finish()
        {
            var changed = new LabelQuestion(Id, _text.Text.Trim(), _labels.Text.Trim());
            (_view.Visible, _editor.Visible) = (true, false);
            _studio.ChangePreferences(preferences => preferences with
            {
                Questions = preferences.Questions.Select(question => question.Id == Id ? changed : question).ToArray(),
            });
        }

        private void SkipTabs(InputEvent @event)
        {
            if (@event is InputEventKey { Pressed: true, Keycode: Key.Tab } key)
            {
                (key.ShiftPressed ? _labels.FindPrevValidFocus() : _labels.FindNextValidFocus())?.GrabFocus();
                _labels.AcceptEvent();
            }
        }
    }

    /// <summary>A label with its share of the wall. Pressing it filters the wall.</summary>
    private sealed partial class LabelRow : Button
    {
        private readonly StyleBoxFlat _box = Boxes.Round(Palette.Lifted, 7);
        private readonly StyleBoxFlat _bar = Boxes.Round(Palette.Lifted, 2);
        private int _count;
        private float _share;
        private float _shownShare;
        private float _hover;
        private float _focus;
        private float _chosen;
        private bool _isChosen;

        public LabelRow()
        {
            CustomMinimumSize = new Vector2(0, 34);
            MouseDefaultCursorShape = CursorShape.PointingHand;
        }

        public string Question { get; private set; } = string.Empty;

        public string Label { get; private set; } = string.Empty;

        public void Show(string question, string label, string? description, int count, float share, bool isChosen)
        {
            (Question, Label, _count, _share, _isChosen) = (question, label, count, share, isChosen);
            TooltipText = description ?? string.Empty;
            AccessibilityName = $"{label}, {Words.Count(count, "image", "images")}{(isChosen ? ", shown" : string.Empty)}";
            Disabled = count == 0 && !isChosen;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            var before = (_hover, _focus, _shownShare, _chosen);
            _hover = Motion.Approach(_hover, !Disabled && IsHovered() ? 1 : 0, delta, Motion.Quick);
            _focus = Motion.Approach(_focus, HasFocus(true) ? 1 : 0, delta, Motion.Quick);
            _shownShare = Motion.Approach(_shownShare, _share, delta, Motion.Smooth);
            _chosen = Motion.Approach(_chosen, _isChosen ? 1 : 0, delta, Motion.Quick);
            if (before != (_hover, _focus, _shownShare, _chosen))
            {
                QueueRedraw();
            }
        }

        public override void _Draw()
        {
            _box.BgColor = Palette.Lifted.Lerp(Palette.Text, _chosen) with { A = Math.Max(_hover * 0.7f, _chosen) };
            DrawStyleBox(_box, new Rect2(-8, 0, Size.X + 16, Size.Y));
            var color = (_count == 0 ? Palette.Faint : Palette.Text).Lerp(Palette.Panel, _chosen);
            var number = _count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture);
            var width = Fonts.Medium.GetStringSize(number, fontSize: 13).X;
            this.DrawText(Label, 0, Size.X - width - 14, Fonts.Regular, 14, color, (Size.Y / 2) - 2);
            this.DrawText(number, Size.X - width, width + 2, Fonts.Medium, 13, color, (Size.Y / 2) - 2);
            _bar.BgColor = Palette.Lifted.Lerp(Palette.Muted, _hover).Lerp(Palette.Faint, _chosen);
            if (_shownShare > 0.005f)
            {
                DrawStyleBox(_bar, new Rect2(0, Size.Y - 6, Math.Max(3, Size.X * _shownShare), 3));
            }

            if (_focus > 0.01f)
            {
                DrawStyleBox(Boxes.Outline(Palette.Safelight with { A = _focus }, 7, 2), new Rect2(-8, 0, Size.X + 16, Size.Y));
            }
        }
    }
}
