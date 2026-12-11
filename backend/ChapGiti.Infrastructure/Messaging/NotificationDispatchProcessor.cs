using ChapGiti.Application.Notifications;
using ChapGiti.Infrastructure.Persistence;
using ChapGiti.Infrastructure.Persistence.Ef.Models;
using Microsoft.EntityFrameworkCore;

namespace ChapGiti.Infrastructure.Messaging;

internal sealed record SupportTarget(NotificationRecipient Owner, string TicketId, string MessageId);
internal sealed record OrderSmsTarget(string NotificationId, string OrderId, long Version, string Purpose);
internal sealed record DispatchWork(long Id, Guid Claim, string Channel, string? Receipt, DeliveryEnvelope? Message,
    SupportTarget? Support = null, OrderSmsTarget? Order = null);

internal sealed partial class NotificationDeliveryStore
{
    private IQueryable<NotificationDispatch> RuntimeJobs()
    {
        var jobs = db.Context.NotificationOutbox.AsQueryable();
        if (channels.LocalLive)
        {
            var startedAt = channels.LocalRuntimeStartedAt;
            return jobs.Where(q => q.NotificationId != null &&
                (q.DispatchKey.StartsWith(LocalBusinessSms) || q.DispatchKey.StartsWith(LocalBusinessPush)) ||
                q.CreatedAt >= startedAt &&
                (q.Purpose == "test" && (q.DispatchKey.StartsWith(LocalSmsPrefix) || q.DispatchKey.StartsWith(LocalPushPrefix)) ||
                    q.Purpose == "enroll" && q.DispatchKey.StartsWith(LocalPushPrefix)));
        }
        if (channels.LocalRuntime && !channels.Simulated)
            return jobs.Where(_ => false);
        var nonLocal = jobs.Where(q => !q.DispatchKey.StartsWith(LocalSmsPrefix) && !q.DispatchKey.StartsWith(LocalPushPrefix));
        if (channels.Live)
            return nonLocal.Where(q => q.Channel == "sms" && q.DispatchKey.StartsWith(channels.SmsDispatchPrefix) ||
                q.Channel == "push" && q.DispatchKey.StartsWith("live-push/"));
        return nonLocal.Where(q => !q.DispatchKey.StartsWith("live-push/") && !q.DispatchKey.StartsWith("console-shared-v1/live/"));
    }

    private IQueryable<NotificationDispatch> Due(DateTime now, bool recoverInterrupted = false) =>
        RuntimeJobs().Where(q => q.DueAt <= now && (!(channels.AcceptanceProfile || channels.LocalLive) || (q.Channel == "push" ? channels.Push : channels.Sms)) &&
            ((recoverInterrupted && q.State == "sending") || q.State == "pending" || q.State == "retry" || q.State == "accepted" && q.Channel == "push" && q.Receipt != null && q.ExpiresAt > now));

    internal Task<bool> HasDueWork(CancellationToken token) => Due(Now, recoverInterrupted: true).AnyAsync(token);

