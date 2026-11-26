using Agent.Data;
using Microsoft.EntityFrameworkCore;

namespace Agent.Dialog;

/// <summary>Ticket numbers for handoffs: H-0001, H-0002, … from the Postgres sequence agent.ticket_number_seq.</summary>
public sealed class TicketNumbers(IServiceScopeFactory scopes)
{
    private const string NextSql =
        $"SELECT nextval('{AgentDbContext.Schema}.{AgentDbContext.TicketNumberSequence}') AS \"Value\"";

    public async Task<string> NextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AgentDbContext>();
        var next = await db.Database.SqlQueryRaw<long>(NextSql).ToListAsync(ct);
        return Format(next[0]);
    }

    public static string Format(long number) => "H-" + number.ToString("D4");
}

/// <summary>Why a dialog goes to a manager. Unknown and legacy names are mapped onto this list.</summary>
public static class HandoffReasons
{
    public const string NoPrice = "no_price";
    public const string PublicProcurement = "public_procurement";
    public const string SpecialTerms = "special_terms";
    public const string Complaint = "complaint";
    public const string HumanRequested = "human_requested";
    public const string NotFound = "not_found";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All =
        [NoPrice, PublicProcurement, SpecialTerms, Complaint, HumanRequested, NotFound, Other];

    public static string Normalize(string? reason) => reason?.Trim().ToLowerInvariant() switch
    {
        null or "" => Other,
        var r when All.Contains(r) => r,
        "gov_procurement" or "tender" => PublicProcurement,
        "user_request" or "human" or "manager" => HumanRequested,
        "out_of_scope" => NotFound,
        _ => Other,
    };
}
