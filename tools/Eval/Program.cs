using System.Text.Json;
using Eval;

// Quality benchmark (T-505), see eval/README.md.
//   topk     --catalog http://localhost:5101                    «группа в топ-5» without a model
//   run      --api http://localhost:5100 [--db <connstr>]      full run via the public chat API
//   report                                                     rebuild eval/report.md from eval/results/*.json
//   fake-api [--url http://localhost:5199]                     rule-based chat API to check the runner without a key
var command = args.FirstOrDefault() ?? "help";
var options = ParseOptions(args.Skip(1).ToArray());
string Opt(string name, string fallback) => options.TryGetValue(name, out var v) ? v : fallback;

var root = FindRepoRoot();
var dir = Path.GetFullPath(Opt("out", Path.Combine(root, "eval")));
var datasetPath = Opt("dataset", Path.Combine(root, "eval", "dataset.jsonl"));
var scenariosPath = Opt("scenarios", Path.Combine(root, "eval", "scenarios.jsonl"));
var resultsDir = Path.Combine(dir, "results");
var topkPath = Path.Combine(resultsDir, "topk.json");
var runPath = Path.Combine(resultsDir, "run.json");
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

switch (command)
{
    case "topk":
    {
        var dataset = Jsonl.Read<DatasetItem>(datasetPath);
        using var http = new HttpClient { BaseAddress = new Uri(Opt("catalog", "http://localhost:5101")), Timeout = TimeSpan.FromSeconds(60) };
        var results = await new TopK(http, Console.Out).RunAsync(dataset, int.Parse(Opt("concurrency", "8")), cts.Token);
        Save(topkPath, results);
        foreach (var s in results.Summary)
        {
            Console.WriteLine($"{s.Variant,-6} top5 {s.All.Top5}/{s.All.N} = {s.All.Top5Share:P1}, top1 {s.All.Top1Share:P1}");
        }

        WriteReport(dataset);
        break;
    }

    case "run":
    {
        var dataset = Jsonl.Read<DatasetItem>(datasetPath);
        var scenarios = File.Exists(scenariosPath) ? Jsonl.Read<ScenarioItem>(scenariosPath) : [];
        var only = Opt("only", "all");
        IReadOnlyList<DatasetItem> singles = only == "scenarios" ? [] : Sample(dataset, options);
        IReadOnlyList<ScenarioItem> multi = only == "singles" ? [] : scenarios;
        var api = Opt("api", "http://localhost:5100");
        using var http = new HttpClient { BaseAddress = new Uri(api), Timeout = Timeout.InfiniteTimeSpan };
        var journal = options.TryGetValue("db", out var db) ? new Journal(db) : null;
        var turnTimeout = TimeSpan.FromSeconds(int.Parse(Opt("turn-timeout", "200")));
        Console.WriteLine($"run: {singles.Count} chats + {multi.Count} scenarios via {api}, journal: {(journal is null ? "no" : "yes")}");
        var results = await new AgentRun(http, journal, turnTimeout, Console.Out)
            .RunAsync(singles, multi, int.Parse(Opt("concurrency", "6")), api, cts.Token);
        Save(runPath, results);
        WriteReport(dataset);
        break;
    }

    case "report":
        WriteReport(Jsonl.Read<DatasetItem>(datasetPath));
        break;

    case "fake-api":
    {
        var url = Opt("url", "http://localhost:5199");
        Console.WriteLine($"fake chat API on {url} (rules, no model). Ctrl+C to stop.");
        await FakeApi.RunAsync(url, cts.Token);
        break;
    }

    default:
        Console.WriteLine("""
            usage: dotnet run --project tools/Eval -- <command> [options]
              topk      --catalog http://localhost:5101 [--concurrency 8]
              run       --api http://localhost:5100 [--db <connstr>] [--limit N] [--only singles|scenarios]
                        [--concurrency 6] [--turn-timeout 200]
              report
              fake-api  [--url http://localhost:5199]
            common: [--dataset eval/dataset.jsonl] [--scenarios eval/scenarios.jsonl] [--out eval]
            """);
        break;
}

return;

void WriteReport(IReadOnlyList<DatasetItem> dataset)
{
    var scenarioCount = File.Exists(scenariosPath) ? Jsonl.Read<ScenarioItem>(scenariosPath).Count : 0;
    var report = Report.Build(dataset, scenarioCount, TopKResults.Load(topkPath), RunResults.Load(runPath));
    var path = Path.Combine(dir, "report.md");
    File.WriteAllText(path, report);
    Console.WriteLine($"report: {path}");
}

void Save<T>(string path, T value)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, JsonSerializer.Serialize(value, Jsonl.Options));
    Console.WriteLine($"results: {path}");
}

// --limit N takes every k-th chat so the sample keeps the topic mix.
static IReadOnlyList<DatasetItem> Sample(IReadOnlyList<DatasetItem> all, IReadOnlyDictionary<string, string> options)
{
    if (!options.TryGetValue("limit", out var raw) || !int.TryParse(raw, out var limit) || limit >= all.Count)
    {
        return all;
    }

    var step = (double)all.Count / limit;
    return Enumerable.Range(0, limit).Select(i => all[(int)(i * step)]).ToList();
}

static Dictionary<string, string> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string>();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--", StringComparison.Ordinal))
        {
            var name = args[i][2..];
            result[name] = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
        }
    }

    return result;
}

static string FindRepoRoot()
{
    var d = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (d is not null && !File.Exists(Path.Combine(d.FullName, "AiKustnitsa.slnx")))
    {
        d = d.Parent;
    }

    return d?.FullName ?? Directory.GetCurrentDirectory();
}
