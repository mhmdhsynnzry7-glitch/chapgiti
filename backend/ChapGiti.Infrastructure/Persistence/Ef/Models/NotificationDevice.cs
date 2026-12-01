namespace ChapGiti.Infrastructure.Persistence.Ef.Models;

public sealed class NotificationDevice
{
    public Guid Id
    {
        get; set;
    }
    public Guid SubscriberId
    {
        get; set;
    }
    public required string SessionId
    {
        get; set;
    }
    public required string BrowserHash
    {
        get; set;
    }
    public DateTime CreatedAt
    {
        get; set;
    }
    public DateTime? VerifiedAt
    {
        get; set;
    }
    public DateTime? RevokedAt
    {
        get; set;
    }
}
