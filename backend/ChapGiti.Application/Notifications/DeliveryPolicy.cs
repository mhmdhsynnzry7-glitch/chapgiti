namespace ChapGiti.Application.Notifications;

public sealed record DeliveryPolicy
{
    public bool PushEnabled
    {
        get; init;
    }
    public bool SmsEnabled
    {
        get; init;
    }
    public bool OrderEnabled { get; init; } = true;
    public bool SupportEnabled { get; init; } = true;
    public int WaitMinutes { get; init; } = 15;
    public int DailyPushLimit { get; init; } = 500;
    public int DailySmsLimit { get; init; } = 30;
    public string? AdminPhone
    {
        get; init;
    }
    public string[] SmsEvents { get; init; } = [.. EligibleSmsEvents];
    public static IReadOnlyCollection<string> EligibleSmsEvents => OrderSmsTemplates.Events;

    public void Validate(string? verifiedPhone)
    {
        if (WaitMinutes is < 1 or > 1440 || DailyPushLimit is < 0 or > 100000 || DailySmsLimit is < 0 or > 10000 ||
            SmsEvents is null || SmsEvents.Distinct().Count() != SmsEvents.Length || SmsEvents.Except(EligibleSmsEvents).Any() ||
            (!string.IsNullOrEmpty(AdminPhone) && (AdminPhone != verifiedPhone || !Regex.IsMatch(AdminPhone, "^09[0-9]{9}$"))))
            throw new UseCaseException(ErrorKind.Invalid, "سیاست اعلان یا شمارهٔ تأییدشدهٔ مدیر معتبر نیست.", code: "NOTIFICATION_POLICY_INVALID");
    }

    public bool Allows(string entity) => entity == "ticket" ? SupportEnabled : OrderEnabled;

    public string? SmsPurpose(string eventType) =>
        !SmsEnabled || !EligibleSmsEvents.Contains(eventType) || !SmsEvents.Contains(eventType) ? null :
        eventType == "order.ready" ? "direct" : "fallback";
}

public enum DeliveryOutcome
{
    Accepted, Delivered, Failed, Unknown, Retryable, InvalidDevice
}

public sealed record DeliveryResult(DeliveryOutcome Outcome, string? Receipt = null, string? ErrorCode = null);
public sealed record DeliveryEnvelope(string Address, string Title, string Body, string Path, string CollapseId, OrderSms? Sms = null, Guid? ApprovedSubscriber = null, string? VerifiedOrderPhone = null);

public interface INotificationTransport
{
    string Channel
    {
        get;
    }
    Task<DeliveryResult> Send(DeliveryEnvelope message, CancellationToken cancellation);
    Task<DeliveryResult> Status(string receipt, CancellationToken cancellation);
}

public interface INotificationDeliveryQueue
{
    Task Enqueue(StoredNotification notice);
    Task DetachBrowser(string browserHash);
}

public interface INotificationBrowser
{
    string? BrowserHash(bool create);
}

public sealed record DeliveryConfiguration(bool Simulated, bool PushAvailable, bool SmsAvailable, string? PublicKey, string? VerifiedAdminPhone, bool SmsTestAvailable = false,
    bool DeviceTestAllowed = false, IReadOnlyDictionary<string, bool>? SmsTemplates = null, bool OwnerApprovalRequired = false, bool AcceptanceProfile = false);

public sealed record NotificationTestRegistration(long Id, bool IsNew);
public sealed record NotificationTestStatus(string Channel, string State, string? ErrorCode, bool Accepted, bool Delivered, DateTime? StartedAt, string? ProviderReceipt);
public sealed record NotificationTestOrder(string Id, string Code);

public interface INotificationManagement
{
    DeliveryConfiguration Configuration
    {
        get;
    }
    Task<DeliveryPolicy> Policy();
    Task SavePolicy(DeliveryPolicy policy);
    Task<object> Devices(NotificationRecipient recipient, string? browserHash);
    Task<bool> CanEnroll(NotificationRecipient recipient);
    Task<Guid> Enroll(string sessionId, string browserHash, Guid subscriber);
    Task<object> PendingApprovals();
    Task<bool> Approve(Guid deviceId);
    Task<bool> Confirm(string sessionId, string browserHash, Guid deviceId, string proof);
    Task<bool> Revoke(NotificationRecipient recipient, Guid deviceId);
    Task<NotificationTestRegistration> TestAdmin(string sessionId, string channel, Guid? deviceId, Guid? requestId, Guid? orderId);
    Task<IReadOnlyList<NotificationTestOrder>> TestOrders();
    Task<DateTime?> LastSmsTest();
    Task<NotificationTestStatus?> TestStatus(string sessionId, long id);
    Task<object> Report(bool today = false);
}
