namespace ChapGiti.Infrastructure.Persistence.Ef.Models;

// A row is one logical attempt stream for one receipt, channel and installation.
// Accepted and delivered are separate timestamps; read state belongs to Notifications.
public sealed class NotificationDispatch
{
    public long Id
    {
        get; set;
    }
    public string? NotificationId
    {
        get; set;
    }
    public Guid? DeviceId
    {
        get; set;
    }
    public string? SessionId
    {
        get; set;
    }
    public required string Purpose
    {
        get; set;
    }
    public required string Channel
    {
        get; set;
    }
    public required string State
    {
        get; set;
    }
    public required string DispatchKey
    {
        get; set;
    }
    public long? OrderVersion
    {
        get; set;
    }
    public DateTime CreatedAt
    {
        get; set;
    }
    public DateTime DueAt
    {
        get; set;
    }
    public DateTime ExpiresAt
    {
        get; set;
    }
    public DateTime? StartedAt
    {
        get; set;
    }
    public Guid? ClaimId
    {
        get; set;
    }
    public DateTime? AcceptedAt
    {
        get; set;
    }
    public DateTime? DeliveredAt
    {
        get; set;
    }
    public int Attempts
    {
        get; set;
    }
    public string? Receipt
    {
        get; set;
    }
    public string? ErrorCode
    {
        get; set;
    }
}
