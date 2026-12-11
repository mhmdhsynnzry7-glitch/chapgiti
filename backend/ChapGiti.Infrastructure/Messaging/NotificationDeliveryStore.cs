using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Persistence;
using ChapGiti.Infrastructure.Persistence.Ef.Models;
using Microsoft.EntityFrameworkCore;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed partial class NotificationDeliveryStore(SqlStore db, NotificationChannels channels, IDeviceApproval approval, TimeProvider clock,
    IConversationPresence? presence = null)
    : INotificationManagement, INotificationDeliveryQueue
{
    private const string SettingsKey = "notification_channels_v1";
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    public DeliveryConfiguration Configuration => channels.Status;
    public async Task<DeliveryPolicy> Policy()
    {
        var value = await db.Context.Settings.AsNoTracking().Where(s => s.Key == SettingsKey).Select(s => s.Value).SingleOrDefaultAsync();
        if (value == null) return new();
        var policy = System.Text.Json.JsonSerializer.Deserialize<DeliveryPolicy>(value) ?? throw new InvalidDataException("Invalid notification policy.");
        return policy.SmsEvents.Contains("quote.declined")
            ? policy with { SmsEvents = policy.SmsEvents.Where(e => e != "quote.declined").ToArray() } : policy;
    }
    public Task SavePolicy(DeliveryPolicy policy) => db.Transaction(async () =>
    {
        policy.Validate(channels.VerifiedPhone);
        var json = System.Text.Json.JsonSerializer.Serialize(policy);
        await db.Execute("UPDATE dbo.Settings WITH(UPDLOCK,HOLDLOCK) SET [value]=@p1 WHERE [key]=@p0; IF @@ROWCOUNT=0 INSERT dbo.Settings([key],[value]) VALUES(@p0,@p1)", SettingsKey, json);
        return true;
    });

    private const string RequestPrefix = "request/";
    private const string ProofPrefix = "proof/";
    private const string ApprovalPrefix = "owner-enroll/";
    private const string LocalPushPrefix = "local-push/";
    private const string LocalSmsPrefix = "console-shared-v1/local-sms/";
    private const string LocalBusinessPush = LocalPushPrefix + "business-v1/";
    private const string LocalBusinessSms = LocalSmsPrefix + "business-v1/";

    private async Task<bool> LocalCustomerAllowed(string? customerId)
    {
        if (customerId == null) return false;
        var phone = await db.Context.CustomerRegistrations.Where(c => c.Id == customerId && c.PhoneVerified)
            .Select(c => c.Phone).SingleOrDefaultAsync();
        return phone != null && channels.CanSendPhone(phone);
    }

    public async Task<bool> CanEnroll(NotificationRecipient recipient) =>
        !channels.LocalLive || recipient.Kind == "admin" || await LocalCustomerAllowed(recipient.Id);

    private string PushPrefix => channels.LocalLive ? LocalPushPrefix : channels.Simulated ? "mock-push/" : "live-push/";
    private string OwnerRequestPrefix => PushPrefix + RequestPrefix;
    private string OwnerApprovalPrefix => PushPrefix + ApprovalPrefix;

    private Guid? EnrollmentAddress(NotificationDevice device, string key)
    {
        if (key == "enroll/" + device.Id && !channels.OwnerApprovalRequired)
            return device.SubscriberId; // Existing unexpired enrollment created by an earlier release.
        var prefix = channels.OwnerApprovalRequired || key.StartsWith(OwnerApprovalPrefix, StringComparison.Ordinal)
            ? OwnerApprovalPrefix : PushPrefix + ProofPrefix;
        if (!key.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var address = approval.ReadSubscriber(device.Id, key[prefix.Length..]);
        return address is Guid id && PendingIdentity(device.SessionId, device.BrowserHash, id) == device.SubscriberId ? id : null;
    }

    private static Guid PendingIdentity(string session, string browser, Guid subscriber)
    {
        var input = System.Text.Encoding.UTF8.GetBytes($"{session}/{browser}/{subscriber:D}");
        return new Guid(System.Security.Cryptography.SHA256.HashData(input).AsSpan(0, 16));
    }
    private IQueryable<Guid?> ApprovedDevices => db.Context.NotificationOutbox
        .Where(q => q.Purpose == "enroll" && q.DispatchKey.StartsWith(OwnerApprovalPrefix)).Select(q => q.DeviceId);

    private IQueryable<NotificationDevice> Owned(NotificationRecipient r) =>
        from d in db.Context.NotificationDevices
        join s in db.Context.AuthSessions on d.SessionId equals s.Id
        where r.Kind == "customer" ? s.CustomerId == r.Id : s.LegacyAdminEmail == r.Id
        select d;

    private IQueryable<NotificationDevice> Active(NotificationRecipient r)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return Owned(r).Where(d => (!channels.OwnerApprovalRequired || ApprovedDevices.Contains(d.Id)) && d.VerifiedAt != null && d.RevokedAt == null &&
            db.Context.AuthSessions.Any(s => s.Id == d.SessionId && s.RevokedAt == null && s.Expires > now));
    }
    public async Task<object> Devices(NotificationRecipient r, string? browserHash) =>
        await Owned(r).Where(d => d.RevokedAt == null).OrderByDescending(d => d.CreatedAt).Take(100).Select(d => new
        {
            d.Id,
            d.CreatedAt,
            current = d.BrowserHash == browserHash,
            active = (!channels.OwnerApprovalRequired || ApprovedDevices.Contains(d.Id)) && d.VerifiedAt != null && db.Context.AuthSessions.Any(s => s.Id == d.SessionId && s.RevokedAt == null && s.Expires > clock.GetUtcNow().ToUnixTimeMilliseconds())
        }).ToListAsync();

    public Task DetachBrowser(string browserHash) => db.Context.NotificationDevices.Where(d => d.BrowserHash == browserHash && d.RevokedAt == null)
        .ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, Now));

    public Task<Guid> Enroll(string sessionId, string browserHash, Guid subscriber) => db.Transaction(async () =>
    {
        var policy = await Policy();
        if (!channels.Push || !policy.PushEnabled)
            throw Unavailable();

        var pendingId = PendingIdentity(sessionId, browserHash, subscriber);
        var current = await db.Context.NotificationDevices.FirstOrDefaultAsync(d => d.SessionId == sessionId && d.BrowserHash == browserHash && (d.VerifiedAt != null ? d.SubscriberId == subscriber : (d.SubscriberId == pendingId || !channels.OwnerApprovalRequired && d.SubscriberId == subscriber)) && d.RevokedAt == null &&
            (d.VerifiedAt != null ? !channels.OwnerApprovalRequired || ApprovedDevices.Contains(d.Id) : d.CreatedAt > Now.AddMinutes(-10) && (!channels.LocalLive || d.CreatedAt >= channels.LocalRuntimeStartedAt)));
        if (current != null)
            return current.Id;
        var d = new NotificationDevice { Id = Guid.NewGuid(), SubscriberId = pendingId, SessionId = sessionId, BrowserHash = browserHash, CreatedAt = Now };
        await db.Insert(d);
        var expires = d.CreatedAt.AddMinutes(10);
        var key = (channels.OwnerApprovalRequired ? OwnerRequestPrefix : PushPrefix + ProofPrefix) + approval.ProtectSubscriber(d.Id, subscriber);
        await Queue(null, d.Id, sessionId, "push", "enroll", key, channels.OwnerApprovalRequired ? expires : Now, expires, null);
        return d.Id;
    });
    private IQueryable<NotificationDevice> PendingDevices()
    {
        var cutoff = Now.AddMinutes(-10);
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        return db.Context.NotificationDevices.Where(d => d.CreatedAt > cutoff && (!channels.LocalLive || d.CreatedAt >= channels.LocalRuntimeStartedAt) && d.RevokedAt == null && d.VerifiedAt == null &&
            db.Context.AuthSessions.Any(s => s.Id == d.SessionId && s.RevokedAt == null && s.Expires > now));
    }

    public async Task<object> PendingApprovals() => await PendingDevices()
        .Where(d => db.Context.NotificationOutbox.Any(q => q.DeviceId == d.Id && q.DispatchKey.StartsWith(OwnerRequestPrefix))).OrderByDescending(d => d.CreatedAt).Take(100)
        .Select(d => new { d.Id, d.CreatedAt }).ToListAsync();

    public Task<bool> Approve(Guid deviceId) => db.Transaction(async () =>
    {
        if (!channels.OwnerApprovalRequired || !channels.Push || !(await Policy()).PushEnabled)
            return false;
        // Serialize repeated approvals before checking the unique enrollment dispatch.
        await db.One("SELECT id FROM dbo.Notification_Devices WITH(UPDLOCK,HOLDLOCK) WHERE id=@p0", deviceId);
        var device = await PendingDevices().SingleOrDefaultAsync(d => d.Id == deviceId);
        if (device == null) return false;
        if (await ApprovedDevices.ContainsAsync(deviceId)) return true;
        var job = await db.Context.NotificationOutbox.SingleOrDefaultAsync(q => q.DeviceId == deviceId &&
            q.Purpose == "enroll" && q.State == "pending" && q.DispatchKey.StartsWith(OwnerRequestPrefix));
        if (job == null) return false;
        job.DispatchKey = OwnerApprovalPrefix + job.DispatchKey[OwnerRequestPrefix.Length..];
        job.DueAt = Now;
        await db.Context.SaveChangesAsync();
        return true;
    });

    public Task<bool> Confirm(string sessionId, string browserHash, Guid deviceId, string proof) => db.Transaction(async () =>
    {
        if (!approval.Valid(deviceId, sessionId, proof) || channels.OwnerApprovalRequired && !await ApprovedDevices.ContainsAsync(deviceId))
            return false;
        var d = await db.Context.NotificationDevices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == deviceId && x.SessionId == sessionId && x.BrowserHash == browserHash &&
            x.VerifiedAt == null && x.RevokedAt == null && x.CreatedAt > Now.AddMinutes(-10));
        if (d == null)
            return false;
        var enrollment = await db.Context.NotificationOutbox.SingleOrDefaultAsync(q => q.DeviceId == d.Id && q.Purpose == "enroll");
        if (enrollment == null || EnrollmentAddress(d, enrollment.DispatchKey) is not Guid subscriber) return false;
        enrollment.DispatchKey = (channels.OwnerApprovalRequired ? OwnerApprovalPrefix : "enroll/") + d.Id;
        await db.Context.SaveChangesAsync();
        await db.Context.NotificationDevices.Where(x => x.Id != d.Id && x.RevokedAt == null && (x.SubscriberId == subscriber || x.BrowserHash == browserHash))
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.RevokedAt, Now));
        return await db.Context.NotificationDevices.Where(x => x.Id == d.Id && x.RevokedAt == null && x.VerifiedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.VerifiedAt, Now).SetProperty(x => x.SubscriberId, subscriber)) == 1;
    });
    public async Task<bool> Revoke(NotificationRecipient r, Guid id) =>
        await Owned(r).Where(d => d.Id == id).ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, d => d.RevokedAt ?? Now)) == 1;

    private async Task<long> Queue(string? notification, Guid? device, string? session, string channel, string purpose, string key, DateTime due, DateTime expires, long? version, string? skipReason = null)
    {
        var job = new NotificationDispatch
        {
            NotificationId = notification,
            DeviceId = device,
            SessionId = session,
            Channel = channel,
            Purpose = purpose,
            DispatchKey = key,
            CreatedAt = Now,
            DueAt = due,
            ExpiresAt = expires,
            State = skipReason == null ? "pending" : "cancelled",
            ErrorCode = skipReason,
            OrderVersion = version
        };
        await db.Insert(job);
        return job.Id;
    }

    public async Task Enqueue(StoredNotification n)
    {
        if (!channels.Live && !channels.Simulated)
            return;
        if (!db.InTransaction)
            throw new InvalidOperationException("Delivery requires the notification transaction.");
        var policy = await Policy();
        var item = n.Item;
        var support = item.EntityKind == "ticket";
        var order = support ? null : await db.Context.Orders.Where(o => o.Id == item.EntityId)
            .Select(o => new { o.CustomerId, o.Version }).SingleAsync();
        long? version = order?.Version;
        var now = Now;
        string? blocked = policy.Allows(item.EntityKind) ? null : "EVENT_DISABLED";
        if (channels.LocalLive && blocked == null)
        {
            var owner = support ? await db.Context.Tickets.Where(t => t.Id == item.EntityId)
                .Select(t => t.CustomerId).SingleOrDefaultAsync() : order?.CustomerId;
            if (!await LocalCustomerAllowed(owner) || n.Recipient.Kind == "customer" && owner != n.Recipient.Id)
                blocked = "RECIPIENT_NOT_ALLOWED";
        }
        var pushReason = blocked ?? (!channels.Push || !policy.PushEnabled ? "CHANNEL_DISABLED" : null);
        if (pushReason == null && support && presence?.For(n.Recipient, item.EntityId) == ConversationActivity.Elsewhere &&
            await presence.Confirm(n.Recipient, item.EntityId) == ConversationActivity.Elsewhere)
            pushReason = "RECIPIENT_ACTIVE";
        var devices = pushReason == null ? await Active(n.Recipient).Select(d => d.Id).ToListAsync() : [];
        if (devices.Count == 0) pushReason ??= "NO_REGISTERED_DEVICE";
        var pushKey = channels.LocalLive ? LocalBusinessPush : PushPrefix;
        if (pushReason != null)
            await Queue(item.Id, null, null, "push", "direct", pushKey + item.Id, now, now.AddHours(24), version, pushReason);
        foreach (var device in devices)
        {
            if (support)
                await db.Context.NotificationOutbox.Where(q => q.DeviceId == device && q.Channel == "push" && q.DispatchKey.StartsWith(pushKey) && q.CreatedAt >= now - SupportPresencePolicy.BurstWindow && (q.State == "pending" || q.State == "retry") &&
                    db.Context.Notifications.Any(previous => previous.Id == q.NotificationId && previous.EntityKind == "ticket" && previous.EntityId == item.EntityId))
                    .ExecuteUpdateAsync(set => set.SetProperty(q => q.State, "cancelled").SetProperty(q => q.ErrorCode, "COALESCED"));
            await Queue(item.Id, device, null, "push", "direct", pushKey + item.Id + "/push/" + device, support ? now + SupportPresencePolicy.BurstWindow : now, now.AddHours(24), version);
        }
        if (support) return;
        var sms = n.SmsEligible && OrderSmsTemplates.For(item.EventType, n.Recipient.Kind) != null ? policy.SmsPurpose(item.EventType) : null;
        var reason = blocked ?? (!channels.Sms || !policy.SmsEnabled ? "CHANNEL_DISABLED" :
            sms == null ? "EVENT_NOT_ELIGIBLE" :
            n.Recipient.Kind == "admin" && VerifiedAdmin(policy) == null ? "NO_VERIFIED_DESTINATION" : null);
        var smsKey = channels.LocalLive ? LocalBusinessSms : channels.SmsDispatchPrefix;
        await Queue(item.Id, null, null, "sms", sms ?? "direct", smsKey + item.Id,
            sms == "fallback" && devices.Count > 0 ? now.AddMinutes(policy.WaitMinutes) : now, now.AddHours(24), version, reason);
    }

    public async Task<NotificationTestRegistration> TestAdmin(string sessionId, string channel, Guid? device, Guid? requestId, Guid? orderId)
    {
        // The API commits queue registration and the send quota together. This lock serializes replays.
        await db.Execute("DECLARE @r int; EXEC @r=sp_getapplock @Resource=@p0,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000; IF @r<0 THROW 51073,'Test registration busy',1;",
            "ChapGiti.NotificationTest." + channel);
        var prefix = channel == "sms"
            ? channels.LocalLive ? LocalSmsPrefix : channels.SmsDispatchPrefix
            : PushPrefix;
        var requestKey = prefix + "test/" + channel + "/" + sessionId + "/" + (requestId ?? Guid.NewGuid()).ToString("N");
        var key = orderId == null ? requestKey : requestKey + "/" + orderId.Value.ToString("D");
        if (requestId != null && await db.Context.NotificationOutbox.AsNoTracking().SingleOrDefaultAsync(q =>
            q.DispatchKey == requestKey || q.DispatchKey.StartsWith(requestKey + "/")) is { } existing)
        {
            if (existing.DeviceId != device || existing.DispatchKey != key)
                throw new UseCaseException(ErrorKind.Conflict, "این درخواست آزمون با مقصد یا سفارش دیگری ثبت شده است.", code: "NOTIFICATION_TEST_DEVICE_CONFLICT");
            return new(existing.Id, false);
        }

        var now = Now;
        var instant = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var identity = await db.Context.AuthSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sessionId && s.RevokedAt == null && s.Expires > instant);
        if (identity?.LegacyAdminEmail == null || !channels.TestDeliveryAllowed)
            throw Unavailable();
        var settings = await Policy();
        if (channel == "push")
        {
            if (!channels.Push || !settings.PushEnabled)
                throw Unavailable();
            if (!await Active(new("admin", identity.LegacyAdminEmail)).AnyAsync(d => d.Id == device))
                throw new UseCaseException(ErrorKind.Unavailable, "دستگاه فعال و تأییدشده برای آزمون پوش در دسترس نیست.", code: "NOTIFICATION_TEST_DEVICE_UNAVAILABLE");
        }
        else
        {
            if (!channels.Sms)
                throw new UseCaseException(ErrorKind.Unavailable, "پیکربندی ملی‌پیامک برای آزمون کامل نیست.", code: "NOTIFICATION_TEST_SMS_CONFIG");
            if (!settings.SmsEnabled || VerifiedAdmin(settings) is not string phone || !channels.CanTestPhone(phone))
                throw new UseCaseException(ErrorKind.Unavailable, "سیاست پیامک را فعال کنید و شمارهٔ آزمایشی تأییدشدهٔ مدیر را ذخیره کنید.", code: "NOTIFICATION_TEST_SMS_DESTINATION");
            if (await VerifiedTestOrderCode(orderId) == null)
                throw new UseCaseException(ErrorKind.Unavailable, "کد پیگیری سفارش آزمایشی در این دیتابیس پیدا نشد.", code: "NOTIFICATION_TEST_ORDER_UNAVAILABLE");
        }

        var cap = channel == "push" ? settings.DailyPushLimit : settings.DailySmsLimit;
        if (await db.Context.NotificationOutbox.CountAsync(q => q.Channel == channel && q.StartedAt >= now.Date) >= cap)
            throw new UseCaseException(ErrorKind.Conflict, "سقف روزانهٔ ارسال این کانال تکمیل شده است.", code: "NOTIFICATION_TEST_DAILY_LIMIT");
        var id = await Queue(null, device, sessionId, channel, "test", key, now, now.AddMinutes(10), null);
        return new(id, true);
    }

    public Task<NotificationTestStatus?> TestStatus(string sessionId, long id) =>
        db.Context.NotificationOutbox.AsNoTracking()
            .Where(q => q.Id == id && q.SessionId == sessionId && q.Purpose == "test")
            .Select(q => new NotificationTestStatus(q.Channel, q.State, q.ErrorCode, q.AcceptedAt != null, q.DeliveredAt != null,
                q.StartedAt == null ? null : DateTime.SpecifyKind(q.StartedAt.Value, DateTimeKind.Utc),
                q.Channel == "sms" ? q.Receipt : null))
            .SingleOrDefaultAsync();

    public async Task<IReadOnlyList<NotificationTestOrder>> TestOrders()
    {
        var orders = await MarkedTestOrders().OrderByDescending(o => o.CreatedAt).ThenBy(o => o.Id).Take(100)
            .Select(o => new NotificationTestOrder(o.Id, o.Code)).ToListAsync();
        return orders.Where(o => Guid.TryParseExact(o.Id, "D", out _) && ValidTrackingCode(o.Code)).ToArray();
    }

    private IQueryable<Order> MarkedTestOrders() => db.Context.Orders.AsNoTracking().Where(o =>
        o.Title.StartsWith("[UAT] ") || o.Title.StartsWith("[UAT-PRE] ") || o.Title.StartsWith("[TEST] "));

    private static bool ValidTrackingCode(string code) =>
        System.Text.RegularExpressions.Regex.IsMatch(code, @"\A[A-Za-z0-9-]{1,20}\z");

    public async Task<DateTime?> LastSmsTest()
    {
        var time = await db.Context.NotificationOutbox.AsNoTracking()
            .Where(q => q.Purpose == "test" && q.Channel == "sms" && q.StartedAt != null)
            .MaxAsync(q => q.StartedAt);
        return time is DateTime value ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : null;
    }

    public async Task<object> Report(bool today = false)
    {
        var now = Now;
        var since = today ? now.Date : now.AddDays(-30);
        var deliveries = from q in db.Context.NotificationOutbox.AsNoTracking()
                         join n in db.Context.Notifications on q.NotificationId equals n.Id into notices
                         from n in notices.DefaultIfEmpty()
                         where q.CreatedAt >= since || q.StartedAt >= since || q.AcceptedAt >= since || q.DeliveredAt >= since
                         select new
                         {
                             q.Channel,
                             q.State,
                             q.ErrorCode,
                             q.StartedAt,
                             q.AcceptedAt,
                             q.DeliveredAt,
                             ReadAt = (DateTime?)n.ReadAt
                         };
        var groups = await deliveries.GroupBy(q => new { q.Channel, q.State, q.ErrorCode })
            .Select(g => new
            {
                g.Key.Channel,
                g.Key.State,
                g.Key.ErrorCode,
                count = g.Count(),
                attempted = g.Count(q => q.StartedAt >= since),
                accepted = g.Count(q => q.AcceptedAt >= since),
                delivered = g.Count(q => q.DeliveredAt >= since),
                read = g.Count(q => q.ReadAt >= since)
            }).ToListAsync();
        return groups.Select(g => new
        {
            g.Channel,
            g.State,
            g.ErrorCode,
            g.count,
            g.attempted,
            g.accepted,
            g.delivered,
            g.read,
            estimatedCredits = channels.UnitCredit(g.Channel) * g.accepted
        });
    }
    private static UseCaseException Unavailable() => new(ErrorKind.Unavailable, "این کانال یا گیرندهٔ تأییدشده برای ارسال آماده نیست.", code: "NOTIFICATION_CHANNEL_UNAVAILABLE");
}
