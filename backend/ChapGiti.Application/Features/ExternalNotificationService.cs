using ChapGiti.Application.Notifications;

namespace ChapGiti.Application.Features;

public sealed class ExternalNotificationService(SessionService sessions, INotificationManagement management, INotificationBrowser browser)
{
    private async Task<(NotificationRecipient Owner, string Session)> Actor(bool admin)
    {
        var user = admin ? (await sessions.Admin())! : (await sessions.Customer())!;
        return (new NotificationRecipient(admin ? "admin" : "customer", user.Str("id")), await sessions.ActiveSessionId(admin));
    }

    public async Task<UseCaseResult> Devices(bool admin)
    {
        var actor = await Actor(admin);
        var config = management.Configuration;
        var policy = await management.Policy();
        return UseCaseResult.Json(new
        {
            devices = await management.Devices(actor.Owner, browser.BrowserHash(false)),
            available = config.PushAvailable && policy.PushEnabled,
            simulated = config.Simulated,
            config.OwnerApprovalRequired,
            pendingApprovals = admin && config.OwnerApprovalRequired ? await management.PendingApprovals() : null,
            testAllowed = admin && config.DeviceTestAllowed,
            publicKey = config.PushAvailable && policy.PushEnabled && !config.Simulated ? config.PublicKey : null
        });
    }

    public async Task<UseCaseResult> Enroll(bool admin, Guid subscriber)
    {
        var actor = await Actor(admin);
        if (subscriber == Guid.Empty)
            throw new UseCaseException(ErrorKind.Invalid, "شناسه اشتراک معتبر نیست.");
        await sessions.Limit("notification-enroll", 5);
        var id = await management.Enroll(actor.Session, browser.BrowserHash(true)!, subscriber);
        return UseCaseResult.Json(new
        {
            id
        });
    }
    public async Task<UseCaseResult> Approve(Guid id)
    {
        await Actor(true);
        await sessions.Limit("notification-owner-approval", 12);
        if (!await management.Approve(id))
            throw new UseCaseException(ErrorKind.NotFound, "درخواست تأیید معتبر و فعالی برای این دستگاه پیدا نشد.");
        return UseCaseResult.Json(new { ok = true });
    }
    public async Task<UseCaseResult> Confirm(bool admin, Guid id, string proof)
    {
        var actor = await Actor(admin);
        await sessions.Limit("notification-confirm", 12);
        if (proof.Length > 3000 || browser.BrowserHash(false) is not string browserId ||
            !await management.Confirm(actor.Session, browserId, id, proof))
            throw new UseCaseException(ErrorKind.Invalid, "تأیید این دستگاه معتبر نیست یا منقضی شده است.");
        return UseCaseResult.Json(new
        {
            ok = true
        });
    }
    public async Task<UseCaseResult> Revoke(bool admin, Guid id)
    {
        var actor = await Actor(admin);
        if (!await management.Revoke(actor.Owner, id))
            throw new UseCaseException(ErrorKind.NotFound, "دستگاه پیدا نشد.");
        return UseCaseResult.Json(new
        {
            ok = true
        });
    }
    public async Task<UseCaseResult> Settings()
    {
        await Actor(true);
        var c = management.Configuration;
        return UseCaseResult.Json(new
        {
            policy = await management.Policy(),
            c.Simulated,
            c.PushAvailable,
            c.SmsAvailable,
            c.SmsTestAvailable,
            c.SmsTemplates,
            hasVerifiedAdminPhone = c.VerifiedAdminPhone != null,
            report = await management.Report(),
            reportToday = await management.Report(today: true)
        });
    }
    public async Task<UseCaseResult> Save(DeliveryPolicy policy)
    {
        await Actor(true);
        policy.Validate(management.Configuration.VerifiedAdminPhone);
        await management.SavePolicy(policy);
        return UseCaseResult.Json(new
        {
            ok = true
        });
    }
    public async Task<UseCaseResult> Test(string channel, Guid? id)
    {
        var actor = await Actor(true);
        await sessions.Limit("notification-test", 3);
        await management.TestAdmin(actor.Session, channel, id);
        return UseCaseResult.Json(new
        {
            queued = true
        });
    }
}
