using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Llm;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Knowledge.Learning;

public enum Sentiment
{
    Unknown,
    Positive,
    Neutral,
    Negative,
}

public sealed record QaPair(string Question, string Answer);

public sealed record Extraction(Sentiment Sentiment, IReadOnlyList<QaPair> Items);

public enum VerdictKind
{
    New,
    Duplicate,
    Contradiction,
}

/// <summary>A fragment of the base a new article is compared with (1-based <see cref="Number"/> in the judge prompt).</summary>
public sealed record SimilarFragment(int Number, string Url, string Title, string Text, long? ArticleId);

/// <summary>Judge's answer: <see cref="Fragment"/> is the fragment it refers to; merged text only for a duplicate.</summary>
public sealed record Verdict(VerdictKind Kind, SimilarFragment? Fragment, QaPair? Merged, string Reason);

/// <summary>
/// The two model calls of the learner: <see cref="ExtractAsync"/> (tone of the client + generalised question/answer pairs)
/// and <see cref="JudgeAsync"/> (new / duplicate / contradiction against similar fragments). Answers are JSON in text,
/// parsed leniently (code fences, text around the object). Each system prompt starts with a marker line
/// (<c>[kb-learn:extract]</c> / <c>[kb-learn:judge]</c>) — fake models in tests route by it.
/// </summary>
public sealed partial class LearningModel(IServiceProvider services, IOptions<LlmOptions> llm, IOptions<LearningOptions> options)
{
    public const string ExtractMarker = "[kb-learn:extract]";
    public const string JudgeMarker = "[kb-learn:judge]";

    private const int MaxLineChars = 2_000;
    private const int MaxFragmentChars = 1_500;

    /// <summary>The chat model is configured (Llm:BaseUrl and Llm:ChatModel).</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(llm.Value.BaseUrl) && !string.IsNullOrWhiteSpace(llm.Value.ChatModel);

    public const string ExtractPrompt = ExtractMarker + """

        Ты пополняешь базу знаний интернет-магазина Softline Store (store.softline.ru) из завершённых диалогов поддержки.
        На входе — диалог. Реплики с пометкой [ИСТОЧНИК] — ответы менеджера или ответы ассистента, подтверждённые базой
        знаний: знания можно брать только из них. Остальные реплики — контекст.

        1. sentiment — настроение клиента к концу диалога: positive (благодарит, согласен, вопрос решён),
           negative (жалоба, недовольство, грубость), neutral (ни то, ни другое).
        2. items — от 0 до 3 пар «вопрос — ответ» с общими сведениями, полезными любому клиенту: условия покупки,
           оплата, документы, доставка, активация, лицензирование, поддержка, порядок работы магазина.

        Правила для items:
        - вопрос — так, как его задал бы любой клиент, без привязки к этому клиенту и его заказу;
        - ответ — 1–4 предложения, только то, что сказано в репликах [ИСТОЧНИК], ничего не добавляй от себя;
        - НЕ включай персональные данные (имена, организации, ИНН, телефоны, email), цены, суммы, скидки, конкретные
          сроки и даты, номера заказов, КП и обращений — это живые данные, их берут из каталога и у менеджера;
        - ответ, который имеет смысл только для этого клиента (его персональная скидка, статус его заказа, цена его
          позиции), не включай вовсе;
        - нет общих знаний — items пустой.

        Ответь только JSON без пояснений:
        {"sentiment":"positive|neutral|negative","items":[{"question":"...","answer":"..."}]}
        """;

    public const string JudgePrompt = JudgeMarker + """

        Ты следишь за качеством базы знаний интернет-магазина Softline Store. Сравни новую статью (вопрос и ответ)
        с найденными фрагментами базы и выбери одно:
        - duplicate — какой-то фрагмент отвечает на тот же вопрос и по смыслу то же самое. Если это фрагмент типа «авто»,
          дай объединённую статью merged_question / merged_answer (1–4 предложения, без цен, скидок, сроков,
          персональных данных и номеров);
        - contradiction — фрагмент про то же самое, но утверждает противоположное или несовместимое с новой статьёй;
        - new — фрагменты о другом или пересекаются частично: статья добавляет новое знание.

        Ответь только JSON без пояснений:
        {"verdict":"new|duplicate|contradiction","fragment":<номер фрагмента, 0 для new>,"merged_question":"...","merged_answer":"...","reason":"кратко"}
        """;

    public async Task<Extraction> ExtractAsync(ResolvedDialog dialog, CancellationToken ct)
    {
        var json = await CompleteAsync(ExtractPrompt, Transcript(dialog), ct);
        var sentiment = Sentiment.Unknown;
        var items = new List<QaPair>();
        if (json is { } root)
        {
            sentiment = (Str(root, "sentiment") ?? "").Trim().ToLowerInvariant() switch
            {
                "positive" => Sentiment.Positive,
                "negative" => Sentiment.Negative,
                "neutral" => Sentiment.Neutral,
                _ => Sentiment.Unknown,
            };
            if (root.TryGetProperty("items", out var array) && array.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in array.EnumerateArray())
                {
                    if (Str(item, "question")?.Trim() is { Length: > 0 } q && Str(item, "answer")?.Trim() is { Length: > 0 } a)
                    {
                        items.Add(new QaPair(q, a));
                    }
                }
            }
        }

