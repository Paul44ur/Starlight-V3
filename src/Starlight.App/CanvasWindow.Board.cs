using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.AI;
using Starlight.Agent;
using Starlight.Events;
using Starlight.Skills;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Starlight.App;

/// <summary>
/// A board: one conversation as rows of cards. Each turn is a row: the request on the left, a card per tool step in the
/// middle, the answer on the right, linked by curves. Clicking a card opens its details on the right.
/// </summary>
internal sealed partial class CanvasWindow
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private Conversation? _board;
    private List<ChatMessage> _saved = [];
    private LiveTurn? _live;
    private string? _liveFor;
    private TextBlock? _liveAnswer;
    private ScrollViewer? _boardScroll;
    private (string Conversation, string Text)? _lastError;
    private string? _selected;

    public void ShowBoard(Conversation c)
    {
        Detach(_askBar);
        if (!ReferenceEquals(_board, c))
        {
            _selected = null;
        }
        _board = c;
        if (_liveFor != c.Id)
        {
            _saved = Snapshot(c);
        }
        var board = Board.Build(_saved, _liveFor == c.Id ? _live : null);
        var cards = board.Cards.ToDictionary(x => x.Id);

        var page = new Grid();
        page.ColumnDefinitions.Add(new ColumnDefinition());
        page.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        page.Children.Add(BoardHeader(c, board.Cards.Count));

        var host = new Grid();
        var links = new Canvas { IsHitTestVisible = false };
        var turns = new StackPanel { Margin = new Thickness(28, 8, 28, 24) };
        host.Children.Add(links);
        host.Children.Add(turns);
        var elements = new Dictionary<string, FrameworkElement>();
        _liveAnswer = null;
        foreach (var turn in board.Cards.GroupBy(x => x.Id[..x.Id.IndexOf('-', StringComparison.Ordinal)]))
        {
            turns.Children.Add(TurnRow([.. turn], elements));
        }
        if (_lastError is { } err && err.Conversation == c.Id && _live is null)
        {
            turns.Children.Add(Card(Text(err.Text, Theme.Failed), Theme.Failed));
        }
        foreach (var draft in _skills.Drafts(c.Id))
        {
            turns.Children.Add(SkillOffer(draft));
        }
        if (board.Cards.Count == 0)
        {
            turns.Children.Add(new TextBlock { Text = "A new board. Ask anything below, or tell Starlight what to do on this PC.", FontSize = 15, Margin = new Thickness(0, 40, 0, 0), HorizontalAlignment = HorizontalAlignment.Center }
                .Use(TextBlock.ForegroundProperty, Theme.Label));
        }

        void DrawLinks()
        {
            links.Children.Clear();
            foreach (var link in board.Links)
            {
                if (!elements.TryGetValue(link.From, out var a) || !elements.TryGetValue(link.To, out var b) || !a.IsVisible || !b.IsVisible)
                {
                    continue;
                }
                try
                {
                    var pa = a.TransformToAncestor(host).Transform(new Point(a.ActualWidth, Math.Min(a.ActualHeight / 2, 30)));
                    var pb = b.TransformToAncestor(host).Transform(new Point(0, Math.Min(b.ActualHeight / 2, 30)));
                    links.Children.Add(Curve(pa, pb, dashed: cards[link.To].Status == CardStatus.Running));
                }
                catch (InvalidOperationException)
                {
                    // Not laid out yet; the next size change draws it.
                }
            }
        }
        host.SizeChanged += (_, _) => DrawLinks();
        Dispatcher.BeginInvoke(DrawLinks, DispatcherPriority.Loaded);

        _boardScroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(_boardScroll, 1);
        page.Children.Add(_boardScroll);

        if (_selected is not null && cards.TryGetValue(_selected, out var selected))
        {
            var detail = Detail(selected);
            Grid.SetColumn(detail, 1);
            Grid.SetRowSpan(detail, 3);
            page.Children.Add(detail);
        }

        Grid.SetRow(_askBar, 2);
        page.Children.Add(_askBar);
        SetPage(Page.Board, page);
        if (_live is not null && _liveFor == c.Id)
        {
            Dispatcher.BeginInvoke(_boardScroll.ScrollToEnd, DispatcherPriority.Loaded);
        }
    }

    private DockPanel BoardHeader(Conversation c, int cardCount)
    {
        var info = _core.Db.ListConversations().FirstOrDefault(x => x.Id == c.Id);
        var head = new DockPanel { Margin = new Thickness(28, 14, 28, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (info is not null)
        {
            buttons.Children.Add(TextButton(info.Pinned ? "Unpin" : "Pin", () => { _core.Db.PinConversation(info.Id, !info.Pinned); ShowBoard(c); }));
            buttons.Children.Add(TextButton("Rename", async () => { if (await RenameAsync(info)) ShowBoard(c); }));
            buttons.Children.Add(TextButton("Delete", async () => { if (await DeleteAsync(info)) ShowHome(); }));
        }
        buttons.Children.Add(TextButton("New board", () => ShowBoard(_core.Conversations.New())));
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(Text(info?.Title ?? c.Title, Theme.Title, 20, FontWeights.SemiBold, wrap: false));
        var when = info is null ? "not saved yet" : info.Updated.ToLocalTime().ToString("d MMM, HH:mm", CultureInfo.CurrentCulture);
        title.Children.Add(new TextBlock { Text = $"   {when} · {cardCount} cards{(info?.Pinned == true ? " · pinned" : "")}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, Theme.Label));
        head.Children.Add(title);
        Grid.SetColumnSpan(head, 1);
        return head;
    }

    private Grid TurnRow(List<BoardCard> cards, Dictionary<string, FrameworkElement> elements)
    {
        var steps = cards.Where(x => x.Kind == CardKind.Step).ToList();
        var row = new Grid { Margin = new Thickness(0, 0, 0, 36) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(steps.Count > 0 ? 56 : 0) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(steps.Count > 0 ? 250 : 0) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
        var stack = new StackPanel();
        Grid.SetColumn(stack, 2);
        row.Children.Add(stack);
        foreach (var card in cards)
        {
            var element = CardView(card);
            elements[card.Id] = element;
            switch (card.Kind)
            {
                case CardKind.Request:
                    row.Children.Add(element);
                    break;
                case CardKind.Step:
                    element.Margin = new Thickness(0, 0, 0, 12);
                    stack.Children.Add(element);
                    break;
                default:
                    Grid.SetColumn(element, 4);
                    element.MaxWidth = 680;
                    element.HorizontalAlignment = HorizontalAlignment.Left;
                    row.Children.Add(element);
                    break;
            }
        }
        return row;
    }

    private Border CardView(BoardCard card)
    {
        var p = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var (label, status) = card.Kind switch
        {
            CardKind.Request => ("You", ""),
            CardKind.Step => (card.Title, card.Status switch { CardStatus.Running => "running", CardStatus.Failed => "failed", _ => "done" }),
            CardKind.Error => ("Stopped", ""),
            _ => ("Starlight", card.Status == CardStatus.Running ? "writing" : ""),
        };
        if (status.Length > 0)
        {
            var s = Caps(status, card.Status switch { CardStatus.Running => Theme.Running, CardStatus.Failed => Theme.Failed, _ => Theme.Done });
            s.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(s, Dock.Right);
            head.Children.Add(s);
        }
        head.Children.Add(card.Kind == CardKind.Step ? Text(label, Theme.Title, 14, FontWeights.SemiBold, wrap: false) : Caps(label, card.Kind == CardKind.Error ? Theme.Failed : Theme.Label));
        p.Children.Add(head);
        switch (card.Kind)
        {
            case CardKind.Request:
                p.Children.Add(Text(Short(card.Text, 400), Theme.Title));
                if (card.Pictures > 0)
                {
                    p.Children.Add(Text(card.Pictures == 1 ? "1 picture" : $"{card.Pictures} pictures", Theme.Label, 12));
                }
                break;
            case CardKind.Step:
                if (card.Text.Length > 0)
                {
                    p.Children.Add(Text(card.Text, Theme.Text, 13));
                }
                if (card.Result is { Length: > 0 } r && card.Status != CardStatus.Running)
                {
                    var line = Text(Short(r.Replace('\n', ' '), 90), card.Status == CardStatus.Failed ? Theme.Failed : Theme.Label, 12);
                    line.Margin = new Thickness(0, 6, 0, 0);
                    p.Children.Add(line);
                }
                break;
            case CardKind.Error:
                p.Children.Add(Text(card.Text, Theme.Failed));
                break;
            default:
                if (card.Status == CardStatus.Running)
                {
                    _liveAnswer = Text(card.Text.Length == 0 ? "…" : card.Text, Theme.Text);
                    p.Children.Add(_liveAnswer);
                }
                else
                {
                    p.Children.Add(Markdown(card.Text));
                }
                break;
        }
        var selected = card.Id == _selected;
        var border = Card(p, selected ? Theme.Accent : card.Kind == CardKind.Error ? Theme.Failed : Theme.AccentLine);
        border.BorderThickness = new Thickness(selected ? 2 : 1);
        border.VerticalAlignment = VerticalAlignment.Top;
        border.Cursor = Cursors.Hand;
        border.ToolTip = "Show the details";
        border.PreviewMouseLeftButtonUp += (_, e) =>
        {
            // A drag to select text in the answer is not a click on the card.
            if (e.OriginalSource is FrameworkElement { Parent: System.Windows.Documents.FlowDocument } || HasSelection(border))
            {
                return;
            }
            _selected = _selected == card.Id ? null : card.Id;
            if (_board is not null)
            {
                ShowBoard(_board);
            }
        };
        return border;
    }

    private static bool HasSelection(DependencyObject root) =>
        root is System.Windows.Controls.RichTextBox { Selection.IsEmpty: false }
        || Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Any(i => HasSelection(VisualTreeHelper.GetChild(root, i)));

    private System.Windows.Controls.RichTextBox Markdown(string markdown) => new()
    {
        Document = MarkdownView.Render(markdown, Res(Theme.Text), Res(Theme.Panel)),
        IsReadOnly = true,
        BorderThickness = new Thickness(0),
        Background = Brushes.Transparent,
        IsDocumentEnabled = true,
        Padding = new Thickness(0),
    };

    /// <summary>The panel on the right with everything about one card.</summary>
    private Border Detail(BoardCard card)
    {
        var p = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var close = new Button { Icon = new SymbolIcon(SymbolRegular.Dismiss24), Appearance = ControlAppearance.Transparent, ToolTip = "Close", Padding = new Thickness(4) };
        close.Click += (_, _) => { _selected = null; if (_board is not null) ShowBoard(_board); };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(Text(card.Kind == CardKind.Step ? card.Title : card.Kind == CardKind.Request ? "Your request" : "Answer", Theme.Title, 17, FontWeights.SemiBold));
        p.Children.Add(head);
        void Section(string title, UIElement body)
        {
            var caps = Caps(title, Theme.Label);
            caps.Margin = new Thickness(0, 10, 0, 4);
            p.Children.Add(caps);
            p.Children.Add(body);
        }
        switch (card.Kind)
        {
            case CardKind.Step:
                Section("Status", Text(card.Status switch { CardStatus.Running => "Running", CardStatus.Failed => "Failed", _ => "Done" }, card.Status switch { CardStatus.Running => Theme.Running, CardStatus.Failed => Theme.Failed, _ => Theme.Done }));
                Section("Asked with", Copyable(PrettyJson(card.Arguments ?? "{}"), mono: true));
                Section("Result", Copyable(card.Result ?? "(still running)", mono: false));
                break;
            case CardKind.Request:
                Section("Text", Copyable(card.Text, mono: false));
                break;
            default:
                p.Children.Add(Markdown(card.Text));
                var copy = TextButton("Copy text", () => Clipboard.SetText(card.Text));
                copy.Margin = new Thickness(0, 12, 0, 0);
                copy.HorizontalAlignment = HorizontalAlignment.Left;
                p.Children.Add(copy);
                break;
        }
        return new Border
        {
            Width = 360, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(18, 14, 14, 14),
            Child = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        }.Use(Border.BackgroundProperty, Theme.Panel).Use(Border.BorderBrushProperty, Theme.AccentSoft);
    }

    private static System.Windows.Controls.TextBox Copyable(string text, bool mono) =>
        new System.Windows.Controls.TextBox
        {
            Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            FontFamily = mono ? new FontFamily("Cascadia Mono, Consolas") : new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = mono ? 12 : 13,
        }.Use(ForegroundProperty, Theme.Text);

    private static string PrettyJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, Pretty);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    /// <summary>The offer to keep a turn's steps as a skill. Saved only when the user presses Save (plan 5.10).</summary>
    private Border SkillOffer(SkillDraft draft)
    {
        var panel = new StackPanel();
        panel.Children.Add(Text("Save these steps as a skill?", Theme.Title, 14, FontWeights.SemiBold));
        panel.Children.Add(Text("Then Starlight can do this again by name.", Theme.Label, 12));
        foreach (var (step, i) in draft.Steps.Select((st, i) => (st, i)))
        {
            var line = Text($"{i + 1}. {step.Tool}  {Short(step.ArgumentsJson, 120)}", Theme.Text, 12);
            line.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            panel.Children.Add(line);
        }
        if (draft.Parameters.Count > 0)
        {
            panel.Children.Add(Text("Asks each time for: " + string.Join(", ", draft.Parameters), Theme.Label, 12));
        }
        var name = new Wpf.Ui.Controls.TextBox { Text = SkillRecorder.SuggestNameFor(draft.Request), Width = 260, Margin = new Thickness(0, 8, 0, 0) };
        var row = new WrapPanel();
        row.Children.Add(name);
        row.Children.Add(TextButton("Save skill", () =>
        {
            if (SkillStore.SkillName(name.Text).Length == 0)
            {
                return;
            }
            try
            {
                _skills.Approve(draft.Id, name.Text);
            }
            catch (InvalidOperationException ex)
            {
                name.ToolTip = ex.Message;
                name.BorderBrush = Res(Theme.Failed);
                return;
            }
            if (_board is not null)
            {
                ShowBoard(_board);
            }
        }, primary: true));
        row.Children.Add(TextButton("Not now", () => { _skills.DropDraft(draft.Id); if (_board is not null) ShowBoard(_board); }));
        foreach (FrameworkElement b in row.Children)
        {
            b.Margin = new Thickness(b == name ? 0 : 8, 8, 0, 0);
        }
        panel.Children.Add(row);
        var card = Card(panel);
        card.HorizontalAlignment = HorizontalAlignment.Left;
        card.MaxWidth = 720;
        return card;
    }

    // ---- the running turn ----

    /// <summary>A copy of the messages. The agent may add to the list on its own thread; a torn copy is retried.</summary>
    private static List<ChatMessage> Snapshot(Conversation c)
    {
        for (var i = 0; i < 3; i++)
        {
            try
            {
                return [.. c.Messages.Where(m => m is not null)];
            }
            catch (InvalidOperationException)
            {
            }
            catch (ArgumentException)
            {
            }
        }
        return [];
    }

    private bool Showing(string conversationId) => _page == Page.Board && _board?.Id == conversationId;

    private void OnTurnStarted(TurnStarted e)
    {
        var c = _core.Conversations.Get(e.ConversationId);
        var saved = Snapshot(c);
        // The agent may already have added this turn's request: the live turn draws it instead.
        var at = saved.FindLastIndex(m => m.Role == ChatRole.User && m.Text == e.Text);
        if (at >= 0)
        {
            saved.RemoveRange(at, saved.Count - at);
        }
        _saved = saved;
        _live = new LiveTurn(e.TurnId, e.Text);
        _liveFor = c.Id;
        _lastError = null;
        _send.Icon = new SymbolIcon(SymbolRegular.Stop24);
        _send.ToolTip = "Stop (Esc)";
        if (_page is Page.Home || Showing(c.Id) || e.Source == "voice")
        {
            ShowBoard(c);
        }
    }

    private void OnDelta(AnswerDelta e)
    {
        if (_live?.TurnId != e.TurnId)
        {
            return;
        }
        _live.AddText(e.Delta);
        if (_liveAnswer is not null && Showing(_liveFor!))
        {
            _liveAnswer.Text = _live.Answer;
            _boardScroll?.ScrollToEnd();
        }
        else if (Showing(_liveFor!))
        {
            ShowBoard(_board!);
        }
    }

    private void OnToolStarted(ToolStarted e)
    {
        if (_live?.TurnId != e.TurnId)
        {
            return;
        }
        _live.ToolStarted(e.Tool, e.ArgumentsJson);
        if (Showing(_liveFor!))
        {
            ShowBoard(_board!);
        }
    }

    private void OnToolFinished(ToolFinished e)
    {
        if (_live?.TurnId != e.TurnId)
        {
            return;
        }
        _live.ToolFinished(e.Tool, e.Ok, e.Summary);
        if (Showing(_liveFor!))
        {
            ShowBoard(_board!);
        }
    }

    private void OnCompleted(AnswerCompleted e)
    {
        if (_live?.TurnId != e.TurnId || _liveFor is null)
        {
            if (_page == Page.Home)
            {
                ShowHome();
            }
            return;
        }
        var id = _liveFor;
        _live = null;
        _liveFor = null;
        _lastError = e.Failed ? (id, e.Text) : null;
        _send.Icon = new SymbolIcon(SymbolRegular.Send24);
        _send.ToolTip = "Send";
        if (Showing(id))
        {
            ShowBoard(_core.Conversations.Get(id));
        }
    }
}