    // Serialize the short SQL reservation (including the daily cap), never the provider HTTP request.
    internal Task<DispatchWork?> Reserve() => db.Transaction<DispatchWork?>(async () =>
    {
        var now = Now;
        await db.Execute("DECLARE @r int; EXEC @r=sp_getapplock @Resource='ChapGiti.NotificationDispatch',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000; IF @r<0 THROW 51072,'Dispatch reservation busy',1;");
        await RuntimeJobs().Where(q => q.State == "sending" && q.DueAt <= now && (!(channels.AcceptanceProfile || channels.LocalLive) || (q.Channel == "push" ? channels.Push : channels.Sms)))
            .ExecuteUpdateAsync(set => set.SetProperty(q => q.State, "unknown").SetProperty(q => q.ErrorCode, "INTERRUPTED_SEND").SetProperty(q => q.ClaimId, (Guid?)null));
        var job = await Due(now)
            .OrderBy(q => q.DueAt).ThenBy(q => q.Id).FirstOrDefaultAsync();
        if (job == null)
            return null;
        var policy = await Policy();
        async Task<DispatchWork?> End(string error)
        {
            job.State = "cancelled";
            job.ErrorCode = error;
            job.ClaimId = null;
            await db.Context.SaveChangesAsync();
            return new(job.Id, Guid.Empty, job.Channel, null, null);
        }
        if (job.Channel == "push" ? !channels.Push || !policy.PushEnabled : !channels.Sms || !policy.SmsEnabled)
            return await End("CHANNEL_DISABLED");
        if (job.Channel == "sms" && !job.DispatchKey.StartsWith(channels.LocalLive ? LocalSmsPrefix : channels.SmsDispatchPrefix, StringComparison.Ordinal))
            return await End("SMS_CONTRACT_SUPERSEDED");
        Guid? approvedSubscriber = null;
        if (job.Channel == "push" && channels.OwnerApprovalRequired)
        {
            if (job.DeviceId == null || !await ApprovedDevices.ContainsAsync(job.DeviceId) ||
                job.Purpose == "enroll" && !job.DispatchKey.StartsWith(OwnerApprovalPrefix, StringComparison.Ordinal))
                return await End("OWNER_APPROVAL_REQUIRED");
            approvedSubscriber = await db.Context.NotificationDevices.Where(d => d.Id == job.DeviceId && d.RevokedAt == null)
                .Select(d => (Guid?)d.SubscriberId).SingleOrDefaultAsync();
            if (approvedSubscriber == null) return await End("DEVICE_INACTIVE");
        }
        if (job.State == "accepted")
        {
            job.ClaimId = Guid.NewGuid();
            job.DueAt = now.AddMinutes(2);
            await db.Context.SaveChangesAsync();
            return new(job.Id, job.ClaimId.Value, job.Channel, job.Receipt, null);
        }
        if (job.ExpiresAt <= now)
            return await End("EXPIRED");
        var notice = job.NotificationId == null ? null : await db.Context.Notifications.AsNoTracking().SingleAsync(n => n.Id == job.NotificationId);
        var device = job.DeviceId == null ? null : await db.Context.NotificationDevices.AsNoTracking().SingleAsync(d => d.Id == job.DeviceId);
        var sessionId = device?.SessionId ?? job.SessionId;
        var session = sessionId == null ? null : await db.Context.AuthSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
        if (sessionId != null && (session == null || session.RevokedAt != null || session.Expires <= clock.GetUtcNow().ToUnixTimeMilliseconds()))
            return await End("SESSION_ENDED");
        if (device != null && channels.LocalLive && session?.CustomerId != null && !await LocalCustomerAllowed(session.CustomerId))
            return await End("RECIPIENT_NOT_ALLOWED");
        if (device != null && (device.RevokedAt != null || (job.Purpose == "enroll" ? device.VerifiedAt != null : device.VerifiedAt == null)))
            return await End("DEVICE_INACTIVE");
        string title = "اعلان چاپ گیتی", body = "اعلان آزمایشی چاپ گیتی", path = "/admin/notification-settings";
        var pushAddress = device?.SubscriberId;
        if (job.Purpose == "enroll" && device != null)
        {
            pushAddress = EnrollmentAddress(device, job.DispatchKey);
            if (pushAddress == null) return await End("DEVICE_INACTIVE");
            if (channels.OwnerApprovalRequired) approvedSubscriber = pushAddress;
        }
        string? address = pushAddress?.ToString("D");
        SupportTarget? support = null;
        OrderSmsTarget? orderSms = null;
        OrderSms? sms = null;
        if (notice != null)
        {
            var owner = new NotificationRecipient(notice.RecipientKind, notice.CustomerId ?? notice.AdminEmail!);
            var template = job.Channel == "sms" && notice.EntityKind == "order" ? OrderSmsTemplates.For(notice.EventType, owner.Kind) : null;
            if (channels.LocalLive && owner.Kind == "customer" && !await LocalCustomerAllowed(owner.Id))
                return await End("RECIPIENT_NOT_ALLOWED");
            if (!policy.Allows(notice.EntityKind) || (job.Channel == "sms" && (template == null || policy.SmsPurpose(notice.EventType) != job.Purpose)))
                return await End("POLICY_CHANGED");
            if (session != null && (owner.Kind == "admin" ? session.LegacyAdminEmail != owner.Id : session.CustomerId != owner.Id))
                return await End("RECIPIENT_CHANGED");
            if (owner.Kind == "admin" && !await db.Context.AdminUsernames.AnyAsync(u => u.Username == "admin" && u.Email == owner.Id))
                return await End("RECIPIENT_CHANGED");
            if (notice.EntityKind == "order" && notice.ReadAt != null && !(notice.EventType == "order.ready" && job.Channel == "sms"))
                return await End("ALREADY_READ");
            if (notice.EntityKind == "order")
            {
                var order = await db.Context.Orders.AsNoTracking().Where(o => o.Id == notice.EntityId).Select(o => new { o.Version, o.CustomerId, o.Code }).SingleOrDefaultAsync();
                if (order == null || (owner.Kind == "customer" && order.CustomerId != owner.Id) || order.Version != job.OrderVersion)
                    return await End("ORDER_CHANGED");
                if (template is { } orderTemplate)
                {
                    sms = new(orderTemplate, order.Code);
                    orderSms = new(notice.Id, notice.EntityId, order.Version, job.Purpose);
                }
                if (job.Purpose == "fallback" && await db.Context.OrderViews.AnyAsync(v => v.OrderId == notice.EntityId && v.SeenThroughSequence >= notice.Sequence &&
                    (owner.Kind == "admin" ? v.AdminEmail == owner.Id : v.CustomerId == owner.Id)))
                    return await End("ORDER_VIEWED");
            }
            else
            {
                support = new(owner, notice.EntityId, notice.DedupeKey.Split(':')[^1]);
                if (await SupportGate(support) is string reason)
                {
                    if (reason != "AWAITING_RECEIPT") return await End(reason);
                    job.DueAt = now + SupportPresencePolicy.ReceiptWindow;
                    await db.Context.SaveChangesAsync();
                    return new(job.Id, Guid.Empty, job.Channel, null, null);
                }
            }
            if (job.Channel == "sms")
            {
                if (job.Purpose == "fallback")
                {
                    var pushes = await db.Context.NotificationOutbox.AsNoTracking().Where(q => q.NotificationId == notice.Id && q.Channel == "push").Select(q => q.State).ToListAsync();
                    if (pushes.Contains("delivered"))
                        return await End("PUSH_DELIVERED");
                    if (pushes.Any(s => s is "pending" or "sending" or "retry" or "accepted" or "unknown"))
                    {
                        job.DueAt = now.AddMinutes(1);
                        await db.Context.SaveChangesAsync();
                        return new(job.Id, Guid.Empty, job.Channel, null, null);
                    }
                }
                address = owner.Kind == "customer" ? await db.Context.CustomerRegistrations.Where(c => c.Id == owner.Id && c.PhoneVerified)
                    .Select(c => c.Phone).SingleOrDefaultAsync() : VerifiedAdmin(policy);
            }
            title = notice.Title;
            body = notice.Body;
            path = NotificationTargets.For(owner, notice.EntityKind, notice.EntityId);
        }
        else if (job.Purpose == "enroll" && device != null && session != null)
        {
            title = "تأیید دستگاه چاپ گیتی";
            body = "برای فعال‌کردن اعلان در همین مرورگر، این پیام را باز کنید.";
            path = (session.LegacyAdminEmail != null ? "/admin/notification-settings" : "/account") + "#device=" + device.Id + "&proof=" + Uri.EscapeDataString(approval.Create(device.Id, session.Id));
        }
        else if (job.Purpose == "test" && channels.TestDeliveryAllowed && session?.LegacyAdminEmail != null)
        {
            if (job.Channel == "sms")
            {
                address = VerifiedAdmin(policy);
                Guid? orderId = Guid.TryParseExact(job.DispatchKey[(job.DispatchKey.LastIndexOf('/') + 1)..], "D", out var selected) ? selected : null;
                var trackingCode = await VerifiedTestOrderCode(orderId);
                if (trackingCode == null) return await End("SMS_TEST_ORDER_UNAVAILABLE");
                sms = new(OrderSmsTemplate.NEW_ORDER, trackingCode);
            }
        }
        else
            return await End("INVALID_TARGET");
        if (string.IsNullOrEmpty(address))
            return await End("NO_VERIFIED_DESTINATION");
        if (channels.LocalLive && job.Channel == "push" && device != null && session != null)
            approvedSubscriber = pushAddress;
        if (job.Channel == "sms" && !(job.Purpose == "test" ? channels.CanTestPhone(address) : channels.CanSendPhone(address)))
            return await End("RECIPIENT_NOT_ALLOWED");
        var cap = job.Channel == "push" ? policy.DailyPushLimit : policy.DailySmsLimit;
        if (await db.Context.NotificationOutbox.CountAsync(q => q.Channel == job.Channel && q.StartedAt >= now.Date) >= cap)
            return await End("DAILY_LIMIT");
        job.ClaimId = Guid.NewGuid();
        job.State = "sending";
        job.Attempts++;
        job.StartedAt = now;
        job.DueAt = now.AddMinutes(2);
        await db.Context.SaveChangesAsync();
        return new(job.Id, job.ClaimId.Value, job.Channel, null, new(address, title, body, path, job.DeviceId?.ToString("N") + "-" + (notice?.EntityId ?? job.Id.ToString()), sms, approvedSubscriber, orderSms != null ? address : null), support, orderSms);
    });

