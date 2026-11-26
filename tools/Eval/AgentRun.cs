using System.Text.Json;

namespace Eval;

/// <summary>
/// Full run through the public chat API: every labeled chat as a single message, every synthetic scenario turn by turn.
/// After the run the agent journal (if --db is given) adds tool calls, price check and cost to each turn.
/// </summary>
public sealed class AgentRun(HttpClient api, Journal? journal, TimeSpan turnTimeout, TextWriter log)
{
    public async Task<RunResults> RunAsync(IReadOnlyList<DatasetItem> singles, IReadOnlyList<ScenarioItem> scenarios,
        int concurrency, string target, CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        var jobs = singles.Select(s => new Job("single", s.Id.ToString(), s.Scenario, s.ExpectedAction, s.ExpectedGroupHint,
                s.HintCards > 0, [s.Text], 0, s.Text))
            .Concat(scenarios.Select(s => new Job("scenario", s.Id, s.Scenario, s.ExpectedFinalAction, s.ExpectedGroupHint,
                s.ExpectedGroupHint is not null, s.Turns, s.MaxClarifications, string.Join(" / ", s.Turns))))
            .ToList();

        var traces = new (Job Job, string ConversationId, List<TurnTrace> Turns)[jobs.Count];
        var done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Count),
            new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct }, async (i, token) =>
            {
                var job = jobs[i];
                var turns = new List<TurnTrace>();
                string conversationId;
                await using (var conversation = await ChatConversation.StartAsync(api, token))
                {
                    conversationId = conversation.Id;
                    foreach (var text in job.Messages)
                    {
                        var trace = await conversation.SendAsync(text, turnTimeout, token);
                        turns.Add(trace);
                        if (trace.HandedOff || trace.Final?.Type == "error")
                        {
                            break; // the dialog is with a manager now, or the stand is broken: scripted replies make no sense
                        }
                    }
                }

                traces[i] = (job, conversationId, turns);
                var n = Interlocked.Increment(ref done);
                if (n % 10 == 0 || n == jobs.Count)
                {
                    log.WriteLine($"run: {n}/{jobs.Count}");
                }
            });

        var journalTurns = new Dictionary<Guid, JournalTurn>();
        string? journalError = null;
        if (journal is not null)
        {
            try
            {
                journalTurns = await journal.LoadAsync(traces.Select(t => Guid.Parse(t.ConversationId)).ToList(), ct);
            }
            catch (Exception ex)
            {
                journalError = ex.Message;
                log.WriteLine($"journal unavailable: {ex.Message}");
            }
        }

        var dialogs = traces.Select(t => Build(t.Job, t.ConversationId, t.Turns, journal is null || journalError is not null ? null : journalTurns))
            .ToList();
        return new RunResults(started, DateTimeOffset.Now, target, journal is not null && journalError is null, journalError, dialogs);
    }

    private static RunDialog Build(Job job, string conversationId, IReadOnlyList<TurnTrace> turns, Dictionary<Guid, JournalTurn>? journal)
    {
        var rows = new List<RunTurn>();
        var journalOfDialog = new List<JournalTurn>();
        foreach (var t in turns)
        {
            JournalTurn? j = null;
            if (journal is not null && Guid.TryParse(t.TurnId, out var turnId) && journal.TryGetValue(turnId, out var found))
            {
                j = found;
                journalOfDialog.Add(found);
            }

            var action = Classifier.Action(t, j);
            rows.Add(new RunTurn(t.UserText, t.AssistantText, action, t.ErrorCode, Math.Round(t.Elapsed.TotalSeconds, 1),
                Classifier.Scenario(action, j), Classifier.GroupInTop5(job.Hint, j), j?.PriceCheck, j?.Cost, j?.TotalTokens,
                j?.ToolCalls.Select(c => c.Tool).ToList()));
        }

        var outside = journal is null ? null : Classifier.PricesOutsideFeed(turns, journalOfDialog);
        return new RunDialog(job.Kind, job.Id, conversationId, job.Scenario, job.Expected, job.Hint, job.HintInFeed,
            job.MaxClarifications, job.Text, rows, outside,
            journalOfDialog.Count == 0 ? null : journalOfDialog.Sum(j => j.Cost ?? 0),
            journalOfDialog.Count == 0 ? null : journalOfDialog.Sum(j => j.TotalTokens));
    }

    private sealed record Job(string Kind, string Id, string Scenario, string Expected, string? Hint, bool HintInFeed,
        IReadOnlyList<string> Messages, int MaxClarifications, string Text);
}

public sealed record RunTurn(
    string User,
    string Assistant,
    string Action,
    string? Error,
    double Seconds,
    string? PredictedScenario,
    bool? GroupInTop5,
    string? PriceCheck,
    decimal? Cost,
    long? Tokens,
    IReadOnlyList<string>? Tools);

public sealed record RunDialog(
    string Kind,
    string Id,
    string ConversationId,
    string Scenario,
    string Expected,
    string? Hint,
    bool HintInFeed,
    int MaxClarifications,
    string Text,
    IReadOnlyList<RunTurn> Turns,
    IReadOnlyList<string>? PricesOutsideFeed,
    decimal? Cost,
    long? Tokens)
{
    /// <summary>Single chat: the action of the only turn. Scenario: offer/handoff if reached in any turn, else the last action.</summary>
    public string Got =>
        Turns.Count == 0 ? Actions.Error
        : Kind == "single" ? Turns[0].Action
        : Turns.Any(t => t.Action == Expected) ? Expected
        : Turns[^1].Action;

    public int Clarifications => Turns.TakeWhile(t => t.Action != Actions.Offer).Count(t => t.Action == Actions.Clarify);

    public int? TurnsToOffer
    {
        get
        {
            for (var i = 0; i < Turns.Count; i++)
            {
                if (Turns[i].Action == Actions.Offer)
                {
                    return i + 1;
                }
            }

            return null;
        }
    }

    public double? SecondsToOffer => TurnsToOffer is { } n ? Turns.Take(n).Sum(t => t.Seconds) : null;
}

public sealed record RunResults(
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    string Target,
    bool Journal,
    string? JournalError,
    IReadOnlyList<RunDialog> Dialogs)
{
    public static RunResults? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<RunResults>(File.ReadAllText(path)) : null;
}
