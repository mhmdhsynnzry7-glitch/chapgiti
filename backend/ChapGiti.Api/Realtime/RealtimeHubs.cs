using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ChapGiti.Application.Realtime;
using ChapGiti.Application.Notifications;
using Microsoft.AspNetCore.SignalR;

namespace ChapGiti.Api.Realtime;

public sealed class NotificationsHub(RealtimeConnections connections) : Hub
{
    public override Task OnConnectedAsync() => connections.Open(Context, Groups, "notifications");
    public Task Heartbeat(bool visible, bool focused) => connections.Heartbeat(Context.ConnectionId, visible, focused);
    public override Task OnDisconnectedAsync(Exception? exception) { connections.Remove(Context.ConnectionId); return Task.CompletedTask; }
}

public sealed class SupportHub(RealtimeConnections connections) : Hub
{
    public override Task OnConnectedAsync() => connections.Open(Context, Groups, "ticket");
    public Task Heartbeat(bool visible, bool focused) => connections.Heartbeat(Context.ConnectionId, visible, focused);
    public override Task OnDisconnectedAsync(Exception? exception) { connections.Remove(Context.ConnectionId); return Task.CompletedTask; }
    public Task JoinTicket(string ticketId) => connections.Join(Context.ConnectionId, Groups, ticketId);
    public Task LeaveTicket() => connections.Leave(Context.ConnectionId, Groups);
}

public sealed class RealtimeConnections(RealtimeAccess access, ILogger<RealtimeConnections> logger, TimeProvider clock) : IConversationPresence
{
    public sealed class Connection(HubCallerContext context, RealtimeIdentity identity, string kind)
    {
        public HubCallerContext Context { get; } = context;
        public RealtimeIdentity Identity { get; } = identity;
        public string Kind { get; } = kind;
        private Activity activity = new(null, false, false, null);
        public Activity Snapshot => Volatile.Read(ref activity);
        public string? TicketId => Snapshot.TicketId;
        // A fresh heartbeat is required after joining or switching a conversation.
        public void SetTicket(string? ticket) => Volatile.Write(ref activity, new(ticket, false, false, null));
        public void Renew(Activity observed, bool visible, bool focused, DateTimeOffset now) =>
            Interlocked.CompareExchange(ref activity, new(observed.TicketId, visible, focused, now), observed);
    }
    public sealed record Activity(string? TicketId, bool Visible, bool Focused, DateTimeOffset? LastHeartbeat);
    public ConversationActivity For(NotificationRecipient owner, string ticketId)
    {
        var cutoff = clock.GetUtcNow() - SupportPresencePolicy.Lease;
        var result = ConversationActivity.Offline;
        foreach (var connection in connections.Values)
        {
            if (connection.Identity.Scope != owner.Kind || !string.Equals(connection.Identity.Owner, owner.Id, StringComparison.OrdinalIgnoreCase))
                continue;
            var activity = connection.Snapshot;
            if (activity.LastHeartbeat is not { } last || last <= cutoff)
                continue;
            if (activity.Visible && activity.Focused)
            {
                if (connection.Kind == "ticket" && string.Equals(activity.TicketId, ticketId, StringComparison.OrdinalIgnoreCase))
                    return ConversationActivity.InConversation;
                result = ConversationActivity.Elsewhere;
            }
            else if (result == ConversationActivity.Offline)
                result = ConversationActivity.Inactive;
        }
        return result;
    }

    public async Task<ConversationActivity> Confirm(NotificationRecipient owner, string ticketId)
    {
        // A revoked session on another device must not suppress a send for the owner.
        var cutoff = clock.GetUtcNow() - SupportPresencePolicy.Lease;
        foreach (var entry in connections)
        {
            var c = entry.Value;
            var state = c.Snapshot;
            if (c.Identity.Scope != owner.Kind || !string.Equals(c.Identity.Owner, owner.Id, StringComparison.OrdinalIgnoreCase) ||
                !state.Visible || !state.Focused || state.LastHeartbeat is not { } last || last <= cutoff)
                continue;
            // Join/heartbeat already validated the membership. Only read session state here:
            // a publisher may own the ticket's SQL write lock on a different connection.
            if (!await access.Validate(c.Identity))
            {
                Remove(entry.Key);
                c.Context.Abort();
            }
        }
        return For(owner, ticketId);
    }

