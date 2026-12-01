namespace ChapGiti.Application.Notifications;

public enum ConversationActivity { Offline, Inactive, Elsewhere, InConversation }

// A snapshot of authenticated, time-limited SignalR connections. A lease is never a read receipt.
public interface IConversationPresence
{
    ConversationActivity For(NotificationRecipient owner, string ticketId);
    Task<ConversationActivity> Confirm(NotificationRecipient owner, string ticketId);
}

public static class SupportPresencePolicy
{
    public const string LiveMessage = "ticket.live_message";
    public const string LiveRead = "ticket.live_seen";
    public const string Message = "ticket.message";
    public const string MessageKeyPrefix = Message + ":";
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(35);
    public static readonly TimeSpan ReceiptWindow = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(20);
}
