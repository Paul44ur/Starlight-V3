using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Starlight.Agent;
using Starlight.Events;
using Starlight.Memory;
using Starlight.Model;
using Starlight.Skills;
using Starlight.Tools;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Starlight.App;

/// <summary>
/// The main window (plan 5.6): a dark canvas with the orb at its centre. A rail on the left switches between Home,
/// Boards, Memory and Activity; Settings opens its own window. Every conversation is a board of cards.
/// Questions that need a Yes or No show in a bar at the bottom of every page.
/// </summary>
internal sealed partial class CanvasWindow : FluentWindow
{
    private enum Page { Home, Board, Boards, Memory, Activity }

    private readonly AssistantCore _core;
    private readonly MemoryStore _memory;
    private readonly SkillStore _skills;
    private readonly ModelHost _model;
    private readonly ApprovalBroker _approvals;
    private readonly Action _openSettings;
    private readonly ContentControl _view = new();
    private readonly Border _grid = new();
    private readonly Border _approvalBar = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(24, 0, 24, 16), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(18, 14, 18, 14) };
    private readonly Dictionary<Page, Button> _rail = [];
    private readonly List<IDisposable> _subs = [];
    private readonly OrbView _orb = new(300);
    private Page _page = Page.Home;
    private string _modelStatus;

    public CanvasWindow(AssistantCore core, MemoryStore memory, SkillStore skills, ModelHost model, ApprovalBroker approvals, Action openSettings)
    {
        _core = core;
        _memory = memory;
        _skills = skills;
        _model = model;
        _approvals = approvals;
        _openSettings = openSettings;
        _modelStatus = model.State.ToString();
        Title = core.Settings.Current.General.AssistantName;
        Width = 1180;
        Height = 760;
        MinWidth = 760;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = WindowBackdropType.None;
        this.Use(BackgroundProperty, Theme.Background);

        _askBar = BuildAskBar();
        _approvalBar.Use(Border.BackgroundProperty, Theme.Panel).Use(Border.BorderBrushProperty, Theme.AccentLine);

        var rail = new StackPanel { Margin = new Thickness(0, 12, 0, 12) };
        var railBottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 12) };
        rail.Children.Add(RailButton(Page.Home, SymbolRegular.Home24, "Home", ShowHome));
        rail.Children.Add(RailButton(Page.Boards, SymbolRegular.Grid24, "Boards", () => Go(Page.Boards)));
        rail.Children.Add(RailButton(Page.Memory, SymbolRegular.Lightbulb24, "Memory and skills", () => Go(Page.Memory)));
        rail.Children.Add(RailButton(Page.Activity, SymbolRegular.History24, "Activity and statistics", () => Go(Page.Activity)));
        var settings = IconButton(SymbolRegular.Settings24, "Settings", _openSettings);
        railBottom.Children.Add(settings);
        var railGrid = new Grid { Width = 64 };
        railGrid.Children.Add(rail);
        railGrid.Children.Add(railBottom);
        var railBorder = new Border { Child = railGrid, BorderThickness = new Thickness(0, 0, 1, 0) }
            .Use(Border.BackgroundProperty, Theme.Panel).Use(Border.BorderBrushProperty, Theme.AccentSoft);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition());
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(_grid);
        content.Children.Add(_view);
        Grid.SetRow(_approvalBar, 1);
        content.Children.Add(_approvalBar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(content, 1);
        body.Children.Add(railBorder);
        body.Children.Add(content);

        var root = new DockPanel();
        var titleBar = new TitleBar { Title = Title };
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);
        root.Children.Add(body);
        Content = root;

        PaintGrid();
        Theme.Changed += OnTheme;
        _subs.Add(core.Events.Subscribe<TurnStarted>(e => Dispatcher.BeginInvoke(() => OnTurnStarted(e))));
        _subs.Add(core.Events.Subscribe<AnswerDelta>(e => Dispatcher.BeginInvoke(() => OnDelta(e))));
        _subs.Add(core.Events.Subscribe<ToolStarted>(e => Dispatcher.BeginInvoke(() => OnToolStarted(e))));
        _subs.Add(core.Events.Subscribe<ToolFinished>(e => Dispatcher.BeginInvoke(() => OnToolFinished(e))));
        _subs.Add(core.Events.Subscribe<AnswerCompleted>(e => Dispatcher.BeginInvoke(() => OnCompleted(e))));
        _subs.Add(core.Events.Subscribe<StateChanged>(e => Dispatcher.BeginInvoke(() => _orb.SetState(e.State))));
        _subs.Add(core.Events.Subscribe<AudioLevel>(e => Dispatcher.BeginInvoke(() => _orb.SetLevel(e.Level))));
        _subs.Add(core.Events.Subscribe<ModelStatus>(e => Dispatcher.BeginInvoke(() => { _modelStatus = e.Status; if (_page == Page.Home) ShowHome(); })));
        _subs.Add(core.Events.Subscribe<SkillOffered>(e => Dispatcher.BeginInvoke(() =>
        {
            if (_page == Page.Board && _board?.Id == e.ConversationId && _live is null)
            {
                ShowBoard(_board);
            }
        })));
        _approvals.Changed += OnApprovalChanged;
        Closed += (_, _) =>
        {
            _subs.ForEach(s => s.Dispose());
            _approvals.Changed -= OnApprovalChanged;
            Theme.Changed -= OnTheme;
            _orb.Detach();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _live is not null)
            {
                _core.Agent?.CancelCurrent();
                e.Handled = true;
            }
        };

        ShowApproval(_approvals.Pending);
        ShowHome();
    }

    private void OnTheme()
    {
        PaintGrid();
        Go(_page);
    }

    private void PaintGrid() => _grid.Background = Theme.DotGrid(Theme.ColorOf(Theme.Colours.Accent, 0.14));

    private void Go(Page page)
    {
        switch (page)
        {
            case Page.Home: ShowHome(); break;
            case Page.Board when _board is not null: ShowBoard(_board); break;
            case Page.Board: ShowHome(); break;
            case Page.Boards: SetPage(Page.Boards, BoardsPage()); break;
            case Page.Memory: SetPage(Page.Memory, MemoryPage()); break;
            case Page.Activity: SetPage(Page.Activity, ActivityPage()); break;
        }
    }

    private void SetPage(Page page, UIElement element)
    {
        _page = page;
        _view.Content = element;
        foreach (var (p, b) in _rail)
        {
            b.SetResourceReference(ForegroundProperty, p == page || (page == Page.Board && p == Page.Boards) ? Theme.Accent : Theme.Label);
        }
    }

    /// <summary>The ask bar and the orb move between pages; an element may only have one parent.</summary>
    private static void Detach(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    private Button RailButton(Page page, SymbolRegular icon, string tip, Action go)
    {
        var b = IconButton(icon, tip, go);
        b.Margin = new Thickness(0, 0, 0, 10);
        _rail[page] = b;
        return b;
    }

    private static Button IconButton(SymbolRegular icon, string tip, Action click)
    {
        var b = new Button
        {
            Icon = new SymbolIcon(icon) { FontSize = 22 },
            ToolTip = tip,
            Appearance = ControlAppearance.Transparent,
            Width = 44,
            Height = 44,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        b.SetResourceReference(ForegroundProperty, Theme.Label);
        b.Click += (_, _) => click();
        return b;
    }

    // ---- small builders ----

    private static TextBlock Text(string text, string brush, double size = 14, FontWeight? weight = null, bool wrap = true) =>
        new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis }
            .Use(TextBlock.ForegroundProperty, brush);

    /// <summary>A small upper-case label, as on the cards ("DONE", "MODEL").</summary>
    private static TextBlock Caps(string text, string brush) =>
        new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold }.Use(TextBlock.ForegroundProperty, brush);

    private static Border Card(UIElement child, string border = Theme.AccentLine, double width = double.NaN) =>
        new Border { Child = child, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 12), Width = width }
            .Use(Border.BackgroundProperty, Theme.Surface).Use(Border.BorderBrushProperty, border);

    private static Button TextButton(string text, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Appearance = primary ? ControlAppearance.Primary : ControlAppearance.Secondary, Margin = new Thickness(8, 0, 0, 0), MinWidth = 72 };
        b.Click += (_, _) => click();
        return b;
    }

    // ---- approvals ----

    private void OnApprovalChanged(ApprovalRequest? request) => Dispatcher.BeginInvoke(() => ShowApproval(request));

    private void ShowApproval(ApprovalRequest? request)
    {
        if (request is null)
        {
            _approvalBar.Visibility = Visibility.Collapsed;
            _approvalBar.Child = null;
            return;
        }
        var text = new StackPanel();
        text.Children.Add(Text("May I do this?", Theme.Title, 16, FontWeights.SemiBold));
        text.Children.Add(Text(request.Question, Theme.Text));
        text.Children.Add(Text($"{Board.StepTitle(request.Tool)} · asked from {request.Source}", Theme.Label, 12));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        // No comes first and has the focus, so a stray Enter or Space never grants anything.
        var no = TextButton("No", () => _approvals.Answer(ApprovalAnswer.No));
        no.IsDefault = true;
        buttons.Children.Add(no);
        buttons.Children.Add(TextButton("Yes", () => _approvals.Answer(ApprovalAnswer.Yes), primary: true));
        if (request.CanRemember)
        {
            buttons.Children.Add(TextButton("Always allow", () => _approvals.Answer(ApprovalAnswer.Always)));
        }
        var row = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(text);
        _approvalBar.Child = row;
        _approvalBar.Visibility = Visibility.Visible;
        no.Focus();
    }

    private static Brush StatusBrush(FrameworkElement owner, CardStatus status) =>
        (Brush)owner.FindResource(status switch { CardStatus.Running => Theme.Running, CardStatus.Failed => Theme.Failed, _ => Theme.Done });

    private Brush Res(string key) => (Brush)FindResource(key);

    private static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
