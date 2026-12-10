using ChapGiti.Application.Common;
using ChapGiti.Application.Features;
using ChapGiti.Application.Notifications;
using ChapGiti.Domain.Notifications;
using ChapGiti.Infrastructure.Messaging;
using ChapGiti.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChapGiti.SqlAcceptanceTests;

internal sealed class RecordingChannel(string channel) : INotificationTransport
{
    public string Channel => channel;
    public List<DeliveryEnvelope> Messages { get; } = [];
    public DeliveryOutcome Next { get; set; } = DeliveryOutcome.Accepted;
    public Task<DeliveryResult> Send(DeliveryEnvelope message, CancellationToken token)
    {
        Messages.Add(message);
        return Task.FromResult(new DeliveryResult(Next, Next == DeliveryOutcome.Accepted ? Guid.NewGuid().ToString() : null));
    }
    public Task<DeliveryResult> Status(string receipt, CancellationToken token) =>
        Task.FromResult(new DeliveryResult(DeliveryOutcome.Delivered, receipt));
}

internal sealed record SmartNotificationTransports(RecordingChannel Push, RecordingChannel Sms);

internal static class SmartNotificationAcceptance
{
    public static async Task Run(IsolatedDatabase database, OrderWorkflowFixtures fixtures, AcceptanceChecks checks)
    {
        var channels = new SmartNotificationTransports(new("push"), new("sms"));
        await using var host = await AcceptanceHost.Start(database, channels);
        using var admin = host.Client();
        using var customer = host.Client();
        using var second = host.Client();
        using var guest = host.Client();
        await checks.Request(admin, "POST", "auth/login", new { username = "admin", password = OrderWorkflowFixtures.Password });
        var login = new { phone = OrderWorkflowFixtures.Phone, password = OrderWorkflowFixtures.Password };
        await checks.Request(customer, "POST", "customer/login", login);
        await checks.Request(second, "POST", "customer/login", login);
        await checks.Request(customer, "GET", "admin/notifications/settings", expected:401);
        await checks.Request(guest, "GET", "customer/notifications/devices", expected:401);
        var original = await checks.Request(admin, "GET", "admin/notifications/settings");
        checks.Check(original["simulated"]!.GetValue<bool>() && !original["policy"]!["pushEnabled"]!.GetValue<bool>(), "SQL notification simulation starts with external delivery disabled");
        var policy = new DeliveryPolicy { PushEnabled = true, SmsEnabled = true, AdminPhone = OrderWorkflowFixtures.OtherPhone };
        await checks.Request(admin, "PUT", "admin/notifications/settings", policy with { AdminPhone=OrderWorkflowFixtures.Phone },400);
        await checks.Request(admin, "PUT", "admin/notifications/settings", policy);

        NotificationWorker Worker() => new(host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<NotificationChannels>(), NullLogger<NotificationWorker>.Instance);
        async Task Drain()
        {
            using var worker = Worker();
            for (var i = 0; i < 80; i++) if (!await worker.ProcessOne(default)) return;
            throw new InvalidOperationException("Unexpected notification dispatch loop.");
        }
        async Task<long> Count(string predicate, params object?[] values) =>
            (await database.Read("SELECT COUNT_BIG(*) n FROM dbo.Notification_Outbox q WHERE " + predicate, values))!.Num("n");
        host.RequireOwnerApproval(true);
        async Task<Guid> Enroll(HttpClient client, string role)
        {
            var path = role + "/notifications/devices";
            var subscriber = Guid.NewGuid();
            var id = Guid.Parse((await checks.Request(client, "POST", path, new { subscriberId = subscriber }))["id"]!.ToString());
            var pendingRow = await database.Read("SELECT COUNT_BIG(*) n FROM dbo.Notification_Devices WHERE Id=@p0 AND SubscriberId<>@p1 AND VerifiedAt IS NULL", id, subscriber);
            checks.Check(pendingRow!.Num("n") == 1, "unconfirmed enrollment does not store a directly addressable subscriber");
            if (client == customer)
                await checks.Request(client, "POST", path + "/" + id + "/confirm", new { proof = "invalid-fixture-proof" },400);
            await Drain();
            checks.Check(!channels.Push.Messages.Any(m => m.Address == subscriber.ToString()), "first device waits for owner approval without an external challenge");
            await checks.Request(customer, "POST", "admin/notifications/devices/" + id + "/approve", new {}, expected:401);
            var pending = await checks.Request(admin, "GET", "admin/notifications/devices");
            checks.Check(pending["pendingApprovals"]!.AsArray().Any(d => d!["id"]!.ToString() == id.ToString()) &&
                !pending.ToJsonString().Contains(subscriber.ToString()), "owner sees candidate request without its provider subscriber");
            await checks.Request(admin, "POST", "admin/notifications/devices/" + id + "/approve", new {});
            await checks.Request(admin, "POST", "admin/notifications/devices/" + id + "/approve", new {});
            await Drain();
            var message = channels.Push.Messages.Single(m => m.Address == subscriber.ToString());
            var proof = Uri.UnescapeDataString(message.Path.Split("&proof=")[1]);
            var otherSession = client == customer ? second : customer;
            await checks.Request(otherSession, "POST", "customer/notifications/devices/" + id + "/confirm", new { proof },400);
            await checks.Request(client, "POST", path + "/" + id + "/confirm", new { proof });
            await checks.Request(client, "POST", path + "/" + id + "/confirm", new { proof },400);
            var confirmed = await database.Read("SELECT COUNT_BIG(*) n FROM dbo.Notification_Devices WHERE Id=@p0 AND SubscriberId=@p1 AND VerifiedAt IS NOT NULL", id, subscriber);
            checks.Check(confirmed!.Num("n") == 1, "same-browser proof activates the exact SDK subscriber in SQL");
            return id;
        }
        await using (var held = database.Store())
        {
            await database.Guard(held);
            await held.Transaction(async () => {
                await held.Execute("DECLARE @r int; EXEC @r=sp_getapplock @Resource='ChapGiti.NotificationDispatch',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; IF @r<0 THROW 51072,'Fixture dispatch lock busy',1;");
                using var idle = Worker();
                var processed = await idle.ProcessOne(default).WaitAsync(TimeSpan.FromSeconds(4));
                checks.Check(!processed, "empty outbox completes a read-only poll while a different connection owns the exclusive reservation lock");
                return true;
            });
        }
        var firstDevice = await Enroll(customer, "customer");
        var secondDevice = await Enroll(second, "customer");
        var adminDevice = await Enroll(admin, "admin");
        host.RequireOwnerApproval(false); // Ordinary sites use same-browser proof without the acceptance owner's gate.
        using (var ordinary = host.Client())
        {
            await checks.Request(ordinary, "POST", "customer/login", login);
            var subscriber = Guid.NewGuid();
            var route = "customer/notifications/devices";
            var id = Guid.Parse((await checks.Request(ordinary, "POST", route, new { subscriberId = subscriber }))["id"]!.ToString());
            var masked = await database.Read("SELECT COUNT_BIG(*) n FROM dbo.Notification_Devices WHERE Id=@p0 AND SubscriberId<>@p1 AND VerifiedAt IS NULL", id, subscriber);
            checks.Check(masked!.Num("n") == 1, "ordinary enrollment keeps the pending subscriber private");
            await Drain();
            var challenge = channels.Push.Messages.Single(m => m.Address == subscriber.ToString());
            var proof = Uri.UnescapeDataString(challenge.Path.Split("&proof=")[1]);
            await checks.Request(ordinary, "POST", route + "/" + id + "/confirm", new { proof });
            await checks.Request(ordinary, "DELETE", route + "/" + id);
        }
        var devices = await checks.Request(customer,"GET","customer/notifications/devices");
        checks.Check(devices["devices"]!.AsArray().Count(d => d!["active"]!.GetValue<bool>()) == 2, "one customer has two verified independent devices");
        await checks.Request(admin, "DELETE", "admin/notifications/devices/" + firstDevice, expected:404);
        await checks.Request(customer, "DELETE", "customer/notifications/devices/" + adminDevice, expected:404);
        await checks.Request(admin, "POST", "admin/notifications/test", new { channel="push", deviceId=firstDevice },503);
        var missingOrder = await checks.Request(admin, "POST", "admin/notifications/test", new { channel="sms" },503);
        checks.Check(missingOrder["code"]?.ToString() == "NOTIFICATION_TEST_ORDER_UNAVAILABLE" && channels.Sms.Messages.Count == 0,
            "missing test order is diagnosed before sending to MelliPayamak");
        var order = await fixtures.LegacyOrder("review", null, modern:true);
        var trackingCode = (await database.Read("SELECT code FROM dbo.Orders WHERE id=@p0", order))!.Str("code");
        host.ConfigureSmsTestOrder(trackingCode);
        var smsTest = await checks.Request(admin, "POST", "admin/notifications/test", new { channel="sms" });
        var testPath = "admin/notifications/test/" + smsTest["testId"];
        var queued = await checks.Request(admin, "GET", testPath);
        await checks.Request(customer, "GET", testPath, expected:401);
        await Drain();
        var providerAccepted = await checks.Request(admin, "GET", testPath);
        checks.Check(queued["state"]?.ToString() == "pending" && providerAccepted["accepted"]!.GetValue<bool>() &&
            !providerAccepted["delivered"]!.GetValue<bool>(), "SMS status distinguishes waiting for the worker, provider acceptance, and unconfirmed handset delivery");
        checks.Check(channels.Sms.Messages.Single() is { } testSms && testSms.Address == OrderWorkflowFixtures.OtherPhone &&
            testSms.Sms == new OrderSms(OrderSmsTemplate.NEW_ORDER, trackingCode), "admin self-test uses the real configured order code and verified destination");
        using (var forged = await guest.PostAsync("/api/notifications/boomerang", null))
            checks.Check((int)forged.StatusCode == 404, "public callback cannot trigger a fallback SMS");

        async Task Publish(NotificationEvent type, string eventId, bool rollback = false, bool toAdmin = false, bool requiresNewQuote = false)
        {
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<SqlStore>();
            await database.Guard(store);
            var publisher = scope.ServiceProvider.GetRequiredService<NotificationPublisher>();
            try {
                await store.Transaction(async () => {
                    await publisher.Publish(new(type,eventId,order,fixtures.Owner, ToAdministrators: toAdmin, RequiresNewQuote: requiresNewQuote));
                    if (rollback) throw new OperationCanceledException("Synthetic rollback");
                    return true;
                });
            } catch (OperationCanceledException) when (rollback) { }
        }
        var filter = "q.NotificationId IN (SELECT id FROM dbo.Notifications WHERE dedupe_key=@p0)";
        async Task Due(string key) => await database.Write("UPDATE q SET DueAt=DATEADD(second,-2,SYSUTCDATETIME()) FROM dbo.Notification_Outbox q WHERE " + filter,key);
        var eventId = Guid.NewGuid().ToString();
        var key = "quote.issued:" + eventId;
        await Publish(NotificationEvent.QuoteIssued,eventId,true);
        checks.Check(await Count(filter,key)==0 && (await database.Read("SELECT COUNT(*) n FROM dbo.Notifications WHERE dedupe_key=@p0",key))!.Num("n")==0, "rollback preserves neither inbox nor dispatch");
        var pushCount = channels.Push.Messages.Count;
        await Publish(NotificationEvent.QuoteIssued,eventId);
        await Publish(NotificationEvent.QuoteIssued,eventId);
        checks.Check(await Count(filter,key)==3 && channels.Push.Messages.Count==pushCount, "idempotent commit records two pushes and one fallback without provider I/O");
        await Drain();
        await Due(key); await Drain();
        await Due(key); await Drain();
        checks.Check(await Count(filter+" AND q.State='delivered'",key)==2 && await Count(filter+" AND q.ErrorCode='PUSH_DELIVERED'",key)==1, "worker restart polls both receipts and suppresses fallback without a click");
        channels.Push.Next=DeliveryOutcome.Failed;
        var rejected = Guid.NewGuid().ToString(); var rejectedKey="quote.issued:"+rejected;
        await Publish(NotificationEvent.QuoteIssued,rejected); await Drain(); await Due(rejectedKey); await Drain();
        checks.Check(await Count(filter+" AND q.Channel='sms' AND q.State='accepted'",rejectedKey)==1 && channels.Sms.Messages.Last().Address==OrderWorkflowFixtures.Phone, "confirmed rejection on all devices sends one SMS to the verified customer");
        channels.Push.Next=DeliveryOutcome.Unknown;
        var uncertain = Guid.NewGuid().ToString();var uncertainKey="quote.issued:"+uncertain;
        await Publish(NotificationEvent.QuoteIssued,uncertain); await Drain();await Due(uncertainKey);await Drain();
        checks.Check(await Count(filter+" AND q.State='unknown'",uncertainKey)==2 && await Count(filter+" AND q.Channel='sms' AND q.Attempts=0",uncertainKey)==1, "ambiguous provider responses neither resend nor authorize SMS");
        channels.Push.Next=DeliveryOutcome.Failed;
        var events = new (NotificationEvent Type, string Key, OrderSmsTemplate Template, bool ToAdmin)[]
        {
            (NotificationEvent.RequestCreated, "order.created", OrderSmsTemplate.NEW_ORDER, true),
            (NotificationEvent.QuoteIssued, "quote.issued", OrderSmsTemplate.QUOTE, false),
            (NotificationEvent.CorrectionRequested, "order.correction_requested", OrderSmsTemplate.CORRECTION, false),
            (NotificationEvent.DeliveryTermsIssued, "order.terms_issued", OrderSmsTemplate.FINAL_TERMS, false),
            (NotificationEvent.QuoteAccepted, "quote.accepted", OrderSmsTemplate.CUSTOMER_ACTION, true),
            (NotificationEvent.OrderReady, "order.ready", OrderSmsTemplate.ORDER_READY, false),
            (NotificationEvent.RequestRejected, "order.rejected", OrderSmsTemplate.ORDER_REJECTED, false)
        };
        foreach (var item in events)
        {
            var id = Guid.NewGuid().ToString();
            await Publish(item.Type, id, toAdmin: item.ToAdmin);
            var noticeKey = item.Key + ":" + id;
            if (item.Template != OrderSmsTemplate.ORDER_READY)
                checks.Check(await Count(filter+" AND q.Channel='sms' AND q.Purpose='fallback' AND q.Attempts=0", noticeKey) == 1,
                    "template uses delayed fallback: " + item.Key);
            var previous = channels.Sms.Messages.Count;
            await Drain(); await Due(noticeKey); await Drain();
            checks.Check(channels.Sms.Messages.Count == previous + 1 &&
                channels.Sms.Messages.Last().Sms == new OrderSms(item.Template, trackingCode) &&
                channels.Sms.Messages.Last().Address == (item.ToAdmin ? OrderWorkflowFixtures.OtherPhone : OrderWorkflowFixtures.Phone),
                "SQL outbox selects the role, template and persisted order code for " + item.Key);
        }
        channels.Push.Next=DeliveryOutcome.Accepted;

        var beforeLegacy = channels.Sms.Messages.Count;
        var legacySms = Guid.NewGuid().ToString();
        await Publish(NotificationEvent.QuoteIssued, legacySms);
        var legacyKey = "quote.issued:" + legacySms;
        await database.Write("UPDATE q SET DispatchKey=CONCAT('legacy/', DispatchKey) FROM dbo.Notification_Outbox q WHERE q.Channel='sms' AND " + filter, legacyKey);
        await Due(legacyKey); await Drain();
        checks.Check(await Count(filter+" AND q.ErrorCode='SMS_CONTRACT_SUPERSEDED' AND q.Attempts=0", legacyKey) == 1 &&
            channels.Sms.Messages.Count == beforeLegacy, "legacy pending SMS is quarantined without an external attempt or removal");

        var decline = Guid.NewGuid().ToString();
        await Publish(NotificationEvent.QuoteDeclined, decline, toAdmin: true);
        checks.Check(await Count(filter+" AND q.Channel='sms' AND q.State='cancelled' AND q.ErrorCode='EVENT_NOT_ELIGIBLE' AND q.Attempts=0", "quote.declined:"+decline) == 1 &&
            await Count(filter+" AND q.Channel='push'", "quote.declined:"+decline) == 1, "customer decline keeps the administrator push and never uses an SMS template");
        var correctionRejected = Guid.NewGuid().ToString();
        await Publish(NotificationEvent.CorrectionRejected, correctionRejected);
        checks.Check(await Count(filter+" AND q.Channel='sms' AND q.State='cancelled' AND q.ErrorCode='EVENT_NOT_ELIGIBLE' AND q.Attempts=0", "order.correction_rejected:"+correctionRejected) == 1,
            "a rejected correction without a newly submitted request does not ask the customer to upload to a closed cycle");
        var minorEdit = Guid.NewGuid().ToString();
        var materialEdit = Guid.NewGuid().ToString();
        await Publish(NotificationEvent.RequestEdited, minorEdit, toAdmin: true);
        await Publish(NotificationEvent.RequestEdited, materialEdit, toAdmin: true, requiresNewQuote: true);
        checks.Check(await Count(filter+" AND q.Channel='sms' AND q.State='cancelled' AND q.ErrorCode='EVENT_NOT_ELIGIBLE' AND q.Attempts=0", "order.request_edited:"+minorEdit) == 1 &&
            await Count(filter+" AND q.Channel='sms'", "order.request_edited:"+materialEdit) == 1, "edit SMS is queued only when a live quote must be replaced");

        channels.Push.Next = DeliveryOutcome.Failed;
        await Drain();
        var readRace = Guid.NewGuid().ToString();
        var readKey = "quote.issued:" + readRace;
        await Publish(NotificationEvent.QuoteIssued, readRace);
        await Drain(); await Due(readKey);
        await using (var reserved = host.Services.CreateAsyncScope())
        {
            var store = reserved.ServiceProvider.GetRequiredService<NotificationDeliveryStore>();
            var work = await store.Reserve();
            checks.Check(work?.Order is { Purpose: "fallback" }, "SQL worker claims the intended fallback after definite push failures");
            var notice = (await database.Read("SELECT id FROM dbo.Notifications WHERE dedupe_key=@p0", readKey))!.Str("id");
            await checks.Request(customer, "POST", "customer/notifications/"+notice+"/read");
            checks.Check(!await store.CanSend(work!) && await Count(filter+" AND q.ErrorCode='ALREADY_READ' AND q.Attempts=0", readKey) == 1,
                "read receipt after reservation still prevents a fallback transport call");
        }
        channels.Push.Next=DeliveryOutcome.Accepted;
        await Drain();

        var interruptedId = Guid.NewGuid().ToString();
        var interruptedKey = "order.printing:" + interruptedId;
        await Publish(NotificationEvent.PrintingStarted, interruptedId);
        await using (var lostWorker = host.Services.CreateAsyncScope())
        {
            var store = lostWorker.ServiceProvider.GetRequiredService<NotificationDeliveryStore>();
            var reservation = await store.Reserve();
            checks.Check(reservation?.Message != null, "interrupted worker acquired a committed send before stopping");
        }
        await Due(interruptedKey);
        await Drain();
        checks.Check(await Count(filter+" AND q.State='unknown' AND q.ErrorCode='INTERRUPTED_SEND' AND q.Attempts=1",interruptedKey)==1, "interrupted send remains unknown after a new worker starts without blind resend");

        var retryId=Guid.NewGuid().ToString();var retryKey="order.binding:"+retryId;
        channels.Push.Next=DeliveryOutcome.Retryable;
        await Publish(NotificationEvent.BindingStarted,retryId);
        await Drain();
        checks.Check(await Count(filter+" AND q.State='retry' AND q.Attempts=1 AND DATEDIFF(second,q.StartedAt,q.DueAt)>=14",retryKey)==2, "explicitly refused requests wait for backoff");
        for(var i=1;i<4;i++){await Due(retryKey);await Drain();}
        checks.Check(await Count(filter+" AND q.State='failed' AND q.Attempts=4",retryKey)==2, "provider-throttled deliveries stop at four attempts");
        channels.Push.Next=DeliveryOutcome.Accepted;
        await checks.Request(admin,"PUT","admin/notifications/settings",policy with { DailyPushLimit=0 });
        var cappedId=Guid.NewGuid().ToString();
        await Publish(NotificationEvent.PrintingStarted,cappedId);await Drain();
        checks.Check(await Count(filter+" AND q.ErrorCode='DAILY_LIMIT' AND q.Attempts=0","order.printing:"+cappedId)==2,"daily channel cap prevents provider calls");
        await checks.Request(admin,"PUT","admin/notifications/settings",policy);
        var staleId=Guid.NewGuid().ToString();var staleKey="quote.issued:"+staleId;
        await Publish(NotificationEvent.QuoteIssued,staleId);
        await database.Write("UPDATE dbo.Orders SET version=version+1 WHERE id=@p0",order);
        await Due(staleKey);await Drain();
        checks.Check(await Count(filter+" AND q.ErrorCode='ORDER_CHANGED' AND q.Attempts=0",staleKey)==3,"a subsequent actual order version invalidates all stale messages before send");

        var ticketBody = new { subject="Synthetic notification conversation", message="private synthetic message", idempotencyKey=Guid.NewGuid().ToString() };
        var ticket = (await checks.Request(customer,"POST","tickets",ticketBody,201))["id"]!.ToString();
        var replyId = Guid.NewGuid().ToString();
        await checks.Request(customer,"POST","tickets/"+ticket+"/messages",new { message="Synthetic second note", idempotencyKey=replyId },201);
        await checks.Request(admin,"POST","admin/tickets/"+ticket+"/read",new { throughId=replyId });
        var threadFilter="q.NotificationId IN (SELECT id FROM dbo.Notifications WHERE entity_kind='ticket' AND entity_id=@p0)";
        await database.Write("UPDATE q SET DueAt=SYSUTCDATETIME() FROM dbo.Notification_Outbox q WHERE "+threadFilter,ticket);
        await Drain();
        checks.Check(await Count(threadFilter+" AND q.ErrorCode='COALESCED'",ticket)==1 && await Count(threadFilter+" AND q.ErrorCode IN ('CONVERSATION_READ','ALREADY_READ')",ticket)==1 && await Count(threadFilter+" AND q.Channel='sms'",ticket)==0, "active thread acknowledgement cancels deferred delivery and successive messages coalesce");
        await Drain();
        var raceId = Guid.NewGuid().ToString();
        var raceKey = "ticket.message:" + raceId;
        await checks.Request(customer,"POST","tickets/"+ticket+"/messages",new { message="Receipt between reservation and transport", idempotencyKey=raceId },201);
        await Due(raceKey);
        await using (var claimed = host.Services.CreateAsyncScope())
        {
            var store = claimed.ServiceProvider.GetRequiredService<NotificationDeliveryStore>();
            var work = await store.Reserve();
            checks.Check(work?.Support?.MessageId == raceId, "SQL worker claims the intended unread support message");
            var beforeSend = channels.Push.Messages.Count;
            await checks.Request(admin,"POST","admin/tickets/"+ticket+"/read",new { messageIds = new[]{raceId} });
            checks.Check(!await store.CanSend(work!) && channels.Push.Messages.Count == beforeSend &&
                await Count(filter + " AND q.ErrorCode='CONVERSATION_READ' AND q.Attempts=0", raceKey) == 1,
                "exact read after SQL reservation prevents provider invocation and consumes no send attempt");
        }
        var independentOrder = await fixtures.LegacyOrder("review", null, modern: true);
        await fixtures.HistoricalFile(independentOrder, "presence-quote.pdf", OrderWorkflowFixtures.Pdf("presence-quote"));
        try { await EfActivationAcceptance.Browser(database, host, checks, presenceOrder: independentOrder); }
        finally { host.AllowIsolatedFrontend(host.Origin); }
        var quoteJobs = "q.NotificationId IN (SELECT id FROM dbo.Notifications WHERE entity_id=@p0 AND event_type='quote.issued')";
        checks.Check(await Count(quoteJobs + " AND q.Channel='push'", independentOrder) == 2 &&
            await Count(quoteJobs + " AND q.Channel='sms' AND q.Purpose='fallback'", independentOrder) == 1,
            "presence in support preserves both device pushes and the order-specific SMS fallback for an independent quote");
        await checks.Request(customer,"POST","customer/logout");
        await checks.Request(customer,"POST","customer/login",new { phone=OrderWorkflowFixtures.OtherPhone,password=OrderWorkflowFixtures.Password });
        var switched=await checks.Request(customer,"GET","customer/notifications/devices");
        checks.Check(switched["devices"]!.AsArray().Count==0, "shared browser cannot inherit the prior customer's device");
        var remaining=await checks.Request(second,"GET","customer/notifications/devices");
        checks.Check(remaining["devices"]!.AsArray().Count(d=>d!["active"]!.GetValue<bool>())==1, "other verified customer device survives the shared-browser logout");
        await checks.Request(second,"DELETE","customer/notifications/devices/"+secondDevice);
        var absence=Guid.NewGuid().ToString();await Publish(NotificationEvent.QuoteIssued,absence);await Drain();
        checks.Check(await Count(filter+" AND q.Channel='push' AND q.State='cancelled' AND q.ErrorCode='NO_REGISTERED_DEVICE' AND q.Attempts=0","quote.issued:"+absence)==1 && await Count(filter+" AND q.Channel='sms' AND q.State='accepted'","quote.issued:"+absence)==1, "no active device routes actionable notification directly to SMS");
        var report=await checks.Request(admin,"GET","admin/notifications/settings");
        checks.Check(report["report"]!.AsArray().Count>0, "administrator receives persisted grouped delivery statistics");
        checks.Check(report["reportToday"]!.AsArray().Any(row => row!["channel"]!.ToString() == "sms" && row["attempted"]!.GetValue<int>() > 0) &&
            report["smsTemplates"]!.AsObject().Count == 7, "admin gets daily dispatch figures and seven readiness flags without credentials");
        await NotificationTestQuotaAcceptance.Run(database, checks, trackingCode, host, admin, adminDevice);
        await LocalNotificationRuntimeAcceptance.Run(database, fixtures, checks, order);

        string? lastReply = null;
        for (var round = 0; round < 4; round++)
        {
            var keys = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString()).ToArray();
            var replies = keys.Select(key => checks.Request(admin, "POST", "admin/tickets/" + ticket + "/messages",
                new { message = "Synthetic concurrent support reply", idempotencyKey = key }, 201));
            var concurrent = replies.Append(checks.Request(second, "GET", "tickets/" + ticket));
            if (lastReply is not null)
                concurrent = concurrent.Append(checks.Request(second, "POST", "tickets/" + ticket + "/read", new {messageIds = new[]{lastReply}}));
            await Task.WhenAll(concurrent);
            lastReply = keys[^1];
            var thread = await checks.Request(admin, "GET", "admin/tickets/" + ticket);
            checks.Check(keys.All(key => thread["messages"]!.AsArray().Count(message => message!["id"]!.ToString() == key) == 1),
                "all simultaneous administrator replies persist exactly once during a customer read");
        }
    }
}