    private async Task<string?> SupportGate(SupportTarget target)
    {
        if (!await db.Context.Tickets.AsNoTracking().AnyAsync(t => t.Id == target.TicketId &&
            (target.Owner.Kind == "admin" || t.CustomerId == target.Owner.Id))) return "RECIPIENT_CHANGED";
        var activity = presence == null ? ConversationActivity.Offline : await presence.Confirm(target.Owner, target.TicketId);
        if (await db.Context.TicketMessages.AsNoTracking().AnyAsync(m => m.Id == target.MessageId &&
            m.TicketId == target.TicketId && m.Actor == (target.Owner.Kind == "admin" ? "customer" : "admin") && m.ReadAt != null))
            return "CONVERSATION_READ";
        return activity switch
        {
            ConversationActivity.Elsewhere => "RECIPIENT_ACTIVE",
            ConversationActivity.InConversation => "AWAITING_RECEIPT",
            _ => null
        };
    }

    // A receipt, navigation or another device can win the race after the short SQL reservation.
    internal async Task<bool> CanSend(DispatchWork work)
    {
        var reason = work.Support is { } support ? await SupportGate(support)
            : work.Order is { } order ? await OrderSmsGate(order, work.Message?.Address) : null;
        if (reason == null && (channels.LocalLive || channels.OwnerApprovalRequired) && work.Message?.ApprovedSubscriber is Guid subscriber)
        {
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            var valid = await (from job in db.Context.NotificationOutbox
                join device in db.Context.NotificationDevices on job.DeviceId equals device.Id
                join session in db.Context.AuthSessions on device.SessionId equals session.Id
                where job.Id == work.Id && job.ClaimId == work.Claim && (job.Purpose == "enroll" || device.SubscriberId == subscriber) &&
                    device.RevokedAt == null && session.RevokedAt == null && session.Expires > now &&
                    (!channels.OwnerApprovalRequired || ApprovedDevices.Contains(device.Id)) && (job.Purpose == "enroll" ? device.VerifiedAt == null : device.VerifiedAt != null)
                select device.Id).AnyAsync();
            if (!valid) reason = "DEVICE_INACTIVE";
        }
        if (reason == null) return true;
        await db.Transaction(async () =>
        {
            var pending = reason == "AWAITING_RECEIPT";
            return await db.Context.NotificationOutbox.Where(q => q.Id == work.Id && q.ClaimId == work.Claim && q.State == "sending")
                .ExecuteUpdateAsync(set => set.SetProperty(q => q.State, pending ? "pending" : "cancelled")
                    .SetProperty(q => q.ErrorCode, reason).SetProperty(q => q.ClaimId, (Guid?)null)
                    .SetProperty(q => q.Attempts, q => q.Attempts - 1).SetProperty(q => q.StartedAt, (DateTime?)null)
                    .SetProperty(q => q.DueAt, Now + SupportPresencePolicy.ReceiptWindow));
        });
        return false;
    }