    public async Task Heartbeat(string id, bool visible, bool focused)
    {
        if (!connections.TryGetValue(id, out var connection)) throw new HubException("SESSION_EXPIRED");
        var observed = connection.Snapshot;
        if (!await access.Validate(connection.Identity, observed.TicketId))
        {
            Remove(id);
            connection.Context.Abort();
            throw new HubException("SESSION_EXPIRED");
        }
        connection.Renew(observed, visible, focused, clock.GetUtcNow());
    }

    private readonly ConcurrentDictionary<string, Connection> connections = new();
    public IEnumerable<Connection> Current => connections.Values;
    public async Task Open(HubCallerContext context, IGroupManager groups, string kind)
    {
        if (context.GetHttpContext()?.Items[RealtimeAccess.ItemKey] is not RealtimeIdentity identity || !await access.Validate(identity))
        { context.Abort(); throw new HubException("SESSION_EXPIRED"); }
        connections[context.ConnectionId] = new(context, identity, kind);
        await groups.AddToGroupAsync(context.ConnectionId, kind + ":" + identity.Group);
        logger.LogInformation("Realtime connected: {Scope} {Kind}.", identity.Scope, kind);
    }
    public void Remove(string id)
    {
        if (connections.TryRemove(id, out var connection)) logger.LogInformation("Realtime disconnected: {Scope} {Kind}.", connection.Identity.Scope, connection.Kind);
    }
    public async Task Join(string id, IGroupManager groups, string ticketId)
    {
        if (!Guid.TryParseExact(ticketId, "D", out var parsed)) throw new HubException("TICKET_ACCESS_DENIED");
        ticketId = parsed.ToString("D");
        if (!connections.TryGetValue(id, out var connection) || connection.Kind != "ticket" ||
            !await access.Validate(connection.Identity, ticketId))
        { logger.LogWarning("Realtime ticket subscription rejected."); throw new HubException("TICKET_ACCESS_DENIED"); }
        await Leave(id, groups);
        await groups.AddToGroupAsync(id, "ticket:" + ticketId);
        connection.SetTicket(ticketId);
    }
    public async Task Leave(string id, IGroupManager groups)
    {
        if (connections.TryGetValue(id, out var connection) && connection.TicketId is string ticket)
        { connection.SetTicket(null); await groups.RemoveFromGroupAsync(id, "ticket:" + ticket); }
    }
}

public sealed class SignalRDispatcher(RealtimeConnections connections, RealtimeAccess access,
    IHubContext<NotificationsHub> notifications, IHubContext<SupportHub> support, ILogger<SignalRDispatcher> logger) : IRealtimeDispatcher
{
    public async Task Dispatch(RealtimeUpdate update)
    {
        var candidates = connections.Current.Where(connection => connection.Kind == update.Kind &&
            (update.Kind == "notifications" ? update.Recipient?.Kind == connection.Identity.Scope && update.Recipient.Id == connection.Identity.Owner
                : update.TicketId == connection.TicketId)).ToArray();
        foreach (var connection in candidates)
        {
            try
            {
                // Groups are routing aids, not authorization. Revalidate before EVERY delivery,
                // including logout, revocation, access expiry and ticket ownership changes.
                if (!await access.Validate(connection.Identity, update.Kind == "ticket" ? update.TicketId : null))
                { connections.Remove(connection.Context.ConnectionId); connection.Context.Abort(); continue; }
                var hub = update.Kind == "notifications" ? notifications.Clients : support.Clients;
                using var delivery = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var eventId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(update.Key)));
                object hint = update.AfterReceiptWindow
                    ? new { kind = update.Kind, eventId, reconcileAfterMs = (int)SupportPresencePolicy.ReceiptWindow.TotalMilliseconds + 250 }
                    : new { kind = update.Kind, eventId };
                await hub.Client(connection.Context.ConnectionId).SendAsync("Changed", hint, delivery.Token);
                logger.LogInformation("Realtime update dispatched: {Scope} {Kind}.", connection.Identity.Scope, update.Kind);
            }
            catch (Exception error) { logger.LogWarning("Realtime dispatch failed: {Kind} {ErrorType}.", update.Kind, error.GetType().Name); }
        }
    }
}
