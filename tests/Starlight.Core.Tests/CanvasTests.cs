using Microsoft.Extensions.AI;
using Starlight.Agent;
using Starlight.Appearance;
using Starlight.Settings;
using Starlight.Tools;

namespace Starlight.Tests;

public class PaletteTests
{
    public static TheoryData<ColourScheme> Schemes => [.. Enum.GetValues<ColourScheme>()];

    [Theory]
    [MemberData(nameof(Schemes))]
    public void Every_scheme_passes_WCAG_AA(ColourScheme scheme)
    {
        var p = Palette.For(scheme);
        var card = p.CardOnScreen;
        // Small text needs 4.5 : 1, lines and large text 3 : 1.
        Assert.True(Palette.Contrast(p.Text, card) >= 4.5, "text on a card");
        Assert.True(Palette.Contrast(p.Title, card) >= 4.5, "titles on a card");
        Assert.True(Palette.Contrast(p.Label, p.Background) >= 4.5, "labels on the background");
        foreach (var status in new[] { p.Done, p.Running, p.Failed })
        {
            Assert.True(Palette.Contrast(status, card) >= 4.5, "status word on a card");
        }
        Assert.True(Palette.Contrast(p.Accent, p.Background) >= 3, "accent lines");
    }

    [Theory]
    [MemberData(nameof(Schemes))]
    public void Status_colours_differ_from_the_accent_and_each_other(ColourScheme scheme)
    {
        var p = Palette.For(scheme);
        string[] colours = [p.Accent, p.Done, p.Running, p.Failed];
        Assert.Equal(colours.Length, colours.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_scheme_has_its_own_palette() =>
        Assert.Equal(Enum.GetValues<ColourScheme>().Length, Enum.GetValues<ColourScheme>().Select(s => Palette.For(s).Accent).Distinct().Count());

    [Fact]
    public void Contrast_matches_the_known_extremes()
    {
        Assert.Equal(21, Palette.Contrast("#000000", "#ffffff"), 1);
        Assert.Equal(1, Palette.Contrast("#3ee8b0", "#3ee8b0"), 3);
    }

    [Fact]
    public void Old_settings_files_load_with_the_default_scheme_and_a_choice_is_kept()
    {
        using var env = new TestEnv();
        File.WriteAllText(env.Paths.SettingsFile, """{ "general": { "userName": "x" } }""");
        var store = new SettingsStore(env.Paths.SettingsFile);
        Assert.Equal(ColourScheme.Aurora, store.Current.Appearance.Scheme);
        store.Update(s => s.Appearance.Scheme = ColourScheme.Synthwave);
        Assert.Equal(ColourScheme.Synthwave, new SettingsStore(env.Paths.SettingsFile).Current.Appearance.Scheme);
    }
}

public class BoardTests
{
    private static ChatMessage Call(string id, string tool, string arg) =>
        new(ChatRole.Assistant, [new FunctionCallContent(id, tool, new Dictionary<string, object?> { ["query"] = arg })]);

    private static ChatMessage Result(string id, string text) => new(ChatRole.Tool, [new FunctionResultContent(id, text)]);

    [Fact]
    public void A_turn_links_request_through_each_step_to_the_answer()
    {
        var board = Board.Build(
        [
            new(ChatRole.User, "Plan a weekend in Prague"),
            Call("a", "web_search", "trains Leipzig Prague"),
            Call("b", "web_search", "hotels Prague"),
            Result("a", "3 trains"),
            Result("b", "ERROR: no network"),
            new(ChatRole.Assistant, "Here is the plan."),
        ]);
        Assert.Equal([CardKind.Request, CardKind.Step, CardKind.Step, CardKind.Answer], board.Cards.Select(c => c.Kind));
        var steps = board.Cards.Where(c => c.Kind == CardKind.Step).ToList();
        Assert.Equal([CardStatus.Done, CardStatus.Failed], steps.Select(s => s.Status));
        Assert.Equal("Web search", steps[0].Title);
        Assert.Equal("trains Leipzig Prague", steps[0].Text);
        Assert.Equal(4, board.Links.Count);
        Assert.All(steps, s => Assert.Contains(new BoardLink("t0-request", s.Id), board.Links));
        Assert.All(steps, s => Assert.Contains(new BoardLink(s.Id, "t0-answer"), board.Links));
    }

    [Fact]
    public void Turns_take_as_many_rows_as_their_steps_and_cards_never_overlap()
    {
        var board = Board.Build(
        [
            new(ChatRole.User, "one"), Call("a", "x", "1"), Call("b", "y", "2"), Call("c", "z", "3"),
            Result("a", "ok"), Result("b", "ok"), Result("c", "ok"), new(ChatRole.Assistant, "done"),
            new(ChatRole.User, "two"), new(ChatRole.Assistant, "short answer"),
        ]);
        Assert.Equal(3, board.Cards.Single(c => c.Text == "two").Row);
        Assert.Equal(4, board.Rows);
        Assert.Equal(board.Cards.Count, board.Cards.Select(c => (c.Column, c.Row)).Distinct().Count());
        Assert.Contains(new BoardLink("t1-request", "t1-answer"), board.Links);
    }

    [Fact]
    public void Summaries_and_pictures_for_the_model_are_not_cards()
    {
        var board = Board.Build(
        [
            new(ChatRole.User, "Summary of our earlier conversation: ..."), new(ChatRole.Assistant, "Understood."),
            new(ChatRole.User, "hi"), new(ChatRole.Assistant, "hello"),
        ]);
        Assert.Equal(["hi", "hello"], board.Cards.Select(c => c.Text));
    }

    [Fact]
    public void A_step_without_a_result_is_running()
    {
        var board = Board.Build([new(ChatRole.User, "go"), Call("a", "files_find", "*.txt")]);
        Assert.Equal(CardStatus.Running, board.Cards.Single(c => c.Kind == CardKind.Step).Status);
    }

    [Fact]
    public void The_live_turn_is_added_below_the_saved_ones_and_tracks_its_steps()
    {
        var live = new LiveTurn("t", "find my notes");
        live.ToolStarted("files_find", """{"pattern":"notes"}""");
        live.ToolStarted("files_find", """{"pattern":"todo"}""");
        live.ToolFinished("files_find", ok: true, "2 files");
        live.AddText("Found ");
        live.AddText("them.");
        var board = Board.Build([new(ChatRole.User, "hi"), new(ChatRole.Assistant, "hello")], live);
        var steps = board.Cards.Where(c => c.Kind == CardKind.Step).ToList();
        Assert.Equal([CardStatus.Done, CardStatus.Running], steps.Select(s => s.Status));
        Assert.Equal("notes", steps[0].Text);
        var answer = board.Cards[^1];
        Assert.Equal(("Found them.", CardStatus.Running), (answer.Text, answer.Status));
        Assert.Equal(1, board.Cards.Single(c => c.Text == "find my notes").Row);
    }

    [Fact]
    public void A_failed_live_turn_ends_in_an_error_card()
    {
        var live = new LiveTurn("t", "do it");
        live.Fail("The model is not running.");
        var card = Board.Build([], live).Cards[^1];
        Assert.Equal((CardKind.Error, CardStatus.Failed), (card.Kind, card.Status));
    }

    [Fact]
    public void Step_text_is_empty_for_odd_arguments()
    {
        Assert.Equal("", Board.StepText("not json"));
        Assert.Equal("", Board.StepText("""{"n": 3}"""));
        Assert.Equal("Screen look", Board.StepTitle("screen_look"));
    }
}

public class ApprovalBrokerTests
{
    private static ApprovalRequest Ask(string tool) => new(tool, "May I?", "{}", "chat");

    [Fact]
    public async Task Questions_are_answered_in_order()
    {
        var broker = new ApprovalBroker();
        var seen = new List<string?>();
        broker.Changed += r => seen.Add(r?.Tool);
        var first = broker.RequestAsync(Ask("a"), CancellationToken.None);
        var second = broker.RequestAsync(Ask("b"), CancellationToken.None);
        Assert.Equal("a", broker.Pending?.Tool);
        Assert.True(broker.Answer(ApprovalAnswer.Yes));
        Assert.Equal(ApprovalAnswer.Yes, await first);
        Assert.Equal("b", broker.Pending?.Tool);
        Assert.True(broker.Answer(ApprovalAnswer.No));
        Assert.Equal(ApprovalAnswer.No, await second);
        Assert.False(broker.IsAsking);
        Assert.False(broker.Answer(ApprovalAnswer.Yes));
        Assert.Equal(["a", "b", null], seen);
    }

    [Fact]
    public async Task A_cancelled_question_is_a_no_and_leaves_the_queue()
    {
        var broker = new ApprovalBroker();
        using var cts = new CancellationTokenSource();
        var first = broker.RequestAsync(Ask("a"), cts.Token);
        var second = broker.RequestAsync(Ask("b"), CancellationToken.None);
        await cts.CancelAsync();
        Assert.Equal(ApprovalAnswer.No, await first);
        Assert.Equal("b", broker.Pending?.Tool);
        broker.Answer(ApprovalAnswer.Always);
        Assert.Equal(ApprovalAnswer.Always, await second);
    }

    [Fact]
    public async Task An_already_cancelled_question_is_never_shown()
    {
        var broker = new ApprovalBroker();
        var shown = false;
        broker.Changed += _ => shown = true;
        Assert.Equal(ApprovalAnswer.No, await broker.RequestAsync(Ask("a"), new CancellationToken(canceled: true)));
        Assert.False(shown);
    }
}