    private async Task<string?> OrderSmsGate(OrderSmsTarget target, string? address)
    {
        if (!await db.Context.Orders.AnyAsync(o => o.Id == target.OrderId && o.Version == target.Version))
            return "ORDER_CHANGED";
        var notice = await db.Context.Notifications.AsNoTracking().SingleAsync(n => n.Id == target.NotificationId);
        var verified = notice.RecipientKind == "customer"
            ? await (from customer in db.Context.CustomerRegistrations
                     join order in db.Context.Orders on customer.Id equals order.CustomerId
                     where order.Id == target.OrderId && customer.Id == notice.CustomerId && customer.PhoneVerified
                     select customer.Phone).SingleOrDefaultAsync()
            : VerifiedAdmin(await Policy());
        if (address == null || verified != address) return "RECIPIENT_CHANGED";
        if (target.Purpose != "fallback") return null;
        if (notice.ReadAt != null) return "ALREADY_READ";
        if (await db.Context.OrderViews.AnyAsync(v => v.OrderId == target.OrderId && v.SeenThroughSequence >= notice.Sequence &&
            (notice.RecipientKind == "admin" ? v.AdminEmail == notice.AdminEmail : v.CustomerId == notice.CustomerId)))
            return "ORDER_VIEWED";
        return await db.Context.NotificationOutbox.AnyAsync(q => q.NotificationId == notice.Id && q.Channel == "push" && q.State == "delivered")
            ? "PUSH_DELIVERED" : null;
    }

