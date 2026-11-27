using ChatGateway.AgentApi;
using ChatGateway.Data;
using ChatGateway.Manager;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatGateway.Conversations;

// Runs one dialog turn: calls the agent and turns its NDJSON stream into conversation events.
// Every turn ends with exactly one final event for the client: assistant "message" or "error".
public sealed class TurnRunner(
    GatewayDbContext db,
    EventStore events,
    AgentClient agent,
    AgentTurnSlots slots,
    IOptions<AgentOptions> options,
    TimeProvider time,
    ILogger<TurnRunner> logger)
{
    public const string AgentUnavailableMessage = "Не получилось ответить. Попробуйте ещё раз чуть позже.";
    public const string WaitingManagerText = "Сообщение передано менеджеру";
    public const string QueuedText = "Много обращений, ответим через минуту";

    public async Task RunAsync(Guid conversationId, Guid turnId, CancellationToken stopping)
    {
        var finished = false;
        var slot = false;
        try
        {
            if (await RouteToManagerAsync(conversationId, turnId, stopping))
            {
                return;
            }

            // The agent is called under the global limit; the client learns why the answer is late.
            if (!(slot = slots.TryEnter()))
            {
                await events.AppendAsync(conversationId, ChatEventTypes.Status,
                    new StatusEventData(turnId, QueuedText, ChatStatusCodes.Queued), ct: stopping);
                await slots.EnterAsync(stopping);
                slot = true;
            }

            var (request, turnEventId) = await BuildRequestAsync(conversationId, turnId, stopping);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TurnTimeoutSeconds));

            await foreach (var ev in agent.RunTurnAsync(request, timeout.Token))
            {
                if (finished && ev.Type is ChatEventTypes.Message or ChatEventTypes.Error)
                {
                    logger.LogWarning("Agent sent extra {Type} after the final event of turn {TurnId}", ev.Type, turnId);
                    continue;
                }

                finished |= await AppendAsync(conversationId, turnId, turnEventId, ev, timeout.Token);
            }

            if (!finished)
            {
                logger.LogWarning("Agent stream for turn {TurnId} ended without a final message", turnId);
                await AppendErrorAsync(conversationId, turnId, "agent_incomplete", AgentUnavailableMessage);
            }
        }
        catch (Exception ex) when (!finished)
        {
            var code = ex is OperationCanceledException
                ? stopping.IsCancellationRequested ? "turn_interrupted" : "agent_timeout"
                : "agent_unavailable";
            logger.LogError(ex, "Turn {TurnId} of conversation {ConversationId} failed: {Code}", turnId, conversationId, code);
            await AppendErrorAsync(conversationId, turnId, code, AgentUnavailableMessage);
        }
        catch (Exception ex)
        {
            // The client already has the final message; the tail of the stream is lost, nothing to report.
            logger.LogWarning(ex, "Agent stream for turn {TurnId} broke after the final message", turnId);
        }
        finally
        {
            if (slot)
            {
                slots.Exit();
            }
        }
    }

    // History is everything before the turn in history order: the answer to the previous turn is included
    // even when it was logged after this user message (the client wrote while it was streaming).
    private async Task<(AgentTurnRequest Request, long TurnEventId)> BuildRequestAsync(
        Guid conversationId, Guid turnId, CancellationToken ct)
    {
        var userMessage = await db.Messages.AsNoTracking().SingleAsync(m => m.Id == turnId, ct);
        var history = await db.Messages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.TurnEventId < userMessage.TurnEventId)
            .OrderByDescending(m => m.TurnEventId).ThenByDescending(m => m.EventId)
            .Take(options.Value.HistoryLimit)
            .Select(m => new AgentHistoryItem(m.Role, m.Text))
            .ToListAsync(ct);
        history.Reverse();
        return (new AgentTurnRequest(conversationId, turnId, userMessage.Text, history), userMessage.TurnEventId);
    }

    // Returns true when the event is final for the turn.
    private async Task<bool> AppendAsync(Guid conversationId, Guid turnId, long turnEventId, AgentEvent ev, CancellationToken ct)
    {
        switch (ev.Type)
        {
            case ChatEventTypes.Status:
                await events.AppendAsync(conversationId, ev.Type, new StatusEventData(turnId, ev.Text ?? "", ev.Code), ct: ct);
                return false;

            case ChatEventTypes.TextDelta when !string.IsNullOrEmpty(ev.Text):
                await events.AppendAsync(conversationId, ev.Type, new TextDeltaEventData(turnId, ev.Text), ct: ct);
                return false;

            case ChatEventTypes.Handoff:
                var ticketId = string.IsNullOrWhiteSpace(ev.TicketId) ? "H-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant() : ev.TicketId;
                await events.AppendAsync(conversationId, ev.Type, new HandoffEventData(turnId, ticketId, ev.Reason, ev.Text), ct: ct,
                    inTransaction: (tx, c) => OpenTicketAsync(tx, conversationId, turnId, ticketId, ev, c));
                return false;

            case ChatEventTypes.Message:
                await events.AppendMessageAsync(new ChatMessage
                {
                    Id = Guid.CreateVersion7(),
                    ConversationId = conversationId,
                    TurnId = turnId,
                    TurnEventId = turnEventId,
                    Role = ChatRoles.Assistant,
                    Text = ev.Text ?? "",
                    Buttons = EventStore.SerializeList(ev.Buttons),
                    Attachments = EventStore.SerializeList(ev.Attachments),
                    Form = EventStore.SerializeForm(ev.Form),
                    CreatedAt = time.GetUtcNow(),
                }, ct);
                return true;

            case ChatEventTypes.Error:
                await events.AppendAsync(conversationId, ev.Type,
                    new ErrorEventData(turnId, ev.Code ?? "agent_error", ev.Message ?? AgentUnavailableMessage), ct: ct);
                return true;

            default:
                // Unknown types are skipped so the agent can add new ones without breaking the gateway.
                logger.LogDebug("Skipping agent event {Type}", ev.Type);
                return false;
        }
    }

    // The dialog is with a manager: the message stays in the history for the manager, the agent is not called.
    private async Task<bool> RouteToManagerAsync(Guid conversationId, Guid turnId, CancellationToken ct)
    {
        var ticketId = await db.Tickets.AsNoTracking()
            .Where(t => t.ConversationId == conversationId && TicketStatuses.Active.Contains(t.Status))
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => t.Id)
            .FirstOrDefaultAsync(ct);
        if (ticketId is null)
        {
            return false;
        }

        // The ticket may be closed between the read above and this write: then the status event is rolled back
        // and the agent answers — a message "for the manager" of a closed ticket would never be read.
        var now = time.GetUtcNow();
        try
        {
            await events.AppendAsync(conversationId, ChatEventTypes.Status,
                new StatusEventData(turnId, WaitingManagerText, ChatStatusCodes.WaitingManager),
                ct: CancellationToken.None,
                inTransaction: async (tx, c) =>
                {
                    var updated = await tx.Tickets
                        .Where(t => t.Id == ticketId && TicketStatuses.Active.Contains(t.Status))
                        .ExecuteUpdateAsync(u => u
                            .SetProperty(t => t.LastClientMessageAt, now)
                            .SetProperty(t => t.UpdatedAt, now)
                            .SetProperty(t => t.Status,
                                t => t.Status == TicketStatuses.Answered ? TicketStatuses.InProgress : t.Status), c);
                    if (updated == 0)
                    {
                        throw new TicketClosedMeanwhileException();
                    }
                });
        }
        catch (TicketClosedMeanwhileException)
        {
            logger.LogInformation("Ticket {TicketId} was closed while turn {TurnId} was routed to it; the agent answers",
                ticketId, turnId);
            return false;
        }

        logger.LogInformation("Turn {TurnId} of conversation {ConversationId} goes to the manager (ticket {TicketId})",
            turnId, conversationId, ticketId);
        return true;
    }

    private async Task OpenTicketAsync(GatewayDbContext tx, Guid conversationId, Guid turnId, string ticketId, AgentEvent ev,
        CancellationToken ct)
    {
        if (await tx.Tickets.AnyAsync(t => t.Id == ticketId, ct))
        {
            return;
        }

        var now = time.GetUtcNow();
        tx.Tickets.Add(new Ticket
        {
            Id = ticketId,
            ConversationId = conversationId,
            TurnId = turnId,
            Reason = string.IsNullOrWhiteSpace(ev.Reason) ? "other" : ev.Reason,
            Summary = ev.Summary ?? ev.Text ?? "",
            Slots = ev.Slots?.ToJsonString(ChatJson.Options),
            Status = TicketStatuses.Open,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await tx.SaveChangesAsync(ct);
    }

    private Task AppendErrorAsync(Guid conversationId, Guid turnId, string code, string message) =>
        // Not cancellable: the client must learn that the turn is over even during shutdown.
        events.AppendAsync(conversationId, ChatEventTypes.Error, new ErrorEventData(turnId, code, message), ct: CancellationToken.None);

    private sealed class TicketClosedMeanwhileException() : Exception("Ticket is not active any more");
}
