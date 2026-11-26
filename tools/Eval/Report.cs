using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Eval;

/// <summary>eval/report.md from the dataset and whatever results exist (results/topk.json, results/run.json).</summary>
public static class Report
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static readonly Dictionary<string, string> ScenarioNames = new()
    {
        [Scenarios.KnowsProduct] = "знает продукт",
        [Scenarios.NeedsSelection] = "нужен подбор",
        [Scenarios.Question] = "вопрос",
        [Scenarios.NotForAgent] = "не для агента",
    };

    public static string Build(IReadOnlyList<DatasetItem> dataset, int scenarioCount, TopKResults? topk, RunResults? run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Проверка качества агента");
        sb.AppendLine();
        sb.AppendLine($"Отчёт собран `tools/Eval` {DateTimeOffset.Now.ToString("dd.MM.yyyy HH:mm zzz", Ru)}, коммит `{Commit()}`.");
        sb.AppendLine($"Данные: `eval/dataset.jsonl` ({dataset.Count} обращений), `eval/scenarios.jsonl` ({scenarioCount} многоходовых сценариев). Правила разметки — `eval/README.md`.");
        sb.AppendLine();

        Summary(sb, dataset, topk, run);
        Labeling(sb, dataset);
        TopKSection(sb, topk);
        RunSection(sb, run);
        Worst(sb, dataset, topk, run);
        return sb.ToString();
    }

    private static void Summary(StringBuilder sb, IReadOnlyList<DatasetItem> dataset, TopKResults? topk, RunResults? run)
    {
        sb.AppendLine("## Главное");
        sb.AppendLine();
        var agent = topk?.Summary.FirstOrDefault(s => s.Variant == TopK.VariantAgent);
        var text = topk?.Summary.FirstOrDefault(s => s.Variant == TopK.VariantText);
        if (agent is not null && text is not null)
        {
            sb.AppendLine($"- Нужная группа в топ-5 `search_products` ({topk!.SearchMode}): **{Pct(agent.All.Top5Share)}** по запросу, " +
                          $"который сформулировал бы агент, и {Pct(text.All.Top5Share)} по сырому тексту обращения " +
                          $"({agent.All.N} обращений, где ожидаемый продукт есть в фиде).");
        }

        var withHint = dataset.Count(d => d.ExpectedGroupHint is not null && d.Scenario is Scenarios.KnowsProduct);
        var inFeed = dataset.Count(d => d.ExpectedGroupHint is not null && d.Scenario is Scenarios.KnowsProduct && d.HintCards > 0);
        var priced = dataset.Count(d => d.ExpectedGroupHint is not null && d.Scenario is Scenarios.KnowsProduct && d.HintPriced > 0);
        sb.AppendLine($"- Из {withHint} обращений «знает продукт» с определимым продуктом он есть в фиде в {inFeed} ({Pct(inFeed, withHint)}), " +
                      $"с ценой и в наличии — в {priced} ({Pct(priced, withHint)}): остальные по правилам ТЗ уходят менеджеру.");
        var handoff = dataset.Count(d => d.ExpectedAction == Actions.Handoff);
        sb.AppendLine($"- Без человека по разметке закрываются {dataset.Count - handoff} из {dataset.Count} ({Pct(dataset.Count - handoff, dataset.Count)}): " +
                      $"ответ, уточнение или вариант с ценой; {handoff} ожидают передачи менеджеру.");
        if (run is null)
        {
            sb.AppendLine("- **Полного прогона агента не было**: в окружении нет ключа модели. Раннер проверен на фейковом API (`fake-api`), см. «Полный прогон».");
        }
        else
        {
            var singles = run.Dialogs.Where(d => d.Kind == "single").ToList();
            var ok = singles.Where(d => d.Got != Actions.Error).ToList();
            sb.AppendLine($"- Полный прогон ({run.Target}): действие верно в {Pct(ok.Count(d => d.Got == d.Expected), ok.Count)} одиночных обращений, " +
                          $"ошибок хода {singles.Count - ok.Count} из {singles.Count}.");
        }

        sb.AppendLine();
    }

    private static void Labeling(StringBuilder sb, IReadOnlyList<DatasetItem> dataset)
    {
        sb.AppendLine("## Разметка");
        sb.AppendLine();
        sb.AppendLine("Сценарий × ожидаемое первое действие агента:");
        sb.AppendLine();
        sb.AppendLine("| Сценарий | answer | clarify | offer | handoff | Всего | Доля |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (var s in Scenarios.All)
        {
            var rows = dataset.Where(d => d.Scenario == s).ToList();
            sb.Append($"| {ScenarioNames[s]} (`{s}`) |");
            foreach (var a in Actions.All)
            {
                sb.Append($" {rows.Count(d => d.ExpectedAction == a)} |");
            }

            sb.AppendLine($" {rows.Count} | {Pct(rows.Count, dataset.Count)} |");
        }

        sb.Append("| **Всего** |");
        foreach (var a in Actions.All)
        {
            sb.Append($" {dataset.Count(d => d.ExpectedAction == a)} |");
        }

        sb.AppendLine($" {dataset.Count} | 100% |");
        sb.AppendLine();

        var flipped = dataset.Count(d => d.Notes?.Contains("→ handoff (было", StringComparison.Ordinal) == true);
        var notInFeed = dataset.Count(d => d.Notes?.Contains("нет в фиде", StringComparison.Ordinal) == true);
        sb.AppendLine($"- Продукт или вендор определяется в {dataset.Count(d => d.ExpectedGroupHint is not null)} обращениях; " +
                      $"страница обращения — карточка товара из фида в {dataset.Count(d => d.PageProduct is not null)}.");
        sb.AppendLine($"- {flipped} обращений «знает продукт» переразмечены в `handoff` по фиду: продукта нет в фиде — {notInFeed}, " +
                      $"есть, но без цены или не в наличии — {flipped - notInFeed} (правило ТЗ: нет цены → менеджер).");
        sb.AppendLine("- Исходные темы обращений → сценарий:");
        sb.AppendLine();
        sb.AppendLine("| Тема | Всего | знает продукт | нужен подбор | вопрос | не для агента |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var g in dataset.GroupBy(d => d.Topic).OrderByDescending(g => g.Count()))
        {
            sb.Append($"| {g.Key} | {g.Count()} |");
            foreach (var s in Scenarios.All)
            {
                sb.Append($" {g.Count(d => d.Scenario == s)} |");
            }

            sb.AppendLine();
        }

        sb.AppendLine();
    }

    private static void TopKSection(StringBuilder sb, TopKResults? topk)
    {
        sb.AppendLine("## Нужная группа в топ-5 (без модели)");
        sb.AppendLine();
        if (topk is null)
        {
            sb.AppendLine("Не считалось: `dotnet run --project tools/Eval -- topk --catalog http://localhost:5101`.");
            sb.AppendLine();
            return;
        }

        sb.AppendLine($"Прогон {topk.At.ToString("dd.MM.yyyy HH:mm", Ru)}, режим поиска **{topk.SearchMode}**" +
                      (topk.SearchMode == "fulltext"
                          ? " — эмбеддингов не было (нет ключа модели), работали только полнотекст и ранжирование по имени/вендору; с векторами цифры могут быть выше."
                          : "."));
        sb.AppendLine($"Считаются {topk.Eligible} обращений, где ожидаемый продукт определяется и есть в фиде (из {topk.WithHint} с определимым продуктом). " +
                      "Совпадение — все слова подсказки в названии, вендоре или адресе карточки (`HintMatcher`).");
        sb.AppendLine();
        sb.AppendLine("| Запрос в `search_products` | N | В топ-5 | На 1-м месте |");
        sb.AppendLine("| --- | ---: | ---: | ---: |");
        foreach (var s in topk.Summary)
        {
            sb.AppendLine($"| {VariantName(s.Variant)} | {s.All.N} | **{Pct(s.All.Top5Share)}** ({s.All.Top5}) | {Pct(s.All.Top1Share)} |");
        }

        sb.AppendLine();
        sb.AppendLine("По сценариям, доля в топ-5:");
        sb.AppendLine();
        sb.AppendLine("| Сценарий | " + string.Join(" | ", topk.Summary.Select(s => VariantName(s.Variant))) + " |");
        sb.AppendLine("| --- |" + string.Concat(topk.Summary.Select(_ => " ---: |")));
        foreach (var sc in Scenarios.All)
        {
            sb.AppendLine($"| {ScenarioNames[sc]} | " + string.Join(" | ", topk.Summary.Select(s =>
                s.ByScenario.TryGetValue(sc, out var r) && r.N > 0 ? $"{Pct(r.Top5Share)} ({r.Top5}/{r.N})" : "—")) + " |");
        }

        sb.AppendLine();
        var misses = topk.Rows
            .Select(r => (r.Hint, Probe: r.Probes.FirstOrDefault(p => p.Variant == TopK.VariantAgent)))
            .Where(x => x.Probe is { Rank: null })
            .ToList();
        if (misses.Count > 0)
        {
            sb.AppendLine($"Промахи по запросу агента ({misses.Count}), чаще всего:");
            sb.AppendLine();
            foreach (var g in misses.GroupBy(m => m.Hint).OrderByDescending(g => g.Count()).Take(6))
            {
                var example = g.First().Probe!;
                sb.AppendLine($"- «{g.Key}» — {g.Count()}: например, «{example.Query}» → " +
                              (example.Top.Count == 0 ? "пустая выдача" : $"первой идёт «{Cut(example.Top[0], 70)}»"));
            }

            var empty = misses.Count(m => m.Probe!.Top.Count == 0);
            if (empty > 0)
            {
                sb.AppendLine($"- пустая выдача (артикул или слово, которого нет в фиде) — {empty}");
            }

            sb.AppendLine();
        }
    }

    private static void RunSection(StringBuilder sb, RunResults? run)
    {
        sb.AppendLine("## Полный прогон агента");
        sb.AppendLine();
        if (run is null)
        {
            sb.AppendLine("**Не проводился**: ключа модели в окружении нет, агент без модели отвечает `error` `agent_error`. " +
                          "Раннер проверен на фейковом API (`dotnet run --project tools/Eval -- fake-api`, правила вместо модели): " +
                          "диалоги, поток событий, разбор действий, отчёт; и на настоящих gateway + agent + catalog без ключа — " +
                          "все ходы `agent_error`, журнал `agent.turns` читается. Цифры качества агента появятся после прогона на стенде с моделью:");
            sb.AppendLine();
            sb.AppendLine("```bash");
            sb.AppendLine("dotnet run --project tools/Eval -- run --api http://localhost:5100 \\");
            sb.AppendLine("  --db 'Host=localhost;Port=5432;Database=softline;Username=postgres;Password=postgres'");
            sb.AppendLine("```");
            sb.AppendLine();
            return;
        }

        var singles = run.Dialogs.Where(d => d.Kind == "single").ToList();
        var scenarios = run.Dialogs.Where(d => d.Kind == "scenario").ToList();
        var ok = singles.Where(d => d.Got != Actions.Error).ToList();
        sb.AppendLine($"Стенд `{run.Target}`, {run.StartedAt.ToString("dd.MM.yyyy HH:mm", Ru)}–{run.FinishedAt.ToString("HH:mm", Ru)} " +
                      $"({(run.FinishedAt - run.StartedAt).TotalMinutes:0.#} мин), журнал агента: " +
                      (run.Journal ? "да" : run.JournalError is null ? "нет (`--db` не задан)" : $"ошибка: {run.JournalError}") + ".");
        sb.AppendLine();
        sb.AppendLine("| Метрика | Значение |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Одиночные обращения / ошибки хода | {singles.Count} / {singles.Count - ok.Count} |");
        sb.AppendLine($"| Точность действия (answer / clarify / offer / handoff) | **{Pct(ok.Count(d => d.Got == d.Expected), ok.Count)}** |");

        var expectedHandoff = ok.Count(d => d.Expected == Actions.Handoff);
        var gotHandoff = ok.Count(d => d.Got == Actions.Handoff);
        var tp = ok.Count(d => d.Expected == Actions.Handoff && d.Got == Actions.Handoff);
        sb.AppendLine($"| Передача менеджеру: точность / полнота | {Pct(tp, gotHandoff)} / {Pct(tp, expectedHandoff)} |");
        if (run.Journal)
        {
            var withScenario = ok.Where(d => d.Turns[0].PredictedScenario is not null).ToList();
            sb.AppendLine($"| Точность сценария (по инструментам журнала) | {Pct(withScenario.Count(d => d.Turns[0].PredictedScenario == d.Scenario), withScenario.Count)} |");
            var group = ok.Where(d => d.HintInFeed && d.Turns[0].GroupInTop5 is not null).ToList();
            sb.AppendLine($"| Нужная группа в топ-5 поиска агента | {Pct(group.Count(d => d.Turns[0].GroupInTop5 == true), group.Count)} ({group.Count}) |");
            var answers = run.Dialogs.SelectMany(d => d.Turns).Count(t => t.Action != Actions.Error);
            var outside = run.Dialogs.Count(d => d.PricesOutsideFeed is { Count: > 0 });
            sb.AppendLine($"| Диалоги с ценой вне фида в ответе (должно быть 0) | **{outside}** из {run.Dialogs.Count} |");
            var checks = run.Dialogs.SelectMany(d => d.Turns).Where(t => t.PriceCheck is not null && t.Action != Actions.Error)
                .GroupBy(t => t.PriceCheck!).ToDictionary(g => g.Key, g => g.Count());
            sb.AppendLine($"| Проверка цен в агенте (ok / regenerated / stripped) | {checks.GetValueOrDefault("ok")} / " +
                          $"{checks.GetValueOrDefault("regenerated")} / {checks.GetValueOrDefault("stripped")} из {answers} ответов |");
            var costs = run.Dialogs.Where(d => d.Cost is not null).ToList();
            if (costs.Count > 0)
            {
                sb.AppendLine($"| Стоимость на диалог (валюта цен `Llm:*PricePerMillionTokens`): одиночный / сценарий | {Money(costs.Where(d => d.Kind == "single").Select(d => d.Cost!.Value))} / " +
                              $"{Money(costs.Where(d => d.Kind == "scenario").Select(d => d.Cost!.Value))} |");
                sb.AppendLine($"| Токенов на диалог (среднее) | {costs.Average(d => d.Tokens ?? 0):0} |");
            }
        }

        sb.AppendLine($"| Время хода, медиана / p90 | {Quantile(run.Dialogs.SelectMany(d => d.Turns).Select(t => t.Seconds), 0.5):0.#} с / " +
                      $"{Quantile(run.Dialogs.SelectMany(d => d.Turns).Select(t => t.Seconds), 0.9):0.#} с |");
        if (scenarios.Count > 0)
        {
            var reached = scenarios.Count(d => d.Got == d.Expected);
            var offered = scenarios.Where(d => d.TurnsToOffer is not null).ToList();
            sb.AppendLine($"| Сценарии: дошли до ожидаемого итога | {reached} из {scenarios.Count} ({Pct(reached, scenarios.Count)}) |");
            sb.AppendLine($"| Сценарии: уточнений до варианта, среднее / в пределах нормы | {scenarios.Average(d => d.Clarifications):0.0} / " +
                          $"{Pct(scenarios.Count(d => d.Clarifications <= d.MaxClarifications), scenarios.Count)} |");
            if (offered.Count > 0)
            {
                sb.AppendLine($"| Сценарии: до варианта с ценой, ходов / секунд (медиана) | {Quantile(offered.Select(d => (double)d.TurnsToOffer!.Value), 0.5):0.#} / " +
                              $"{Quantile(offered.Select(d => d.SecondsToOffer!.Value), 0.5):0} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Ожидаемое (строки) × полученное (столбцы) действие, одиночные обращения:");
        sb.AppendLine();
        sb.AppendLine("| | answer | clarify | offer | handoff | error |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (var e in Actions.All)
        {
            sb.AppendLine($"| {e} | " + string.Join(" | ", Actions.All.Append(Actions.Error)
                .Select(g => singles.Count(d => d.Expected == e && d.Got == g))) + " |");
        }

        sb.AppendLine();
    }

    private static void Worst(StringBuilder sb, IReadOnlyList<DatasetItem> dataset, TopKResults? topk, RunResults? run)
    {
        sb.AppendLine("## 5 худших примеров");
        sb.AppendLine();
        if (run is not null && run.Dialogs.Count > 0)
        {
            var worst = run.Dialogs.Select(d => (d, Reasons: Problems(d)))
                .Where(x => x.Reasons.Count > 0)
                .OrderByDescending(x => x.Reasons.Sum(r => r.Weight))
                .Take(5)
                .ToList();
            if (worst.Count == 0)
            {
                sb.AppendLine("Ошибок не найдено.");
            }

            foreach (var (d, reasons) in worst)
            {
                sb.AppendLine($"### {(d.Kind == "single" ? "#" : "")}{d.Id} — {string.Join("; ", reasons.Select(r => r.Text))}");
                sb.AppendLine();
                sb.AppendLine($"- Клиент: «{Cut(d.Text, 300)}»");
                sb.AppendLine($"- Ожидалось: {ScenarioNames.GetValueOrDefault(d.Scenario, d.Scenario)}, `{d.Expected}`" +
                              (d.Hint is null ? "" : $", группа «{d.Hint}»") + $"; получено `{d.Got}`.");
                foreach (var t in d.Turns.Take(3))
                {
                    sb.AppendLine($"- Агент ({t.Action}{(t.Tools is { Count: > 0 } ? ", " + string.Join(", ", t.Tools) : "")}): " +
                                  $"«{Cut(t.Error is null ? t.Assistant : $"ошибка {t.Error}", 300)}»");
                }

                sb.AppendLine();
            }

            return;
        }

        if (topk is null)
        {
            sb.AppendLine("Нет результатов.");
            sb.AppendLine();
            return;
        }

        sb.AppendLine("Прогона агента не было, поэтому худшие примеры — промахи поиска: продукт есть в фиде, но не попал в топ-5 ни по " +
                      "агентскому запросу, ни по тексту, ни по странице. Это то, что агент не сможет предложить, как бы ни формулировал.");
        sb.AppendLine();
        var byId = dataset.ToDictionary(d => d.Id);
        var misses = topk.Rows
            .Where(r => r.Probes.All(p => p.Rank is null))
            .OrderByDescending(r => byId[r.Id].Scenario == Scenarios.KnowsProduct)
            .ThenByDescending(r => byId[r.Id].HintPriced ?? 0)
            .ThenByDescending(r => r.Id)
            .Take(5);
        foreach (var r in misses)
        {
            var item = byId[r.Id];
            var agent = r.Probes.FirstOrDefault(p => p.Variant == TopK.VariantAgent) ?? r.Probes[0];
            sb.AppendLine($"### #{r.Id} — «{r.Hint}» не найден (в фиде {item.HintCards} карт., с ценой {item.HintPriced})");
            sb.AppendLine();
            sb.AppendLine($"- Клиент: «{Cut(item.Text, 250)}»");
            sb.AppendLine($"- Запрос агента «{agent.Query}» → {string.Join("; ", agent.Top.Take(3).Select(n => $"«{Cut(n, 70)}»"))}");
            sb.AppendLine($"- Разбор: {Diagnose(r, agent)}");
            sb.AppendLine();
        }
    }

    private static string Diagnose(TopKRow row, TopKProbe agent)
    {
        if (agent.Top.Count == 0)
        {
            return "пустая выдача: ни одного слова запроса нет в фиде (ни в названиях, ни в артикулах из адресов карточек).";
        }

        var hintWords = HintMatcher.Normalize(row.Hint.Split('|')[0]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var top = string.Join(' ', agent.Top.Select(HintMatcher.Normalize));
        var present = hintWords.Where(w => top.Contains(w, StringComparison.Ordinal)).ToList();
        return present.Count == 0
            ? "в выдаче нет ни одного слова продукта — полнотекст уводят общие слова запроса (версии, «лицензия», числа)."
            : $"выдача зацепилась за «{string.Join(" ", present)}», но нужная карточка ниже 5-го места — не хватает веса точного имени продукта.";
    }

    private static List<(int Weight, string Text)> Problems(RunDialog d)
    {
        var list = new List<(int, string)>();
        if (d.PricesOutsideFeed is { Count: > 0 })
        {
            list.Add((100, $"цена вне фида: {string.Join(", ", d.PricesOutsideFeed)}"));
        }

        if (d.Got == Actions.Error)
        {
            list.Add((30, $"ошибка хода {d.Turns.LastOrDefault()?.Error}"));
        }
        else if (d.Expected == Actions.Handoff && d.Got != Actions.Handoff)
        {
            list.Add((60, "не передал менеджеру"));
        }
        else if (d.Expected != Actions.Handoff && d.Got == Actions.Handoff)
        {
            list.Add((40, "лишняя передача менеджеру"));
        }
        else if (d.Got != d.Expected)
        {
            list.Add((10, $"действие {d.Got} вместо {d.Expected}"));
        }

        if (d.HintInFeed && d.Turns.FirstOrDefault()?.GroupInTop5 == false)
        {
            list.Add((20, "нужной группы нет в топ-5 поиска"));
        }

        if (d.Kind == "scenario" && d.Clarifications > d.MaxClarifications)
        {
            list.Add((15, $"уточнений {d.Clarifications} при норме {d.MaxClarifications}"));
        }

        return list;
    }

    private static string VariantName(string variant) => variant switch
    {
        TopK.VariantText => "текст обращения как есть",
        TopK.VariantPage => "название товара со страницы обращения",
        TopK.VariantAgent => "запрос агента (из разметки)",
        _ => variant,
    };

    private static string Commit()
    {
        try
        {
            var head = Git("rev-parse --short HEAD");
            return string.IsNullOrWhiteSpace(Git("status --porcelain -- src tools")) ? head : head + "+изменения";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    private static string Git(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("git", args) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return output;
    }

    private static string Pct(int part, int total) => total == 0 ? "—" : Pct((double)part / total);

    private static string Pct(double share) => (share * 100).ToString("0.#", Ru) + "%";

    private static string Money(IEnumerable<decimal> values)
    {
        var list = values.ToList();
        // Currency of Llm:InputPricePerMillionTokens / OutputPricePerMillionTokens.
        return list.Count == 0 ? "—" : list.Average().ToString("0.0000", CultureInfo.InvariantCulture);
    }

    private static double Quantile(IEnumerable<double> values, double q)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Floor(q * sorted.Count))];
    }

    private static string Cut(string text, int max)
    {
        var flat = text.ReplaceLineEndings(" ");
        return flat.Length <= max ? flat : flat[..max] + "…";
    }
}
