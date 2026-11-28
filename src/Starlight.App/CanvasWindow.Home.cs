using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Microsoft.Extensions.AI;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace Starlight.App;

/// <summary>Home (the orb with the recent boards around it) and the ask bar, which Home and the boards share.</summary>
internal sealed partial class CanvasWindow
{
    private const int MaxTextAttachment = 100_000;
    private const long MaxPictureAttachment = 10 * 1024 * 1024;
    private static readonly string[] TextExtensions = [".txt", ".md", ".csv", ".json", ".log", ".xml", ".yaml", ".yml", ".ini", ".cs", ".py", ".js", ".ts", ".html", ".css", ".ps1", ".bat", ".sql"];

    private readonly StackPanel _askBar;
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 160, BorderThickness = new Thickness(0),
        PlaceholderText = "Ask anything…  (Enter sends, Shift+Enter for a new line)", VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button _send = new() { Icon = new SymbolIcon(SymbolRegular.Send24), ToolTip = "Send", Appearance = ControlAppearance.Primary, Width = 40, Height = 36, Padding = new Thickness(0) };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(4, 0, 0, 6) };
    private readonly List<(string Name, AIContent Content)> _attachments = [];

    /// <summary>The start page: the orb in the middle, the three most recent boards linked to it, status at the bottom.</summary>
    public void ShowHome()
    {
        Detach(_askBar);
        Detach(_orb);
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition());
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var stage = new Canvas { ClipToBounds = true };
        var links = new Canvas { IsHitTestVisible = false };
        stage.Children.Add(links);
        stage.Children.Add(_orb);
        var g = _core.Settings.Current.General;
        var greet = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var hour = DateTime.Now.Hour;
        var hello = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
        greet.Children.Add(new TextBlock { Text = g.UserName.Length > 0 ? $"{hello}, {g.UserName}" : hello, FontSize = 24, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center }.Use(TextBlock.ForegroundProperty, Theme.Title));
        greet.Children.Add(new TextBlock { Text = VoiceHint(), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) }.Use(TextBlock.ForegroundProperty, Theme.Label));
        stage.Children.Add(greet);

        var recent = _core.Db.ListConversations(limit: 3);
        var chips = new List<Border>();
        foreach (var info in recent)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Text(Short(info.Title, 36), Theme.Text, 13, wrap: false));
            row.Children.Add(new TextBlock { Text = "  " + When(info.Updated), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, Theme.Label));
            var chip = new Border { Child = row, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Padding = new Thickness(12, 5, 12, 5), Cursor = Cursors.Hand, ToolTip = "Open this board" }
                .Use(Border.BackgroundProperty, Theme.Surface).Use(Border.BorderBrushProperty, Theme.AccentLine);
            var id = info.Id;
            chip.MouseLeftButtonUp += (_, _) => ShowBoard(_core.Conversations.Get(id));
            stage.Children.Add(chip);
            chips.Add(chip);
        }

        // Places the orb and the chips from the stage's size, then draws a curve from the orb to each chip.
        (double X, double Y)[] spots = [(0.2, 0.22), (0.8, 0.22), (0.8, 0.68)];
        void Place()
        {
            var (w, h) = (stage.ActualWidth, stage.ActualHeight);
            if (w <= 0 || h <= 0)
            {
                return;
            }
            var size = Math.Clamp(Math.Min(w, h) * 0.55, 160, 300);
            _orb.Width = _orb.Height = size;
            var (ox, oy) = (w / 2, h * 0.44);
            Canvas.SetLeft(_orb, ox - size / 2);
            Canvas.SetTop(_orb, oy - size / 2);
            Canvas.SetLeft(greet, ox - greet.ActualWidth / 2);
            Canvas.SetTop(greet, oy + size / 2 + 8);
            links.Children.Clear();
            for (var i = 0; i < chips.Count; i++)
            {
                var c = chips[i];
                var (cx, cy) = (w * spots[i].X, h * spots[i].Y);
                Canvas.SetLeft(c, cx - c.ActualWidth / 2);
                Canvas.SetTop(c, cy - c.ActualHeight / 2);
                links.Children.Add(Curve(new Point(ox, oy), new Point(cx + (cx < ox ? c.ActualWidth / 2 : -c.ActualWidth / 2), cy), dashed: false));
            }
        }
        stage.SizeChanged += (_, _) => Place();
        greet.SizeChanged += (_, _) => Place();
        chips.ForEach(c => c.SizeChanged += (_, _) => Place());

        var status = new DockPanel { Margin = new Thickness(28, 0, 28, 10) };
        var model = Status("Model", ModelLine());
        var voice = Status("Voice", VoiceLine());
        voice.HorizontalAlignment = HorizontalAlignment.Right;
        ((TextBlock)voice.Children[0]).HorizontalAlignment = HorizontalAlignment.Right;
        DockPanel.SetDock(model, Dock.Left);
        status.Children.Add(model);
        status.Children.Add(voice);
        Grid.SetRow(status, 1);

        Grid.SetRow(_askBar, 2);
        page.Children.Add(stage);
        page.Children.Add(status);
        SetPage(Page.Home, page);
        page.Children.Add(_askBar);
    }

    private static StackPanel Status(string label, string value)
    {
        var p = new StackPanel();
        p.Children.Add(Caps(label, Theme.Label));
        p.Children.Add(Text(value, Theme.Title, 14, FontWeights.SemiBold, wrap: false));
        return p;
    }

    private string ModelLine()
    {
        var file = _core.Settings.Current.Model.ChatModelFile;
        var name = file.Length == 0 ? "None chosen yet" : System.IO.Path.GetFileNameWithoutExtension(file);
        return file.Length == 0 ? name : $"{Short(name, 40)} · {_modelStatus.ToLowerInvariant()}";
    }

    private string VoiceLine()
    {
        var v = _core.Settings.Current.Voice;
        return !v.Enabled ? "Off" : v.InputDevice.Length > 0 ? Short(v.InputDevice, 40) : "Default microphone";
    }

    private string VoiceHint()
    {
        var v = _core.Settings.Current.Voice;
        return !v.Enabled ? "Type below to ask"
            : v.WakeWordEnabled ? $"Say \"{v.WakePhrase}\", hold {v.PushToTalkHotkey}, or type below"
            : $"Hold {v.PushToTalkHotkey} to talk, or type below";
    }

    private static string When(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var days = (DateTime.Today - local.Date).Days;
        return days switch
        {
            0 => "today",
            1 => "yesterday",
            < 7 => local.ToString("ddd", CultureInfo.CurrentCulture),
            _ => local.ToString("d MMM", CultureInfo.CurrentCulture),
        };
    }

    /// <summary>A soft S-curve between two points, as on the mock-up.</summary>
    private Path Curve(Point a, Point b, bool dashed)
    {
        var mid = (a.X + b.X) / 2;
        var fig = new PathFigure { StartPoint = a, Segments = { new BezierSegment(new Point(mid, a.Y), new Point(mid, b.Y), b, true) } };
        var path = new Path { Data = new PathGeometry([fig]), StrokeThickness = 1.4, Stroke = Res(dashed ? Theme.Accent : Theme.AccentLine) };
        if (dashed)
        {
            path.StrokeDashArray = [3, 4];
        }
        return path;
    }

    // ---- the ask bar ----

    private StackPanel BuildAskBar()
    {
        var attach = new Button { Icon = new SymbolIcon(SymbolRegular.Attach24), ToolTip = "Attach a picture or a text file", Appearance = ControlAppearance.Transparent, Width = 36, Height = 36, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0) };
        attach.SetResourceReference(ForegroundProperty, Theme.Label);
        attach.Click += (_, _) => Attach();
        _send.Click += async (_, _) => await SendOrStopAsync();
        _input.SetResourceReference(ForegroundProperty, Theme.Title);
        _input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                await SendOrStopAsync();
            }
        };
        var mini = new OrbView(24, rings: false) { Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        DockPanel.SetDock(mini, Dock.Left);
        DockPanel.SetDock(attach, Dock.Left);
        DockPanel.SetDock(_send, Dock.Right);
        row.Children.Add(mini);
        row.Children.Add(attach);
        row.Children.Add(_send);
        row.Children.Add(_input);
        var box = new Border { Child = row, CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 8, 6) }
            .Use(Border.BackgroundProperty, Theme.Surface).Use(Border.BorderBrushProperty, Theme.AccentLine);
        var bar = new StackPanel { Margin = new Thickness(28, 4, 28, 18) };
        bar.Children.Add(_chips);
        bar.Children.Add(box);
        return bar;
    }

    private async Task SendOrStopAsync()
    {
        if (_live is not null)
        {
            _core.Agent?.CancelCurrent();
            return;
        }
        var text = _input.Text.Trim();
        if (text.Length == 0 && _attachments.Count == 0)
        {
            return;
        }
        if (_core.Agent is null)
        {
            _input.ToolTip = "Starlight is still starting.";
            return;
        }
        var conversation = _page == Page.Board && _board is not null ? _board : _core.Conversations.New();
        _core.Conversations.Use(conversation);
        var extra = new List<AIContent>();
        var full = new StringBuilder(text);
        foreach (var (name, content) in _attachments)
        {
            if (content is TextContent t)
            {
                full.Append(CultureInfo.InvariantCulture, $"\n\nAttached file {name}:\n```\n{t.Text}\n```");
            }
            else
            {
                extra.Add(content);
            }
        }
        _input.Text = "";
        _input.ToolTip = null;
        _attachments.Clear();
        _chips.Children.Clear();
        if (_board?.Id != conversation.Id || _page != Page.Board)
        {
            ShowBoard(conversation);
        }
        await _core.Agent.RunAsync(conversation, full.ToString(), "chat", attachments: extra.Count > 0 ? extra : null);
    }

    private void Attach()
    {
        var dialog = new OpenFileDialog { Title = "Attach files", Multiselect = true, Filter = "Pictures and text|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;" + string.Join(';', TextExtensions.Select(e => "*" + e)) + "|All files|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        foreach (var file in dialog.FileNames)
        {
            var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            var name = System.IO.Path.GetFileName(file);
            try
            {
                if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif")
                {
                    if (string.IsNullOrWhiteSpace(_core.Settings.Current.Model.VisionProjectorFile))
                    {
                        Chip($"{name}: the model can't see pictures (no vision projector in Settings)", null);
                    }
                    else if (new FileInfo(file).Length > MaxPictureAttachment)
                    {
                        Chip($"{name}: pictures can be up to 10 MB", null);
                    }
                    else
                    {
                        var mime = ext switch { ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".bmp" => "image/bmp", ".gif" => "image/gif", _ => "image/png" };
                        Chip(name, new DataContent(File.ReadAllBytes(file), mime));
                    }
                }
                else if (TextExtensions.Contains(ext))
                {
                    if (new FileInfo(file).Length > MaxTextAttachment)
                    {
                        Chip($"{name}: text files can be up to 100 KB", null);
                    }
                    else
                    {
                        Chip(name, new TextContent(File.ReadAllText(file)));
                    }
                }
                else
                {
                    Chip($"{name}: only pictures and text files up to 100 KB can be attached", null);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Chip($"{name}: could not be read ({ex.Message})", null);
            }
        }
    }

    private void Chip(string label, AIContent? content)
    {
        (string, AIContent)? entry = content is null ? null : (label, content);
        if (entry is { } e)
        {
            _attachments.Add(e);
        }
        var chip = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1),
            Child = Text((content is null ? "⚠ " : "📎 ") + label, content is null ? Theme.Failed : Theme.Text, 12.5),
            ToolTip = "Click to remove",
        }.Use(Border.BackgroundProperty, Theme.Surface).Use(Border.BorderBrushProperty, Theme.AccentSoft);
        chip.MouseLeftButtonUp += (_, _) =>
        {
            _chips.Children.Remove(chip);
            // By content, not name: two files may share a name.
            if (entry is { } e2)
            {
                _attachments.RemoveAll(a => ReferenceEquals(a.Content, e2.Item2));
            }
        };
        _chips.Children.Add(chip);
    }
}
