namespace ChatGateway.Webim;

// Webim "Smart bot 2.0" (docs/webim.md). Enabled when BaseUrl and Token are set.
public sealed class WebimOptions
{
    public const string Section = "Webim";

    // Account host: https://storesoftlineru.webim.ru (the bot API lives under /api/bot/v2/).
    public string BaseUrl { get; set; } = "";

    // Bot token from the Webim bot settings: "Authorization: Token {token}".
    public string Token { get; set; } = "";

    // Secret path segment of the webhook URL: Webim calls {gateway}/webim/bot/{secret}. Empty — /webim/bot without a secret.
    public string WebhookSecret { get; set; } = "";

    // Department key (dep_key) to redirect to on handoff; empty or unknown — the general queue.
    public string DepartmentKey { get; set; } = "";

    // true: handoff → redirect_chat, Webim operators take over. false: the chat stays on the bot, our manager answers
    // from the cabinet (replies are relayed), closing the ticket closes the Webim chat.
    public bool RedirectOnHandoff { get; set; } = true;

    // Public gateway address for relative attachment urls (/api/quotes/{id}.pdf): Webim downloads files by url.
    public string PublicBaseUrl { get; set; } = "";

    // First bot message in a new chat (same as the widget greeting); empty — none.
    public string Greeting { get; set; } =
        "Здравствуйте! Помогу подобрать программы и лицензии, отвечу на вопросы и подготовлю коммерческое предложение.";

    // Retries of a Webim call on network errors, 429 and 5xx (attempts in total).
    public int MaxAttempts { get; set; } = 3;

    public int RetryDelayMs { get; set; } = 1000;

    // A relay of a chat stops after this much silence; the next webhook of the chat starts it again.
    public int RelayIdleMinutes { get; set; } = 30;

    public int RelayHeartbeatSeconds { get; set; } = 15;

    public bool Enabled => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Token);
}
