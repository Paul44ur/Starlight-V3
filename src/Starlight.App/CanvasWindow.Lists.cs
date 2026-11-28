using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Starlight.Storage;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace Starlight.App;

/// <summary>The Boards page (it replaces the conversation list), Memory and Activity.</summary>
internal sealed partial class CanvasWindow
{
    private static Grid PageFrame(string title, string hint, UIElement? top, UIElement body)
    {
        var page = new Grid { Margin = new Thickness(28, 16, 28, 16) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(Text(title, Theme.Title, 22, FontWeights.SemiBold));
        head.Children.Add(Text(hint, Theme.Label, 13));
        if (top is not null)
        {
            ((FrameworkElement)top).Margin = new Thickness(0, 10, 0, 0);
            head.Children.Add(top);
        }
        page.Children.Add(head);
        Grid.SetRow((UIElement)body, 1);
        page.Children.Add(body);
        return page;
    }

    private Grid BoardsPage()
    {
        var search = new TextBox { PlaceholderText = "Search boards", Icon = new SymbolIcon(SymbolRegular.Search24), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320 };
        var tiles = new WrapPanel();
        void Fill()
        {
            tiles.Children.Clear();
            var q = string.IsNullOrWhiteSpace(search.Text) ? null : search.Text.Trim();
            var add = Card(new TextBlock { Text = "+ New board", FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, Theme.Label), Theme.AccentSoft, 280);
            add.Height = 110;
            add.Margin = new Thickness(0, 0, 14, 14);
            add.Cursor = Cursors.Hand;
            add.MouseLeftButtonUp += (_, _) => ShowBoard(_core.Conversations.New());
            tiles.Children.Add(add);
            foreach (var info in _core.Db.ListConversations(q))
            {
                tiles.Children.Add(Tile(info, Fill));
            }
            if (tiles.Children.Count == 1 && q is not null)
            {
                tiles.Children.Add(Text("No board matches.", Theme.Label));
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        return PageFrame("Boards", "Every conversation is kept as a board. Right-click a board to pin, rename or delete it.", search,
            new ScrollViewer { Content = tiles, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    private Border Tile(ConversationInfo info, Action refresh)
    {
        var p = new StackPanel();
        var top = new DockPanel();
        var mini = new OrbView(26, rings: false) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(mini, Dock.Left);
        top.Children.Add(mini);
        top.Children.Add(Text(info.Title, Theme.Title, 15, FontWeights.SemiBold, wrap: false));
        p.Children.Add(top);
        var sub = Text($"{When(info.Updated)} · {info.Updated.ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture)}{(info.Pinned ? " · pinned" : "")}", Theme.Label, 12);
        sub.Margin = new Thickness(36, 4, 0, 0);
        p.Children.Add(sub);
        var tile = Card(p, info.Pinned ? Theme.Accent : Theme.AccentLine, 280);
        tile.Height = 110;
        tile.Margin = new Thickness(0, 0, 14, 14);
        tile.Cursor = Cursors.Hand;
        tile.MouseLeftButtonUp += (_, _) => ShowBoard(_core.Conversations.Get(info.Id));
        var menu = new ContextMenu();
        void Item(string header, Action click)
        {
            var item = new System.Windows.Controls.MenuItem { Header = header };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Item(info.Pinned ? "Unpin" : "Pin", () => { _core.Db.PinConversation(info.Id, !info.Pinned); refresh(); });
        Item("Rename…", async () => { if (await RenameAsync(info)) refresh(); });
        Item("Forget what was learned here", async () => await ForgetLearnedAsync(info));
        Item("Delete", async () => { if (await DeleteAsync(info)) refresh(); });
        tile.ContextMenu = menu;
        return tile;
    }

    private async Task<bool> RenameAsync(ConversationInfo info)
    {
        var box = new TextBox { Text = info.Title, MinWidth = 320 };
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = "Rename board", Content = box, PrimaryButtonText = "Rename", CloseButtonText = "Cancel" };
        if (await dialog.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary || box.Text.Trim().Length == 0)
        {
            return false;
        }
        _core.Db.RenameConversation(info.Id, box.Text.Trim());
        _core.Conversations.Get(info.Id).Title = box.Text.Trim();
        return true;
    }

    private async Task<bool> DeleteAsync(ConversationInfo info)
    {
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = "Delete board", Content = $"Delete \"{info.Title}\"? This can't be undone.", PrimaryButtonText = "Delete", CloseButtonText = "Cancel" };
        if (await dialog.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
        {
            return false;
        }
        _core.Db.DeleteConversation(info.Id);
        _core.Conversations.Forget(info.Id);
        if (_board?.Id == info.Id)
        {
            _board = null;
            _selected = null;
        }
        return true;
    }

    private async Task ForgetLearnedAsync(ConversationInfo info)
    {
        var count = _memory.All().Count(f => f.Conversation == info.Id);
        if (count == 0)
        {
            await new Wpf.Ui.Controls.MessageBox { Title = "Forget this board", Content = $"Nothing was remembered from \"{info.Title}\".", CloseButtonText = "OK" }.ShowDialogAsync();
            return;
        }
        var dialog = new Wpf.Ui.Controls.MessageBox { Title = "Forget this board", Content = $"Forget the {count} fact(s) Starlight learned in \"{info.Title}\"?", PrimaryButtonText = "Forget", CloseButtonText = "Cancel" };
        if (await dialog.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary)
        {
            _memory.ForgetConversation(info.Id);
        }
    }

    private static Border Row(UIElement main, Action? delete, string deleteTip)
    {
        var row = new DockPanel();
        if (delete is not null)
        {
            var b = new Button { Icon = new SymbolIcon(SymbolRegular.Delete24), ToolTip = deleteTip, Appearance = ControlAppearance.Transparent, VerticalAlignment = VerticalAlignment.Center };
            b.SetResourceReference(ForegroundProperty, Theme.Label);
            b.Click += (_, _) => delete();
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
        }
        row.Children.Add(main);
        var card = Card(row, Theme.AccentSoft);
        card.Padding = new Thickness(14, 10, 8, 10);
        card.Margin = new Thickness(0, 0, 0, 8);
        return card;
    }

    private Grid MemoryPage()
    {
        var search = new TextBox { PlaceholderText = "Search memory", Icon = new SymbolIcon(SymbolRegular.Search24), MaxWidth = 520, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left };
        var list = new StackPanel();
        var skillList = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            var facts = _memory.All(string.IsNullOrWhiteSpace(search.Text) ? null : search.Text.Trim());
            if (facts.Count == 0)
            {
                list.Children.Add(Text(string.IsNullOrWhiteSpace(search.Text) ? "Nothing remembered yet." : "No fact matches.", Theme.Label));
            }
            foreach (var f in facts)
            {
                var text = new StackPanel();
                text.Children.Add(Text(f.Text, Theme.Title));
                text.Children.Add(Text($"{f.Topic} · {f.Updated.ToString("d MMM yyyy", CultureInfo.CurrentCulture)}", Theme.Label, 12));
                list.Children.Add(Row(text, () => { _memory.Forget(f.Id); Fill(); }, "Forget this"));
            }
        }
        void FillSkills()
        {
            skillList.Children.Clear();
            var head = Text("Skills", Theme.Title, 17, FontWeights.SemiBold);
            head.Margin = new Thickness(0, 18, 0, 8);
            skillList.Children.Add(head);
            var skills = _skills.All();
            if (skills.Count == 0)
            {
                skillList.Children.Add(Text("No skills yet. After a task with several steps, Starlight offers to save it here.", Theme.Label));
            }
            foreach (var sk in skills)
            {
                var text = new StackPanel();
                text.Children.Add(Text($"{sk.Name}({string.Join(", ", sk.Parameters)})", Theme.Title));
                text.Children.Add(Text($"{sk.Steps.Count} steps: {string.Join(", ", sk.Steps.Select(st => st.Tool))} · first made for \"{Short(sk.Description, 80)}\"", Theme.Label, 12));
                skillList.Children.Add(Row(text, () => { _skills.Delete(sk.Name); FillSkills(); }, "Delete this skill"));
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        FillSkills();
        var both = new StackPanel { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        both.Children.Add(list);
        both.Children.Add(skillList);
        return PageFrame("Memory", "What Starlight remembers about you, and the skills you saved. Delete anything you don't want kept.", search,
            new ScrollViewer { Content = both, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }

    private Grid ActivityPage()
    {
        var since = DateTimeOffset.Now.AddDays(-7);
        var turns = _core.Db.Stats("turn.seconds", since);
        var speed = _core.Db.Stats("model.tokens_per_second", since);
        var first = _core.Db.Stats("model.first_token_seconds", since);
        var audit = _core.Db.RecentAudit(5000).Where(a => a.Time >= since).ToList();
        static string Median(List<StatRow> rows, string unit, string format)
        {
            if (rows.Count == 0)
            {
                return "–";
            }
            var v = rows.Select(r => r.Value).Order().ToList();
            return v[v.Count / 2].ToString(format, CultureInfo.CurrentCulture) + unit;
        }
        var stats = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        void Stat(string title, string value, string note)
        {
            var p = new StackPanel();
            p.Children.Add(Caps(title, Theme.Label));
            p.Children.Add(Text(value, Theme.Title, 22, FontWeights.SemiBold));
            p.Children.Add(Text(note, Theme.Label, 12));
            var c = Card(p, Theme.AccentSoft, 190);
            c.Margin = new Thickness(0, 0, 12, 12);
            stats.Children.Add(c);
        }
        Stat("Requests", turns.Count.ToString(CultureInfo.CurrentCulture), $"{turns.Count(t => t.Detail == "voice")} by voice");
        Stat("Time per request", Median(turns, " s", "0.0"), "median");
        Stat("Actions", audit.Count.ToString(CultureInfo.CurrentCulture), $"{audit.Count(a => !a.Ok)} failed or declined");
        Stat("Model speed", Median(speed, " tokens/s", "0"), "median");
        Stat("First word after", Median(first, " s", "0.00"), "median");

        var list = new StackPanel();
        var top = audit.GroupBy(a => a.Tool).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key}: {g.Count()}");
        var used = Text("Most used tools: " + (audit.Count == 0 ? "none yet" : string.Join(", ", top)), Theme.Text, 13);
        used.Margin = new Thickness(0, 0, 0, 16);
        list.Children.Add(stats);
        list.Children.Add(used);
        var head = Text("Every action, newest first", Theme.Title, 17, FontWeights.SemiBold);
        head.Margin = new Thickness(0, 0, 0, 8);
        list.Children.Add(head);
        var recent = _core.Db.RecentAudit(300);
        if (recent.Count == 0)
        {
            list.Children.Add(Text("Nothing yet.", Theme.Label));
        }
        foreach (var e in recent)
        {
            var who = e.ApprovedBy == "user" ? "approved by you" : e.ApprovedBy == "auto" ? "safe" : e.ApprovedBy;
            var line = new StackPanel();
            var top1 = new DockPanel();
            var status = Caps(e.Ok ? "done" : "failed", e.Ok ? Theme.Done : Theme.Failed);
            status.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(status, Dock.Right);
            top1.Children.Add(status);
            top1.Children.Add(Text($"{e.Time.ToString("dd MMM HH:mm:ss", CultureInfo.CurrentCulture)}   {Agent.Board.StepTitle(e.Tool)}", Theme.Title, 13, FontWeights.SemiBold, wrap: false));
            line.Children.Add(top1);
            var args = Text(Short(e.ArgumentsJson, 140), Theme.Text, 12);
            args.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            line.Children.Add(args);
            line.Children.Add(Text($"{e.Source}, {who}: {Short(e.Result.Replace('\n', ' '), 180)}", Theme.Label, 12));
            list.Children.Add(Row(line, null, ""));
        }
        var body = new StackPanel { MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left };
        body.Children.Add(list);
        return PageFrame("Activity", "The last 7 days, and every action Starlight took.", null,
            new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
    }
}