    private async Task<string?> VerifiedTestOrderCode(Guid? selectedOrder)
    {
        if (selectedOrder is Guid id)
        {
            var selected = await MarkedTestOrders().Where(o => o.Id == id.ToString("D")).Select(o => o.Code).SingleOrDefaultAsync();
            return selected != null && ValidTrackingCode(selected) ? selected : null;
        }
        if (channels.LocalLive)
            return null;
        var code = channels.SmsTestOrderCode?.Trim();
        if (code == null || !ValidTrackingCode(code))
            return null;
        return await db.Context.Orders.AsNoTracking().Where(o => o.Code == code).Select(o => o.Code).SingleOrDefaultAsync();
    }

    private string? VerifiedAdmin(DeliveryPolicy p) => p.AdminPhone == channels.VerifiedPhone ? p.AdminPhone : null;

    internal Task Finish(DispatchWork work, DeliveryResult result) => db.Transaction(async () =>
    {
        var row = await db.Context.NotificationOutbox.SingleOrDefaultAsync(q => q.Id == work.Id && q.ClaimId == work.Claim);
        if (row == null)
            return false;
        row.ClaimId = null;
        if (work.Receipt != null && result.Outcome is DeliveryOutcome.Unknown or DeliveryOutcome.Retryable)
        {
            row.DueAt = Now.AddMinutes(2);
        }
        else
        {
            row.ErrorCode = result.ErrorCode;
            switch (result.Outcome)
            {
                case DeliveryOutcome.Accepted:
                    row.State = "accepted";
                    row.AcceptedAt ??= Now;
                    row.Receipt ??= result.Receipt;
                    row.DueAt = Now.AddMinutes(1);
                    break;
                case DeliveryOutcome.Delivered:
                    row.State = "delivered";
                    row.AcceptedAt ??= Now;
                    row.DeliveredAt ??= Now;
                    row.Receipt ??= result.Receipt;
                    break;
                case DeliveryOutcome.Retryable when row.Attempts < 4:
                    row.State = "retry";
                    row.DueAt = Now.AddSeconds(15 * Math.Pow(2, row.Attempts - 1));
                    break;
                case DeliveryOutcome.Unknown:
                    row.State = "unknown";
                    break;
                default:
                    row.State = "failed";
                    if (result.Outcome == DeliveryOutcome.InvalidDevice && row.DeviceId != null)
                        await db.Context.NotificationDevices.Where(d => d.Id == row.DeviceId && d.RevokedAt == null).ExecuteUpdateAsync(set => set.SetProperty(d => d.RevokedAt, Now));
                    break;
            }
        }
        await db.Context.SaveChangesAsync();
        return true;
    });
}