        return new Extraction(sentiment, items.Take(Math.Max(1, options.Value.MaxItemsPerDialog)).ToList());
    }

    public async Task<Verdict> JudgeAsync(QaPair article, IReadOnlyList<SimilarFragment> fragments, CancellationToken ct)
    {
        if (fragments.Count == 0)
        {
            return new Verdict(VerdictKind.New, null, null, "похожих фрагментов нет");
        }

        var input = new StringBuilder()
            .AppendLine("Новая статья:")
            .AppendLine($"Вопрос: {article.Question}")
            .AppendLine($"Ответ: {article.Answer}")
            .AppendLine()
            .AppendLine("Фрагменты базы:");
        foreach (var f in fragments)
        {
            input.AppendLine()
                .AppendLine($"[{f.Number}] ({(f.ArticleId is null ? "сайт" : "авто")}) {f.Title}")
                .AppendLine(Cut(f.Text, MaxFragmentChars));
        }

        var json = await CompleteAsync(JudgePrompt, input.ToString(), ct);
        if (json is not { } root)
        {
            // Unparsable judge: do not write blindly.
            throw new InvalidDataException("The judge answered not in JSON");
        }

        var kind = (Str(root, "verdict") ?? "").Trim().ToLowerInvariant() switch
        {
            "duplicate" => VerdictKind.Duplicate,
            "contradiction" => VerdictKind.Contradiction,
            "new" => VerdictKind.New,
            var other => throw new InvalidDataException($"Unknown verdict '{other}'"),
        };
        var number = root.TryGetProperty("fragment", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var i) ? i
            : int.TryParse(Str(root, "fragment"), out var parsed) ? parsed : 0;
        var fragment = fragments.FirstOrDefault(f => f.Number == number);
        if (kind != VerdictKind.New && fragment is null)
        {
            // "duplicate"/"contradiction" without a valid fragment: take the closest one (search order).
            fragment = fragments[0];
        }

        QaPair? merged = Str(root, "merged_question")?.Trim() is { Length: > 0 } mq && Str(root, "merged_answer")?.Trim() is { Length: > 0 } ma
            ? new QaPair(mq, ma)
            : null;
        return new Verdict(kind, fragment, kind == VerdictKind.Duplicate ? merged : null, Str(root, "reason") ?? "");
    }

    internal static string Transcript(ResolvedDialog dialog)
    {
        var sb = new StringBuilder();
        sb.AppendLine(dialog.Kind == ResolvedDialog.TicketKind
            ? "Обращение, закрытое менеджером. Диалог:"
            : dialog.QuoteCreated ? "Диалог с ассистентом, сформировано КП. Диалог:" : "Диалог с ассистентом:");
        foreach (var line in dialog.Lines)
        {
            var text = line.Speaker == Speaker.Agent && !line.IsSource
                ? "(ответ по данным каталога — не источник)"
                : Cut(line.Text, MaxLineChars);
            var who = line.Speaker switch
            {
                Speaker.Client => "Клиент",
                Speaker.Manager => "Менеджер",
                _ => "Ассистент",
            };
            sb.Append(who).Append(line.IsSource ? " [ИСТОЧНИК]" : "").Append(": ").AppendLine(text);
        }

        return sb.ToString();
    }

    private async Task<JsonElement?> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var chat = services.GetRequiredService<IChatClient>();
        var response = await chat.GetResponseAsync(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, user)],
            new ChatOptions { Temperature = 0, MaxOutputTokens = 1_000 },
            ct);
        return ParseJson(response.Text);
    }

    internal static JsonElement? ParseJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null
            : null;

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    // ---- Rules: used where the model is silent (unknown tone) and as a hard filter of rudeness. ----

    /// <summary>The client's message is an explicit thanks / agreement.</summary>
    public static bool LooksPositive(string text) => Positive().IsMatch(text);

    /// <summary>A complaint or rudeness: such dialogs are never learned from.</summary>
    public static bool LooksNegative(string text) => Negative().IsMatch(text);

    [GeneratedRegex(
        @"спасиб|благодар|отлично|супер|прекрасно|подходит|договорились|\bпонятно|\bясно|оформляйте|согласн|то,? что нужно|помогли",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Positive();

    [GeneratedRegex(
        @"жалоб|безобраз|ужасн|отвратит|возмут|обман|мошенн|хамств|позор|верните деньги|идиот|дебил|тупые|бесполезн|достали|бред",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Negative();
}
