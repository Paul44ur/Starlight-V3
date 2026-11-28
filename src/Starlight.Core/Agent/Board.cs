using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Starlight.Agent;

public enum CardKind { Request, Step, Answer, Error }

public enum CardStatus { Done, Running, Failed }

/// <summary>
/// One card on a board. <paramref name="Column"/> 0 is the request, 1 the tool steps, 2 the answer.
/// <paramref name="Row"/> counts from the top of the whole board.
/// </summary>
public sealed record BoardCard(
    string Id, CardKind Kind, string Title, string Text, CardStatus Status, int Column, int Row,
    string? Arguments = null, string? Result = null, int Pictures = 0);

/// <summary>A line between two cards.</summary>
public sealed record BoardLink(string From, string To);

/// <summary>
/// A conversation drawn as a board (plan 5.6): each turn is a band of cards. The request sits on the left, one card per
/// tool step in the middle, and the answer on the right, with lines from the request through the steps to the answer.
/// </summary>
public sealed record Board(IReadOnlyList<BoardCard> Cards, IReadOnlyList<BoardLink> Links)
{
    /// <summary>The number of rows the board uses.</summary>
    public int Rows => Cards.Count == 0 ? 0 : Cards.Max(c => c.Row) + 1;

    public static Board Build(IEnumerable<ChatMessage> messages, LiveTurn? live = null)
    {
        var list = messages.ToList();
        var results = list.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .GroupBy(r => r.CallId ?? "").ToDictionary(g => g.Key, g => g.Last().Result?.ToString() ?? "");
        var turns = new List<TurnDraft>();
        TurnDraft? turn = null;
        foreach (var m in list)
        {
            if (m.Role == ChatRole.User)
            {
                if (IsHidden(m.Text))
                {
                    continue;
                }
                turn = new TurnDraft(m.Text, m.Contents.OfType<DataContent>().Count());
                turns.Add(turn);
            }
            else if (m.Role == ChatRole.Assistant && turn is not null)
            {
                foreach (var call in m.Contents.OfType<FunctionCallContent>())
                {
                    var args = call.Arguments is null ? "{}" : JsonSerializer.Serialize(call.Arguments);
                    var result = results.GetValueOrDefault(call.CallId ?? "");
                    var status = result is null ? CardStatus.Running
                        : result.StartsWith("ERROR:", StringComparison.Ordinal) ? CardStatus.Failed : CardStatus.Done;
                    turn.Steps.Add(new StepDraft(call.Name, args, result, status));
                }
                if (!string.IsNullOrWhiteSpace(m.Text) && m.Text != "Understood.")
                {
                    turn.Answer = turn.Answer is null ? m.Text : turn.Answer + "\n\n" + m.Text;
                }
            }
        }
        if (live is not null)
        {
            var t = new TurnDraft(live.Request, live.Pictures) { Answer = live.Answer.Length > 0 ? live.Answer : null, Error = live.Error, Live = true };
            t.Steps.AddRange(live.Steps.Select(s => new StepDraft(s.Tool, s.Arguments, s.Result, s.Status)));
            turns.Add(t);
        }
        return Lay(turns);
    }

    /// <summary>Messages the user did not type: pictures handed to the model and the summary of older turns.</summary>
    internal static bool IsHidden(string text) =>
        text.StartsWith("(Picture from", StringComparison.Ordinal) || text.StartsWith("Summary of our earlier conversation", StringComparison.Ordinal);

    private static Board Lay(List<TurnDraft> turns)
    {
        var cards = new List<BoardCard>();
        var links = new List<BoardLink>();
        var row = 0;
        for (var i = 0; i < turns.Count; i++)
        {
            var t = turns[i];
            var requestId = $"t{i}-request";
            cards.Add(new BoardCard(requestId, CardKind.Request, "You", t.Request, CardStatus.Done, 0, row, Pictures: t.Pictures));
            var stepIds = new List<string>();
            for (var s = 0; s < t.Steps.Count; s++)
            {
                var step = t.Steps[s];
                var id = $"t{i}-step{s}";
                cards.Add(new BoardCard(id, CardKind.Step, StepTitle(step.Tool), StepText(step.Arguments), step.Status, 1, row + s, step.Arguments, step.Result));
                links.Add(new BoardLink(requestId, id));
                stepIds.Add(id);
            }
            var end = t.Error is not null ? CardKind.Error : CardKind.Answer;
            var text = t.Error ?? t.Answer;
            if (text is not null || t.Live)
            {
                var answerId = $"t{i}-answer";
                var status = t.Error is not null ? CardStatus.Failed : t.Live ? CardStatus.Running : CardStatus.Done;
                cards.Add(new BoardCard(answerId, end, end == CardKind.Error ? "Stopped" : "Starlight", text ?? "", status, 2, row));
                if (stepIds.Count == 0)
                {
                    links.Add(new BoardLink(requestId, answerId));
                }
                links.AddRange(stepIds.Select(id => new BoardLink(id, answerId)));
            }
            row += Math.Max(1, t.Steps.Count);
        }
        return new Board(cards, links);
    }

    /// <summary>"web_search" becomes "Web search".</summary>
    public static string StepTitle(string tool)
    {
        var words = tool.Replace('_', ' ').Trim();
        return words.Length == 0 ? "Step" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>The first text argument (a query, a path, a name), short, so a card says what the step was about.</summary>
    public static string StepText(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v)
                    {
                        return v.Length <= 80 ? v : v[..80] + "…";
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
        return "";
    }

    private sealed class TurnDraft(string request, int pictures)
    {
        public string Request { get; } = request;
        public int Pictures { get; } = pictures;
        public List<StepDraft> Steps { get; } = [];
        public string? Answer { get; set; }
        public string? Error { get; set; }
        public bool Live { get; set; }
    }

    private sealed record StepDraft(string Tool, string Arguments, string? Result, CardStatus Status);
}

/// <summary>
/// The turn that is running now, built from events, so the window never reads the conversation while the agent writes it.
/// </summary>
public sealed class LiveTurn(string turnId, string request, int pictures = 0)
{
    private readonly List<LiveStep> _steps = [];

    public string TurnId { get; } = turnId;
    public string Request { get; } = request;
    public int Pictures { get; } = pictures;
    public string Answer { get; private set; } = "";
    public string? Error { get; private set; }
    public IReadOnlyList<LiveStep> Steps => _steps;

    public void AddText(string delta) => Answer += delta;

    public void ToolStarted(string tool, string argumentsJson) => _steps.Add(new LiveStep(tool, argumentsJson, null, CardStatus.Running));

    /// <summary>Marks the oldest running step of this tool as finished.</summary>
    public void ToolFinished(string tool, bool ok, string summary)
    {
        var i = _steps.FindIndex(s => s.Tool == tool && s.Status == CardStatus.Running);
        if (i >= 0)
        {
            _steps[i] = _steps[i] with { Result = summary, Status = ok ? CardStatus.Done : CardStatus.Failed };
        }
    }

    public void Fail(string message) => Error = message;
}

public sealed record LiveStep(string Tool, string Arguments, string? Result, CardStatus Status);
